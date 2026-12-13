using Autodesk.Revit.DB;
using SunnyParameterManager.Bridge;

internal static class OpeningHostReaderTests
{
    internal static void Run(Action<bool, string> check)
    {
        var doc = new Document();
        var wallType = new ElementType { Name = "KAC-S-WA1100_구조벽" };
        var wall = new Wall { TypeId = wallType.Id };
        var level = new Element { Name = "지상2층" };
        var doorType = new FamilySymbol { Name = "KAC-A-DR1100_문", FamilyName = "시험 출입문",
            Family = new() { FamilyPlacementType = FamilyPlacementType.OneLevelBasedHosted } };
        var doorCategory = new Category { Id = new((long)BuiltInCategory.OST_Doors), Name = "문" };
        var failed = new FamilyInstance { Category = doorCategory, Symbol = doorType, LevelId = level.Id };
        failed.Parameters.Add(new() { Id = new((long)BuiltInParameter.ALL_MODEL_MARK), Value = "D-14" });
        var hosted = new FamilyInstance { Category = doorCategory, Symbol = doorType, Host = wall };
        var faceHosted = new FamilyInstance { Category = doorCategory, Symbol = doorType, HostFace = new() { ElementId = wall.Id } };
        var freeWindow = new FamilyInstance { Category = new() { Id = new((long)BuiltInCategory.OST_Windows), Name = "창" },
            Symbol = new() { Name = "비표준 창", Family = new() { FamilyPlacementType = FamilyPlacementType.OneLevelBased } } };
        doc.Elements.AddRange([wallType, wall, level, failed, hosted, faceHosted, freeWindow]);
        var failure = BuiltInFailures.CutFailures.InstanceNotCuttingAnything;
        doc.Warnings.Add(new(failure, "절단하지 않는 인스턴스", failed.Id));
        doc.Warnings.Add(new(failure, "Duplicate", failed.Id));
        doc.Warnings.Add(new(new(Guid.NewGuid()), "절단하지 않는 인스턴스", hosted.Id));
        var audit = OpeningHostReader.Read(doc, "PUS-시험-A");
        check(audit.Warnings.Count == 1 && audit.Warnings[0].Element is { Mark: "D-14", Level: "지상2층", Placement: "OneLevelBasedHosted" },
            "언어와 무관하게 Revit 절단 경고 ID로 읽고 동일 요소를 한 번 집계");
        check(audit.WithoutHost.Select(w => w.UniqueId).ToHashSet().SetEquals([failed.UniqueId, freeWindow.UniqueId]),
            "호스트 및 면 참조가 모두 없는 문·창 검사. 면에 호스트된 문은 제외");
        check(OpeningHostReader.Read(doc, "PUS-시험-SA").OnStructuralWall.Single().UniqueId == hosted.UniqueId,
            "SA에서 KAC-S 벽을 호스트로 사용한 KAC-A 패밀리만 대조 대상으로 읽음");
        check(OpeningHostReader.Read(doc, "PUS-시험-S").InstanceIds.Count == 0, "S 파일의 호스트 점검은 제외");
    }
}
