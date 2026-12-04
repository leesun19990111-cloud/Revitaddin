using Autodesk.Revit.DB;
using SunnyParameterManager.Bridge;

internal static class ValueAuditPlacementTests
{
    internal static void Run(Action<bool, string> check)
    {
        var doc = new Document();
        var doorFamily = new Family { Name = "ND 문 패밀리" };
        var unusedFamily = new Family { Name = "미사용 ND 패밀리" };
        var placedType = new FamilySymbol { Name = "ND 문 유형", Family = doorFamily };
        var secondType = new FamilySymbol { Name = "ND 다른 문", Family = doorFamily };
        var unusedType = new FamilySymbol { Name = "미사용 ND 유형", Family = doorFamily };
        var viewOnlyType = new FamilySymbol { Name = "뷰 전용 ND 유형", Family = unusedFamily };
        var material = new Material { Name = "연결된 ND 재료" };
        var painted = new Material { Name = "ND 페인트" };
        var assigned = new Material { Name = "사용 유형의 ND 재료" };
        var unusedMaterial = new Material { Name = "미사용 ND 재료" };
        var appearance = new AppearanceAssetElement { Name = "ND 모양" };
        var unusedAppearance = new AppearanceAssetElement { Name = "미사용 ND 모양" };
        material.AppearanceAssetId = appearance.Id;
        unusedMaterial.AppearanceAssetId = unusedAppearance.Id;
        var door = new Element { TypeId = placedType.Id, Category = new() { HasMaterialQuantities = true } };
        door.MaterialIds.Add(material.Id);
        door.PaintMaterialIds.Add(painted.Id);
        var secondDoor = new Element { TypeId = placedType.Id, Location = null };
        var thirdDoor = new Element { TypeId = secondType.Id };
        var annotation = new Element { ViewSpecific = true, TypeId = viewOnlyType.Id };
        annotation.MaterialIds.Add(unusedMaterial.Id);
        var detailDoor = new Element { ViewSpecific = true, TypeId = placedType.Id };
        var legend = new Element { TypeId = unusedType.Id, Category = new() { Id = new((long)BuiltInCategory.OST_LegendComponents) } };
        var preview = new Element { TypeId = unusedType.Id, Category = new() { Id = new((long)BuiltInCategory.OST_PreviewLegendComponents) } };
        var placedRoom = new SpatialElement { Name = "배치된 ND 룸" };
        var unplacedRoom = new SpatialElement { Name = "미배치 ND 룸", Location = null };
        doc.Elements.AddRange([doorFamily, unusedFamily, placedType, secondType, unusedType, viewOnlyType,
            material, painted, assigned, unusedMaterial, appearance, unusedAppearance, door, secondDoor, thirdDoor,
            annotation, detailDoor, legend, preview, placedRoom, unplacedRoom, new Sketch(), new SketchPlane(),
            new BasePoint(), new ViewSheet(), new FilterElement(), new ParameterElement(), new ProjectInfo(),
            new Element { Category = new() { CategoryType = CategoryType.Annotation } }, new Element { Category = null }]);
        var visited = new List<Element>();
        var placements = new ValueAuditPlacements(doc);
        placements.Read((e, canReferenceMaterial) =>
        {
            visited.Add(e);
            if (e == placedType && canReferenceMaterial) placements.AddMaterial(assigned.Id);
        }, (_, action) => action(), _ => { });
        check(visited.Take(4).ToHashSet().SetEquals([door, secondDoor, thirdDoor, placedRoom]) &&
            placements.TypeUses.Count == 2 && placements.TypeUses[placedType.Id.Value] == 2 &&
            placements.FamilyUses.Count == 1 && placements.FamilyUses[doorFamily.Id.Value] == 3,
            "ND 검토의 실제 모델 배치 수 집계, 뷰 전용·범례·미배치 룸 제외");
        check(visited.ToHashSet().SetEquals([door, secondDoor, thirdDoor, placedRoom, placedType, secondType, doorFamily,
                material, painted, assigned, appearance]) && visited.Count == 11,
            "배치 타입과 사용 패밀리·재료·모양만 한 번씩 읽고 미사용 정의 제외");
    }
}
