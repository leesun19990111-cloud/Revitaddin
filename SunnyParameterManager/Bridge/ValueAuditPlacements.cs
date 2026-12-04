using Autodesk.Revit.DB;

namespace SunnyParameterManager.Bridge;

internal sealed class ValueAuditPlacements(Document doc)
{
    private readonly HashSet<ElementId> materialIds = [];
    internal Dictionary<long, int> TypeUses { get; } = [];
    internal Dictionary<long, int> FamilyUses { get; } = [];

    internal static bool IsLegendComponent(Category? category) => category?.Id.Value is
        (long)BuiltInCategory.OST_LegendComponents or (long)BuiltInCategory.OST_PreviewLegendComponents;

    internal static bool IsPlacedModelElement(Element element, Category? category) =>
        category?.CategoryType == CategoryType.Model && !IsLegendComponent(category) && !element.ViewSpecific &&
        element is not (ElementType or Family or View or Sketch or SketchPlane or DatumPlane or BasePoint or Material or
            AppearanceAssetElement or FilterElement or ParameterElement or ProjectInfo) &&
        element is not SpatialElement { Location: null };

    internal void AddMaterial(ElementId id)
    {
        if (id.Value > 0) materialIds.Add(id);
    }

    internal void Read(Action<Element, bool> read, Action<string, Action> attempt, Action<string> step)
    {
        step("모델에 배치된 요소와 사용 재료 조회");
        using (var collector = new FilteredElementCollector(doc))
        {
            foreach (var element in collector.WhereElementIsNotElementType())
                attempt("배치 요소 확인", () =>
                {
                    var category = element.Category;
                    if (!IsPlacedModelElement(element, category)) return;
                    var id = element.GetTypeId();
                    if (id != ElementId.InvalidElementId)
                        TypeUses[id.Value] = TypeUses.GetValueOrDefault(id.Value) + 1;
                    if (element is not (RevitLinkInstance or SpatialElement))
                    {
                        if (category!.HasMaterialQuantities)
                            attempt("배치 요소의 형상 재료 확인", () =>
                            {
                                foreach (var material in element.GetMaterialIds(false)) AddMaterial(material);
                            });
                        attempt("배치 요소의 페인트 재료 확인", () =>
                        {
                            foreach (var material in element.GetMaterialIds(true)) AddMaterial(material);
                        });
                    }
                    attempt("요소 속성 읽기", () => read(element, true));
                });
        }

        step("배치 요소가 사용하는 유형·패밀리 조회");
        foreach (var (id, count) in TypeUses)
            attempt("사용 유형 확인", () =>
            {
                if (doc.GetElement(new ElementId(id)) is not ElementType type) return;
                if (type is FamilySymbol symbol && symbol.Family is { } family)
                    FamilyUses[family.Id.Value] = FamilyUses.GetValueOrDefault(family.Id.Value) + count;
                attempt("유형 속성 읽기", () => read(type, true));
            });

        foreach (var id in FamilyUses.Keys)
            attempt("패밀리 속성 읽기", () =>
            {
                if (doc.GetElement(new ElementId(id)) is Family family) read(family, false);
            });

        step("배치 요소에 연결된 재료·모양 이름 조회");
        var appearanceIds = new HashSet<ElementId>();
        foreach (var id in materialIds)
            attempt("재료 속성 읽기", () =>
            {
                if (doc.GetElement(id) is not Material material) return;
                if (material.AppearanceAssetId is { Value: > 0 } appearance) appearanceIds.Add(appearance);
                read(material, false);
            });
        foreach (var id in appearanceIds)
            attempt("모양 이름 읽기", () =>
            {
                if (doc.GetElement(id) is AppearanceAssetElement appearance) read(appearance, false);
            });
    }
}
