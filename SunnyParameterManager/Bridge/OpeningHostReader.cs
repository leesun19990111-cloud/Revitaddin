using Autodesk.Revit.DB;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal static class OpeningHostReader
{
    internal static OpeningHostSnapshot Read(Document doc, string modelName)
    {
        var result = new OpeningHostSnapshot();
        var role = OpeningHostAudit.ModelName(modelName).Role;
        if (role is not ("A" or "SA")) return result;

        if (role == "A")
        {
            var failure = BuiltInFailures.CutFailures.InstanceNotCuttingAnything.Guid;
            var reported = new HashSet<long>();
            foreach (var warning in doc.GetWarnings())
            {
                if (warning.GetFailureDefinitionId().Guid != failure) continue;
                var description = warning.GetDescriptionText();
                foreach (var id in warning.GetFailingElements())
                {
                    if (!reported.Add(id.Value)) continue;
                    var element = doc.GetElement(id);
                    if (element is FamilyInstance instance)
                    {
                        if (IsDoorOrWindow(instance) || IsArchitecture(instance))
                            result.Warnings.Add(new(ReadElement(instance), description));
                    }
                    else if (element == null)
                        result.Warnings.Add(new(new(Id(id), "", "", "", "", "", "", "", ""), description));
                }
            }
        }

        using var collector = new FilteredElementCollector(doc);
        foreach (var instance in collector.OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>())
        {
            if (instance.ViewSpecific) continue;
            if (role == "A")
            {
                result.InstanceIds.Add(instance.UniqueId);
                if (IsDoorOrWindow(instance) && instance.Host == null && instance.HostFace == null)
                    result.WithoutHost.Add(ReadElement(instance));
            }
            else if (IsArchitecture(instance) && instance.Host is Wall wall &&
                doc.GetElement(wall.GetTypeId())?.Name.StartsWith("KAC-S-", StringComparison.OrdinalIgnoreCase) == true)
                result.OnStructuralWall.Add(ReadElement(instance));
        }
        return result;

        OpeningHostElement ReadElement(FamilyInstance instance)
        {
            var host = instance.Host;
            var reference = host == null ? instance.HostFace : null;
            var hostId = host?.Id ?? reference?.ElementId;
            var hostType = host == null ? reference == null ? "" : "면·링크 참조" : doc.GetElement(host.GetTypeId())?.Name ?? host.Name;
            return new(Id(instance.Id), instance.UniqueId, instance.Category?.Name ?? "",
                instance.Symbol.FamilyName, instance.Symbol.Name,
                instance.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "",
                doc.GetElement(instance.LevelId)?.Name ?? "", Id(hostId), hostType,
                instance.Symbol.Family.FamilyPlacementType.ToString(), Id(instance.SuperComponent?.Id));
        }
    }

    private static bool IsDoorOrWindow(FamilyInstance instance) => instance.Category?.Id.Value is
        (long)BuiltInCategory.OST_Doors or (long)BuiltInCategory.OST_Windows;

    private static bool IsArchitecture(FamilyInstance instance)
    {
        var type = instance.Symbol.Name;
        return (type.StartsWith("KAC-", StringComparison.OrdinalIgnoreCase) ? type : instance.Symbol.FamilyName)
            .StartsWith("KAC-A-", StringComparison.OrdinalIgnoreCase);
    }

    private static string Id(ElementId? id) => id == null || id == ElementId.InvalidElementId
        ? "" : id.Value.ToString(CultureInfo.InvariantCulture);
}
