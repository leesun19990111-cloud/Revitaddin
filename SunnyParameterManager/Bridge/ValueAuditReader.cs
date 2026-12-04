using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal static class ValueAuditReader
{
    private const string MissingCategory = "카테고리 미제공";

    internal static string ResolveSource(string source, Action<string> step)
    {
        using var info = ModelEngine.ReadFileInfo(source, step);
        if (!info.IsSavedInCurrentVersion || !info.IsWorkshared) return source;
        return ModelEngine.Canonical(info.CentralPath);
    }

    internal static ValueAuditSnapshot Read(Document doc, string source, ValueAuditProfile profile, Action<string> step)
    {
        var result = new ValueAuditSnapshot();
        var occurrences = new Dictionary<string, (int Count, string First)>(StringComparer.Ordinal);
        var placements = profile.UsesPlacedModelScope ? new ValueAuditPlacements(doc) : null;
        var typeUses = placements?.TypeUses ?? new Dictionary<long, int>();
        var matchedPlanes = new HashSet<long>();
        var namedOwners = new Dictionary<long, (Element Element, string Name)>();
        var dependentNames = new Dictionary<long, string>();
        var duplicateNames = new HashSet<long>();
        var textType = SpecTypeId.String.Text;
        var multilineType = SpecTypeId.String.MultilineText;
        var urlType = SpecTypeId.String.Url;
        var materialType = SpecTypeId.Reference.Material;
        bool foundSchedule = false;
        bool foundAppearance = false;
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

        if (placements != null)
        {
            placements.Read(ReadElement, Attempt, step);
        }
        else
        {
            foreach (var isType in new[] { true, false })
            {
                step(isType ? "유형 이름·저장된 문자값 조회" : "요소·뷰·일람표의 저장된 문자값 조회");
                using var collector = new FilteredElementCollector(doc);
                foreach (var element in isType ? collector.WhereElementIsElementType() : collector.WhereElementIsNotElementType())
                    Attempt("요소 속성 읽기", () => ReadElement(element, false));
            }
        }

        if (dependentNames.Count > 0)
        {
            step("실제 유형·패밀리와 종속 요소의 중복 이름 확인");
            var names = dependentNames.Values.ToHashSet(StringComparer.Ordinal);
            foreach (var (owner, ownerName) in namedOwners.Values)
            {
                if (owner is not (ElementType or Family) || !names.Contains(ownerName)) continue;
                Attempt("유형·패밀리의 종속 요소 읽기", () =>
                {
                    foreach (var dependentId in owner.GetDependentElements(null))
                    {
                        if (dependentNames.TryGetValue(dependentId.Value, out var name) && name == ownerName)
                            duplicateNames.Add(dependentId.Value);
                    }
                });
            }
        }

        if (matchedPlanes.Count > 0)
        {
            step("작업 평면을 쓰는 스케치의 소유 요소 확인");
            var ownersByPlane = new Dictionary<long, HashSet<long>>();
            Attempt("작업 평면 연결 읽기", () =>
            {
                using var sketches = new FilteredElementCollector(doc);
                foreach (var sketch in sketches.OfClass(typeof(Sketch)).Cast<Sketch>())
                    Attempt("스케치의 소유 요소 읽기", () =>
                    {
                        if (sketch.SketchPlane is not { } plane || !matchedPlanes.Contains(plane.Id.Value) ||
                            sketch.OwnerId == ElementId.InvalidElementId) return;
                        if (!ownersByPlane.TryGetValue(plane.Id.Value, out var owners))
                            ownersByPlane.Add(plane.Id.Value, owners = []);
                        owners.Add(sketch.OwnerId.Value);
                    });
            });
            var ownerDetails = new Dictionary<long, (string Description, string? Category)>();
            foreach (var (plane, owners) in ownersByPlane)
            {
                var examples = new List<string>();
                var categories = new HashSet<string>(StringComparer.Ordinal);
                var unresolved = false;
                var allOwnersRepeatName = dependentNames.TryGetValue(plane, out var planeName);
                foreach (var ownerId in owners.Order())
                {
                    var includeExample = examples.Count < 2;
                    var ownerLabel = $"ID {ownerId}";
                    string? category = null;
                    var repeatsName = false;
                    Attempt("작업 평면 연결 요소 정보 읽기", () =>
                    {
                        var owner = doc.GetElement(new ElementId(ownerId));
                        if (owner == null) return;
                        category = owner.Category?.Name;
                        var name = includeExample || allOwnersRepeatName ? owner.Name : "";
                        if (includeExample) ownerLabel = $"{category ?? owner.GetType().Name} {name} (ID {ownerId})";
                        if (allOwnersRepeatName && name == planeName)
                        {
                            repeatsName = (namedOwners.TryGetValue(ownerId, out var named) && named.Name == planeName) ||
                                (namedOwners.TryGetValue(owner.GetTypeId().Value, out var type) && type.Name == planeName);
                        }
                    });
                    allOwnersRepeatName &= repeatsName;
                    if (string.IsNullOrEmpty(category)) unresolved = true;
                    else categories.Add(category);
                    if (includeExample) examples.Add(ownerLabel);
                }
                if (allOwnersRepeatName) duplicateNames.Add(plane);
                var ownerCategory = unresolved ? null : categories.Count == 1 ? categories.Single() : "복수 카테고리";
                ownerDetails[plane] = ($"연결 스케치의 소유 요소 {owners.Count:N0}개 · {string.Join(", ", examples)}", ownerCategory);
            }
            for (int i = 0; i < result.Hits.Count; i++)
            {
                var hit = result.Hits[i];
                if (hit.Kind != "작업 평면" || !long.TryParse(hit.ElementId, out var id)) continue;
                if (ownerDetails.TryGetValue(id, out var owner))
                {
                    result.Hits[i] = hit with
                    {
                        Category = hit.Category == MissingCategory ? owner.Category ?? MissingCategory : hit.Category,
                        Description = hit.Description + " · " + owner.Description
                    };
                }
                else result.Hits[i] = hit with { Description = hit.Description + " · 연결 스케치의 소유 요소 미확인" };
            }
        }

        if (duplicateNames.Count > 0)
            result.Hits.RemoveAll(hit => hit.FieldKey == "name" && long.TryParse(hit.ElementId, out var id) &&
                duplicateNames.Contains(id));

        if (doc.IsWorkshared)
        {
            step("작업세트 이름 조회");
            Attempt("사용자 작업세트", () =>
            {
                using var sets = new FilteredWorksetCollector(doc);
                foreach (var set in sets.OfKind(WorksetKind.UserWorkset))
                {
                    var id = set.Id.IntegerValue.ToString(CultureInfo.InvariantCulture);
                    if (!set.IsOpen) result.Issues.Add("닫힌 작업세트: " + set.Name);
                    if (placements == null && profile.Matches(set.Name))
                        result.Hits.Add(new("workset:" + id, "작업세트", "사용자 작업세트", set.Name, "",
                            "name", "작업세트 이름", set.Name, profile.MatchKind(set.Name), set.IsOpen ? "열림" : "닫힘"));
                }
            });
        }

        step("패밀리·유형 배치 수 집계");
        var knownFamilyUsage = placements?.FamilyUses ?? new Dictionary<long, int>();
        if (placements == null && result.Hits.Any(h => h.Kind == "패밀리"))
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
        {
            step("저장된 RVT 링크 경로 조회");
            Attempt("연결된 모델 목록", () => ReadLinks(doc, source, result.Links, Attempt));
        }
        result.CoverageNotes.Add("객체 이름과 Revit에 표시되는 문자형 매개변수를 검사했습니다. 내부 숨김 매개변수와 숫자 서식에서 생성된 표시 문자는 범위 밖입니다.");
        if (placements != null)
        {
            result.CoverageNotes.Add("모델 공간에 배치된 요소와 그 요소가 사용하는 유형·패밀리만 검사했습니다. 배치 룸·공간은 포함하고 뷰 전용 주석·뷰·시트·정의·미배치 룸은 제외했습니다.");
            result.CoverageNotes.Add("배치 요소의 형상·페인트 또는 배치 요소와 사용 유형의 재료 매개변수에서 확인된 재료만 검사했습니다.");
        }
        else
        {
            result.CoverageNotes.Add("뷰 필터(규칙·선택)와 범례 구성요소는 검사와 집계에서 제외했습니다.");
            result.CoverageNotes.Add("상위 요소와 이름이 같은 내부 종속 요소·작업 평면은 이름을 한 번만 집계했습니다. 패밀리는 지정 카테고리, 작업 평면은 연결 스케치 소유 요소의 카테고리를 표시합니다.");
        }
        if (foundSchedule)
            result.CoverageNotes.Add("일람표는 이름과 열 머리글을 검사했습니다. 표의 자유 입력 셀·계산 결과는 이 조회 범위 밖입니다.");
        if (foundAppearance)
            result.CoverageNotes.Add("재료는 이름과 저장된 문자 속성을 검사했습니다. 렌더링 엔진이 여는 모양 라이브러리 내부 값은 이 조회 범위 밖입니다.");
        foreach (var (stage, failure) in occurrences)
            result.Issues.Add($"{stage} 중 {failure.Count:N0}건 확인 실패. 첫 사유: {failure.First}");
        return result;

        void ReadElement(Element element, bool collectMaterialReferences)
        {
            if (element is FilterElement) return;
            var category = element.Category ?? (element as Family)?.FamilyCategory;
            if (ValueAuditPlacements.IsLegendComponent(category)) return;
            var typeId = element is ElementType ? ElementId.InvalidElementId : element.GetTypeId();
            var room = element as Room;
            if (placements == null && typeId != ElementId.InvalidElementId && (room == null || room.Location != null))
                typeUses[typeId.Value] = typeUses.GetValueOrDefault(typeId.Value) + 1;
            var scope = element switch
            {
                Family => "패밀리", Material => "재료", ElementType => "유형",
                ViewSheet => "시트", ViewSchedule => "일람표", View => "뷰",
                ProjectInfo => "프로젝트 정보", TextNote or ModelText => "문자",
                ParameterElement or GlobalParameter => "매개변수 정의",
                SketchPlane => "작업 평면",
                _ when category == null => "일반 요소",
                _ => "인스턴스"
            };
            var name = "";
            Attempt("요소 이름 읽기", () => name = room == null ? element.Name ?? "" : room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "");
            var id = element.Id.Value.ToString(CultureInfo.InvariantCulture);
            string? label = null;
            string? context = null;
            string? description = null;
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
            {
                Add("name", nameField, name);
                if (profile.Matches(name))
                {
                    if (element is SketchPlane || (category == null && element.GetType() == typeof(Element)))
                        dependentNames.Add(element.Id.Value, name);
                    else if (category != null) namedOwners.Add(element.Id.Value, (element, name));
                }
            }
            if (element is TextNote note) Add("text", "본문", note.Text);
            if (element is ModelText modelText) Add("text", "본문", modelText.Text);
            if (element is GlobalParameter global && global.GetValue() is StringParameterValue text)
                Add("global", "전역 매개변수 값", text.Value);
            // 렌더링 자산을 요청하면 그래픽과 외부 텍스처 초기화가 발생할 수 있다. 모델의 이름·문자 매개변수만 사용한다.
            if (element is AppearanceAssetElement) foundAppearance = true;
            if (element is ViewSchedule schedule)
            {
                foundSchedule = true;
                Attempt("일람표 열 머리글 읽기", () => ReadScheduleHeadings(schedule, Add));
            }

            // 전체 매개변수 집합의 일부 내부 항목에서 StorageType 호출 중 네이티브 접근 위반이 발생했다.
            // Revit이 노출한 목록에서 정의가 문자형인 값만 읽는다.
            foreach (var parameter in element.GetOrderedParameters())
                Attempt("매개변수 값 읽기", () =>
                {
                    var definition = parameter.Definition;
                    if (definition == null) return;
                    using var dataType = definition.GetDataType();
                    if (collectMaterialReferences && dataType == materialType)
                    {
                        if (parameter.HasValue) placements!.AddMaterial(parameter.AsElementId());
                        return;
                    }
                    if (dataType != textType && dataType != multilineType && dataType != urlType) return;
                    var value = parameter.AsString();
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
                    Add(key, definition.Name, value);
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
                description ??= Describe();
                result.Hits.Add(new("element:" + id, scope, category?.Name ?? MissingCategory, label ?? name, id, key, field,
                    value, profile.MatchKind(value), context ?? "", description));
            }

            string Describe()
            {
                if (scope is not ("일반 요소" or "작업 평면")) return "";

                string detail;
                if (element is SketchPlane workPlane)
                {
                    matchedPlanes.Add(element.Id.Value);
                    detail = "스케치나 모델 요소를 그리는 기준 평면입니다.";
                    Attempt("작업 평면 방향 읽기", () =>
                    {
                        using var plane = workPlane.GetPlane();
                        var vertical = Math.Abs(plane.Normal.Z);
                        var direction = vertical < 1e-6 ? "수직" : vertical > 1 - 1e-6 ? "수평" : "경사";
                        detail += " · 방향 " + direction;
                    });
                }
                else
                {
                    detail = element.GetType() == typeof(Element)
                        ? "Revit에서 세부 종류와 카테고리를 제공하지 않는 요소입니다."
                        : $"Revit 분류 {element.GetType().Name} · 세부 카테고리 미제공";
                }
                if (doc.IsWorkshared)
                    Attempt("요소 작업세트 읽기", () =>
                    {
                        var workset = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                        if (workset != null) detail += " · 작업세트 " + workset.Name;
                    });
                return detail;
            }
        }
    }

    private static void ReadScheduleHeadings(ViewSchedule schedule, Action<string, string, string?> add)
    {
        if (schedule.IsTemplate) return;
        // 일람표 셀 API는 제목 영역만 요청해도 연결 요소를 포함한 전체 일람표의 표시 캐시를 만들 수 있다.
        // 이 검사는 필드 정의에 저장된 머리글만 직접 읽는다.
        var definition = schedule.Definition;
        foreach (var fieldId in definition.GetFieldOrder())
        {
            add("schedule-field:" + fieldId.IntegerValue, "열 머리글", definition.GetField(fieldId).ColumnHeading);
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
