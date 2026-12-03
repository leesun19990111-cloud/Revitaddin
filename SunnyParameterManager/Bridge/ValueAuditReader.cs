using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Visual;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal static class ValueAuditReader
{
    internal static string ResolveSource(string source, Action<string> step)
    {
        using var info = ModelEngine.ReadFileInfo(source, step);
        if (!info.IsSavedInCurrentVersion || !info.IsWorkshared) return source;
        return ModelEngine.Canonical(info.CentralPath);
    }

    internal static ValueAuditSnapshot Read(Document doc, string source, ValueAuditProfile profile)
    {
        var result = new ValueAuditSnapshot();
        var occurrences = new Dictionary<string, (int Count, string First)>(StringComparer.Ordinal);
        var typeUses = new Dictionary<long, int>();
        void Attempt(string stage, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex.GetType().Namespace == "Autodesk.Revit.Exceptions" ||
                ex is InvalidOperationException or ArgumentException or IOException)
            {
                var previous = occurrences.GetValueOrDefault(stage);
                occurrences[stage] = (previous.Count + 1, previous.First ?? ex.Message);
            }
        }

        foreach (var isType in new[] { true, false })
        {
            using var collector = new FilteredElementCollector(doc);
            foreach (var element in isType ? collector.WhereElementIsElementType() : collector.WhereElementIsNotElementType())
                Attempt("요소 속성 읽기", () => ReadElement(element));
        }

        if (doc.IsWorkshared)
        {
            Attempt("사용자 작업세트", () =>
            {
                using var sets = new FilteredWorksetCollector(doc);
                foreach (var set in sets.OfKind(WorksetKind.UserWorkset))
                {
                    var id = set.Id.IntegerValue.ToString(CultureInfo.InvariantCulture);
                    if (!set.IsOpen) result.Issues.Add("닫힌 작업세트: " + set.Name);
                    if (profile.Matches(set.Name))
                        result.Hits.Add(new("workset:" + id, "작업세트", "사용자 작업세트", set.Name, "",
                            "name", "작업세트 이름", set.Name, profile.MatchKind(set.Name), set.IsOpen ? "열림" : "닫힘"));
                }
            });
        }

        var knownFamilyUsage = new Dictionary<long, int>();
        if (result.Hits.Any(h => h.Kind == "패밀리"))
            Attempt("패밀리 배치 수", () =>
            {
                using var symbols = new FilteredElementCollector(doc);
                foreach (var symbol in symbols.OfClass(typeof(FamilySymbol)).OfType<FamilySymbol>())
                {
                    var family = symbol.Family.Id.Value;
                    knownFamilyUsage[family] = knownFamilyUsage.GetValueOrDefault(family) + typeUses.GetValueOrDefault(symbol.Id.Value);
                }
            });
        for (int i = 0; i < result.Hits.Count; i++)
        {
            var hit = result.Hits[i];
            if (hit.Kind is not ("유형" or "패밀리") || !long.TryParse(hit.ElementId, out var id)) continue;
            var count = (hit.Kind == "유형" ? typeUses : knownFamilyUsage).GetValueOrDefault(id);
            result.Hits[i] = hit with { Context = count == 0 ? "미배치" : $"{count:N0}개 배치" };
        }

        if (profile.IncludeLinks)
            Attempt("연결된 모델 목록", () => ReadLinks(doc, source, result.Links, Attempt));
        foreach (var (stage, failure) in occurrences)
            result.Issues.Add($"{stage} 중 {failure.Count:N0}건 확인 실패. 첫 사유: {failure.First}");
        return result;

        void ReadElement(Element element)
        {
            var typeId = element is ElementType ? ElementId.InvalidElementId : element.GetTypeId();
            var room = element as Room;
            if (typeId != ElementId.InvalidElementId && (room == null || room.Location != null))
                typeUses[typeId.Value] = typeUses.GetValueOrDefault(typeId.Value) + 1;
            var scope = element switch
            {
                Family => "패밀리", Material => "재료", ElementType => "유형",
                ViewSheet => "시트", ViewSchedule => "일람표", View => "뷰",
                ProjectInfo => "프로젝트 정보", TextNote or ModelText => "문자",
                ParameterElement or GlobalParameter => "매개변수 정의", _ => "인스턴스"
            };
            var name = "";
            Attempt("요소 이름 읽기", () => name = room == null ? element.Name ?? "" : room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "");
            var id = element.Id.Value.ToString(CultureInfo.InvariantCulture);
            string? label = null;
            string? context = null;
            var nameField = scope switch
            {
                "패밀리" => "패밀리명", "재료" => "재료명", "유형" => "유형명",
                "시트" => "시트 이름", "일람표" => "일람표 이름", "뷰" => "뷰 이름",
                "매개변수 정의" => "정의 이름", _ => "이름"
            };
            bool ownName = typeId == ElementId.InvalidElementId || room != null || element is View;
            if (!ownName && profile.Matches(name))
                ownName = !string.Equals(name, doc.GetElement(typeId)?.Name, StringComparison.Ordinal);
            if (ownName && element is not (TextNote or ModelText or ProjectInfo))
                Add("name", nameField, name);
            if (element is TextNote note) Add("text", "본문", note.Text);
            if (element is ModelText modelText) Add("text", "본문", modelText.Text);
            if (element is GlobalParameter global && global.GetValue() is StringParameterValue text)
                Add("global", "전역 매개변수 값", text.Value);
            if (element is AppearanceAssetElement appearance)
                Attempt("재료 모양 속성 읽기", () => ReadAsset(appearance.GetRenderingAsset(), "asset", Add));
            if (element is ViewSchedule schedule)
                Attempt("일람표 제목·머리글 읽기", () => ReadSchedule(schedule, Add));

            foreach (Parameter parameter in element.Parameters)
                Attempt("매개변수 값 읽기", () =>
                {
                    if (!parameter.HasValue || parameter.StorageType is StorageType.ElementId or StorageType.None) return;
                    var value = parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString();
                    if (!profile.Matches(value)) return;
                    var builtin = parameter.Id.Value;
                    // 기본 이름·주석 본문은 독립 필드에서도 노출되므로 실제 저장 항목당 한 번 기록한다.
                    if (builtin is (long)BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM or (long)BuiltInParameter.ALL_MODEL_FAMILY_NAME)
                        return;
                    if (builtin is (long)BuiltInParameter.SYMBOL_NAME_PARAM or (long)BuiltInParameter.ALL_MODEL_TYPE_NAME &&
                        element is not ElementType) return;
                    if (ownName && value == name && builtin is (long)BuiltInParameter.SYMBOL_NAME_PARAM or
                        (long)BuiltInParameter.ALL_MODEL_TYPE_NAME or (long)BuiltInParameter.ROOM_NAME or
                        (long)BuiltInParameter.VIEW_NAME or (long)BuiltInParameter.SHEET_NAME) return;
                    if (builtin == (long)BuiltInParameter.TEXT_TEXT && element is TextNote or ModelText) return;
                    var key = parameter.IsShared ? "guid:" + parameter.GUID : "id:" + builtin.ToString(CultureInfo.InvariantCulture);
                    Add(key, parameter.Definition.Name, value);
                });

            void Add(string key, string field, string? value)
            {
                if (value == null || !profile.Matches(value)) return;
                if (label == null) Attempt("객체 표시 정보 읽기", () => label = element switch
                {
                    Room r => string.Join(" · ", new[] { r.Number, name }.Where(s => !string.IsNullOrWhiteSpace(s))),
                    ViewSheet sheet => $"{sheet.SheetNumber} · {name}",
                    ElementType type when type.FamilyName.Length > 0 => $"{type.FamilyName} / {name}",
                    TextNote or ModelText => doc.GetElement(element.OwnerViewId)?.Name ?? name,
                    ProjectInfo => Path.GetFileNameWithoutExtension(source),
                    _ => name
                });
                if (context == null) Attempt("객체 위치 읽기", () => context = room is { Location: null } ? "미배치" :
                    (doc.GetElement(element.OwnerViewId)?.Name ?? doc.GetElement(element.LevelId)?.Name ?? ""));
                result.Hits.Add(new("element:" + id, scope, element.Category?.Name ?? "", label ?? name, id, key, field,
                    value, profile.MatchKind(value), context ?? ""));
            }
        }
    }

    private static void ReadSchedule(ViewSchedule schedule, Action<string, string, string?> add)
    {
        if (schedule.IsTemplate) return;
        var definition = schedule.Definition;
        foreach (var fieldId in definition.GetFieldOrder())
        {
            var field = definition.GetField(fieldId);
            var heading = field.ColumnHeading;
            if (!string.Equals(heading, field.GetName(), StringComparison.Ordinal))
                add("schedule-field:" + fieldId.IntegerValue, "사용자 열 머리글", heading);
        }
        using var header = schedule.GetTableData().GetSectionData(SectionType.Header);
        for (int row = header.FirstRowNumber; row <= header.LastRowNumber; row++)
        for (int column = header.FirstColumnNumber; column <= header.LastColumnNumber; column++)
        {
            var cell = header.GetMergedCell(row, column);
            if (cell != null && (row != cell.Top || column != cell.Left)) continue;
            var text = header.GetCellText(row, column);
            if (!string.Equals(text, schedule.Name, StringComparison.Ordinal))
                add($"schedule-header:{row}:{column}", $"제목 영역 ({row + 1}, {column + 1})", text);
        }
    }

    private static void ReadAsset(Asset asset, string key, Action<string, string, string?> add)
    {
        for (int i = 0; i < asset.Size; i++)
        {
            var property = asset[i];
            if (property is AssetPropertyString text) add($"{key}:{i}", $"재료 모양 · {property.Name}", text.Value);
            for (int j = 0; j < property.NumberOfConnectedProperties; j++)
                if (property.GetConnectedProperty(j) is Asset connected) ReadAsset(connected, $"{key}:{i}:{j}", add);
        }
    }

    private static void ReadLinks(Document doc, string source, List<ValueAuditLink> links, Action<string, Action> attempt)
    {
        var seen = new HashSet<long>();
        using var collector = new FilteredElementCollector(doc);
        var linkTypes = collector.OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>().Where(type => !type.IsNestedLink).ToList();
        // 저장된 참조는 언로드된 파일도 포함하며 원본 경로에서 상대경로를 확인할 수 있다.
        attempt("저장된 RVT 링크 찾기", () =>
        {
            using var data = TransmissionData.ReadTransmissionData(ModelPathUtils.ConvertUserVisiblePathToModelPath(source));
            if (data == null) return;
            foreach (var id in data.GetAllExternalFileReferenceIds())
                attempt("저장된 RVT 링크 경로", () =>
                {
                    var reference = data.GetLastSavedReferenceData(id);
                    if (reference?.ExternalFileReferenceType != ExternalFileReferenceType.RevitLink) return;
                    AddReference(reference, doc.GetElement(id)?.Name ?? "", id.Value);
                });
        });
        foreach (var type in linkTypes.Where(type => !seen.Contains(type.Id.Value)))
        {
            attempt("Revit 링크 경로", () =>
            {
                if (type.IsExternalFileReference()) AddReference(type.GetExternalFileReference(), type.Name, type.Id.Value);
            });
            if (!seen.Contains(type.Id.Value))
                links.Add(new("", type.Name, "Revit 링크의 접근 가능한 저장 경로를 확인할 수 없습니다. 클라우드·외부 리소스 링크일 수 있습니다."));
        }

        void AddReference(ExternalFileReference reference, string name, long id)
        {
            var path = ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath());
            if (Path.IsPathFullyQualified(path) && path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
            {
                try { path = ModelEngine.Canonical(path); }
                catch (IOException) { /* 다음 모델 조회에서 접근 오류를 별도로 기록한다. */ }
                links.Add(new(path, Path.GetFileName(path)));
            }
            else links.Add(new("", name.Length > 0 ? name : path, "파일 기반 RVT 원본 경로를 확인할 수 없습니다. " + path));
            seen.Add(id);
        }
    }
}
