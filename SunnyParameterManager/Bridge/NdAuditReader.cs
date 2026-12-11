using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal static class NdAuditReader
{
    private static readonly (BuiltInParameter, string)[] RoomKeys =
        [(BuiltInParameter.ROOM_NAME, "이름"), (BuiltInParameter.ROOM_NUMBER, "번호"), (BuiltInParameter.ROOM_OCCUPANCY, "점유")];
    private static readonly (BuiltInParameter, string)[] InstanceKeys =
        [(BuiltInParameter.IFC_EXPORT_ELEMENT_AS, "다음으로 IFC로 내보내기")];
    private static readonly (BuiltInParameter, string)[] TypeKeys =
        [(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS, "다음으로 IFC로 내보내기")];

    internal static void Read(Document doc, string source, ValueAuditProfile profile, ValueAuditSnapshot result,
        Action<string, Action> attempt, Action<string> step)
    {
        var scope = NdAuditFields.Scope(source);
        result.NdScope = scope;
        if (scope == NdAuditScope.Unsupported)
        {
            result.CoverageNotes.Add("파일명에서 SP·SA·A·S·EX 구분을 찾을 수 없어 ND 검토 대상에서 제외했습니다.");
            return;
        }

        var fields = NdAuditFields.FieldsFor(scope, profile);
        var selected = fields.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0)
        {
            result.CoverageNotes.Add("이 모델 구분에 지정된 ND 검토 항목이 없습니다.");
            return;
        }
        var textType = SpecTypeId.String.Text;
        var multilineType = SpecTypeId.String.MultilineText;
        var urlType = SpecTypeId.String.Url;
        var materialType = SpecTypeId.Reference.Material;
        if (scope == NdAuditScope.Rooms)
        {
            step("배치 룸의 지정 매개변수에서 ND 조회");
            using var rooms = new FilteredElementCollector(doc);
            foreach (var room in rooms.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                attempt("배치 룸의 지정 매개변수 읽기", () =>
                {
                    if (room.Location == null) return;
                    var name = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "";
                    var label = string.Join(" · ", new[] { room.Number, name }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    var context = doc.GetElement(room.LevelId)?.Name ?? "";
                    ReadFields(room, "룸", label, context, null, RoomKeys);
                });
            result.CoverageNotes.Add($"SP · 모델에 배치된 룸에서 지정한 {selected.Count}개 매개변수 값만 검사했습니다.");
            return;
        }

        step("실제 배치 요소와 작업세트의 지정 속성 조회");
        var worksets = selected.Contains("작업세트") && doc.IsWorkshared ? doc.GetWorksetTable() : null;
        var worksetNames = new Dictionary<WorksetId, string?>();
        var hitTypes = new List<(int Index, ElementId TypeId)>();
        var uses = ValueAuditPlacements.ReadTypes(doc, (instance, type) =>
        {
            var start = result.Hits.Count;
            var label = type.Name;
            if (worksets != null)
                attempt("배치 요소의 작업세트 읽기", () =>
                {
                    var id = instance.WorksetId;
                    if (!worksetNames.TryGetValue(id, out var name))
                        worksetNames[id] = name = worksets.GetWorkset(id)?.Name;
                    Add(instance, "인스턴스", label, "", null, "workset", "작업세트", name);
                });
            attempt("배치 요소의 지정 매개변수 읽기", () => ReadFields(instance, "인스턴스", label, "", null, InstanceKeys));
            if (result.Hits.Count == start) return;
            var context = "";
            attempt("배치 요소의 레벨 읽기", () => context = doc.GetElement(instance.LevelId)?.Name ?? "");
            for (int i = start; i < result.Hits.Count; i++)
            {
                result.Hits[i] = result.Hits[i] with { Context = context };
                hitTypes.Add((i, type.Id));
            }
        }, attempt);

        foreach (var (index, typeId) in hitTypes)
            result.Hits[index] = result.Hits[index] with { PlacementCount = uses[typeId].Count };
        step("배치된 유형과 프로젝트 정보의 지정 속성 조회");
        foreach (var (type, count) in uses.Values)
            attempt("사용 유형의 지정 속성 읽기", () =>
            {
                Add(type, "유형", type.Name, "", count, "type-name", "유형명", type.Name);
                ReadFields(type, "유형", type.Name, "", count, TypeKeys);
            });
        if (doc.ProjectInformation is { } projectInfo)
            attempt("프로젝트 정보의 지정 속성 읽기", () =>
                ReadFields(projectInfo, "프로젝트 정보", Path.GetFileNameWithoutExtension(source), "", null, []));
        result.CoverageNotes.Add("SA·A·S·EX · 실제 배치 요소와 사용 유형 및 프로젝트 정보에서 지정한 속성만 검사했습니다. 개수는 유형별 실제 배치 수입니다.");
        result.CoverageNotes.Add("재료명은 지정 매개변수 값 또는 그 매개변수가 직접 가리키는 재료 이름을 검사했습니다.");

        void ReadFields(Element owner, string kind, string label, string context, int? count,
            (BuiltInParameter Id, string Field)[] builtIns)
        {
            foreach (var (id, field) in builtIns)
            {
                if (!selected.Contains(field)) continue;
                attempt("지정 기본 매개변수 읽기", () =>
                {
                    if (owner.get_Parameter(id) is { } parameter) ReadParameter(parameter, field);
                });
            }
            // 표시되는 매개변수의 정의를 고른 후에만 값을 읽는다. 전체 집합의 StorageType은 읽지 않는다.
            foreach (var parameter in owner.GetOrderedParameters())
                attempt("지정 매개변수 값 읽기", () =>
                {
                    var id = parameter.Id.Value;
                    if (id is (long)BuiltInParameter.ELEM_PARTITION_PARAM or (long)BuiltInParameter.SYMBOL_NAME_PARAM or
                        (long)BuiltInParameter.ALL_MODEL_TYPE_NAME || builtIns.Any(p => (long)p.Id == id)) return;
                    if (parameter.Definition is not { } definition || !fields.TryGetValue(definition.Name, out var field))
                        return;
                    if (kind == "프로젝트 정보" && field is "유형명" or "개수" or "작업세트" or "다음으로 IFC로 내보내기") return;
                    ReadParameter(parameter, field);
                });

            void ReadParameter(Parameter parameter, string field)
            {
                if (!parameter.HasValue || parameter.Definition is not { } definition) return;
                using var dataType = definition.GetDataType();
                var value = dataType == textType || dataType == multilineType || dataType == urlType ? parameter.AsString() :
                    field == "재료명" && dataType == materialType ? (doc.GetElement(parameter.AsElementId()) as Material)?.Name : null;
                if (!profile.Matches(value)) return;
                var key = parameter.IsShared ? "guid:" + parameter.GUID : "id:" +
                    parameter.Id.Value.ToString(CultureInfo.InvariantCulture);
                Add(owner, kind, label, context, count, key, field, value);
            }
        }

        void Add(Element owner, string kind, string label, string context, int? count, string key, string field, string? value)
        {
            if (value == null || !selected.Contains(field) || !profile.Matches(value)) return;
            var id = owner.Id.Value.ToString(CultureInfo.InvariantCulture);
            result.Hits.Add(new("element:" + id, kind, owner.Category?.Name ?? kind, label, id,
                key, field, value, profile.MatchKind(value), context) { PlacementCount = count });
        }
    }
}
