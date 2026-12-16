using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using SunnyParameterManager.Bridge;
using SunnyParameterManager.Core;

internal static class ValueAuditPlacementTests
{
    internal static void Run(Action<bool, string> check)
    {
        var doc = new Document { IsWorkshared = true, ProjectInformation = new() };
        doc.Worksets.Add(new() { Name = "ND-검토 작업세트", Id = new(5) });
        var used = new FamilySymbol { Name = "ND-사용 유형" };
        var unused = new FamilySymbol { Name = "ND-미사용 유형", Family = used.Family };
        var door = new Element { TypeId = used.Id, WorksetId = new(5) };
        var secondDoor = new Element { TypeId = used.Id, Location = null };
        var annotation = new Element { ViewSpecific = true, TypeId = used.Id };
        var legend = new Element { TypeId = unused.Id, Category = new() { Id = new((long)BuiltInCategory.OST_PreviewLegendComponents) } };
        var linked = new RevitLinkInstance { TypeId = unused.Id };
        var material = new Material { Name = "ND-연결재료" };
        var unrelatedMaterial = new Material { Name = "ND-무관재료" };
        var room = new Room { Category = new() { Id = new((long)BuiltInCategory.OST_Rooms) }, Number = "007" };
        var unplaced = new Room { Category = room.Category, Location = null };
        var unrelated = new Element { Category = null };
        doc.Elements.AddRange([used, unused, door, secondDoor, annotation, legend, linked, room, unplaced, unrelated,
            material, unrelatedMaterial, new ViewSheet(), new Sketch(), new BasePoint()]);
        Add(door, "조치 일자 및 내용", "2026-12-04 / ND");
        Add(door, "조치 주체", "ND");
        Add(door, "조치 주체 유사 항목", "ND");
        Add(door, "실명", "ND");
        Add(used, "재료명", "", spec: SpecTypeId.Reference.Material).MaterialId = material.Id;
        Add(used, "제작정보", "Standard-01");
        Add(used, "IFC 기본 별칭 무관", "ND", BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
        Add(used, "개수", "3", spec: SpecTypeId.Int.Integer);
        Add(doc.ProjectInformation!, "건축물번호", "ND");
        Add(doc.ProjectInformation!, "정의 전용", "ND");
        Add(annotation, "업체명", "ND");
        Add(legend, "업체명", "ND");

        var building = Inspect("모델-EX_P95_LTY.rvt");
        var hits = building.Hits;
        check(building.NdScope == NdAuditScope.ModelTypes &&
            hits.Select(h => h.Field).ToHashSet().SetEquals(["유형명", "작업세트", "다음으로 IFC로 내보내기",
                "조치 일자 및 내용", "조치 주체", "재료명", "건축물번호"]),
            "건축·구조·외장 ND는 지정 속성과 두 조치 항목만 검사");
        check(hits.Count == 7 && hits.Where(h => h.Kind != "프로젝트 정보").All(h => h.PlacementCount == 2) &&
            hits.Single(h => h.Field == "건축물번호").PlacementCount == null &&
            hits.Single(h => h.Field == "재료명").Value == material.Name,
            "실제 배치된 유형만 집계하고 작업세트·재료 참조·프로젝트 정보·유형별 개수 확인");

        Add(room, "이름", "ND-공간", BuiltInParameter.ROOM_NAME);
        Add(room, "점유", "영역 ND", BuiltInParameter.ROOM_OCCUPANCY);
        Add(room, "기존 실번호", "ND");
        Add(room, "계약번호", "ND");
        Add(room, "실내재료마감-천장", "ND");
        Add(room, "비고", "ND");
        Add(room, "조치 주체", "ND");
        Add(room, "설명", "standard");
        Add(unplaced, "실명", "ND");
        var space = Inspect("모델-SP.rvt");
        check(space.NdScope == NdAuditScope.Rooms && space.Hits.Count == 5 &&
            space.Hits.All(h => h.Kind == "룸" && h.Name == "007 · ND-공간" && h.PlacementCount == null) &&
            space.Hits.Select(h => h.Field).ToHashSet().SetEquals(["이름", "점유", "기존 실번호", "계약번호", "실내재료마감-천장"]),
            "SP는 실제 배치 룸과 지정 필드의 독립 ND만 검사");
        check(Inspect("판정불가.rvt") is { OutOfScope: true, Hits.Count: 0 }, "파일 구분을 알 수 없으면 별도로 표시");
        var configured = new ValueAuditProfile { RoomFields = ["비고", "기존실번호"], ModelFields = ["조치주체"] };
        check(Inspect("모델-SP.rvt", configured).Hits.Select(h => h.Field).ToHashSet().SetEquals(["비고", "기존 실번호"]),
            "SP의 사용자 지정 문자 필드와 기존 별칭만 검사");
        check(Inspect("모델-SA.rvt", configured).Hits.Select(h => h.Field).SequenceEqual(["조치 주체"]),
            "건축 모델의 지정 항목 검사에서 유형명·작업세트·기본 IFC 필드 제외");

        ValueAuditSnapshot Inspect(string file, ValueAuditProfile? profile = null)
        {
            var result = new ValueAuditSnapshot();
            NdAuditReader.Read(doc, file, profile ?? new(), result, (_, action) => action(), _ => { });
            return result;
        }
    }

    private static Parameter Add(Element owner, string field, string value, BuiltInParameter? builtin = null, ForgeTypeId? spec = null)
    {
        var parameter = new Parameter
        {
            Id = new(builtin is { } id ? (long)id : owner.Parameters.Count + 200),
            Value = value, Definition = new() { Name = field, Spec = spec ?? SpecTypeId.String.Text }
        };
        owner.Parameters.Add(parameter);
        return parameter;
    }
}
