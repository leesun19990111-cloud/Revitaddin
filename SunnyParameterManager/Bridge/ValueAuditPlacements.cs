using Autodesk.Revit.DB;

namespace SunnyParameterManager.Bridge;

internal static class ValueAuditPlacements
{
    internal static bool IsLegendComponent(Category? category) => category?.Id.Value is
        (long)BuiltInCategory.OST_LegendComponents or (long)BuiltInCategory.OST_PreviewLegendComponents;

    internal static bool IsPlacedModelElement(Element element, Category? category) =>
        category?.CategoryType == CategoryType.Model && !IsLegendComponent(category) && !element.ViewSpecific &&
        element is not (ElementType or Family or View or Sketch or SketchPlane or DatumPlane or BasePoint or Material or
            AppearanceAssetElement or FilterElement or ParameterElement or ProjectInfo or RevitLinkInstance) &&
        element is not SpatialElement { Location: null };

    internal static Dictionary<ElementId, (ElementType Type, int Count)> ReadTypes(Document doc,
        Action<Element, ElementType> visit, Action<string, Action> attempt)
    {
        var uses = new Dictionary<ElementId, (ElementType Type, int Count)>();
        using var collector = new FilteredElementCollector(doc);
        foreach (var element in collector.WhereElementIsNotElementType())
            attempt("모델 공간 배치 확인", () =>
            {
                if (!IsPlacedModelElement(element, element.Category)) return;
                var id = element.GetTypeId();
                if (id == ElementId.InvalidElementId) return;
                if (!uses.TryGetValue(id, out var prior))
                {
                    if (doc.GetElement(id) is not ElementType type) return;
                    prior = (type, 0);
                }
                uses[id] = (prior.Type, prior.Count + 1);
                attempt("배치 요소의 지정 속성 읽기", () => visit(element, prior.Type));
            });
        return uses;
    }
}
