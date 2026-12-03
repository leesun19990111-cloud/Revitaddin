using System.Xml.Linq;

namespace SunnyParameterManager.Core;

public static class WorkerRegistration
{
    public const string ManifestName = "SunnyParameterManager.Standalone.addin";
    public const string AddInId = "93D57AE8-E6B2-4B09-B5D6-14C963F0EC16";
    public const string BridgeFile = "SunnyParameterManager.Standalone.Bridge.dll";
    public const string CoreFile = "SunnyParameterManager.Standalone.Core.dll";
    public const string EntryPoint = "SunnyParameterManager.Bridge.WorkerApplication";
    public const string VendorId = "Sunny";
    public const string SessionVariable = "SUNNY_STANDALONE_PARAMETER_SESSION";
    public const string TokenVariable = "SUNNY_STANDALONE_PARAMETER_TOKEN";

    public static string BridgeDirectory(string localApplicationData) =>
        Path.Combine(localApplicationData, "SunnyTools", "ParameterManager", "Revit2026Bridge");

    public static bool IsOwned(XDocument document, string id)
    {
        var entries = document.Root?.Elements().ToArray();
        if (document.Root?.Name != "RevitAddIns" || entries?.Length != 1) return false;
        var addIn = entries[0];
        return addIn.Name == "AddIn" && (string?)addIn.Attribute("Type") == "Application" &&
            Guid.TryParse((string?)addIn.Element("AddInId"), out var registered) && registered == Guid.Parse(id) &&
            (string?)addIn.Element("VendorId") == VendorId && (string?)addIn.Element("FullClassName") == EntryPoint;
    }
}
