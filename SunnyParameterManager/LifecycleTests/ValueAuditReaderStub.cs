using Autodesk.Revit.DB;
using SunnyParameterManager.Core;

namespace SunnyParameterManager.Bridge;

internal static class ValueAuditReader
{
    internal static string ResolveSource(string source, Action<string> step) => source;
    internal static ValueAuditSnapshot Read(Document doc, string source, ValueAuditProfile profile, Action<string> step)
        => new() { Hits = [new("element:123", "유형", "벽", "ND 벽", "123", "name", "유형명", "ND 벽", "구분된 값", "")] };
}

internal static class OpeningHostReader
{
    internal static OpeningHostSnapshot Read(Document doc, string modelName) => new();
}

internal static class OpeningSplitReader
{
    internal static OpeningHostSnapshot Read(Document doc, string modelName, OpeningSplitSettings settings) => new() { HasSplitData = true };
}
