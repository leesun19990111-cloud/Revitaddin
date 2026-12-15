using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

public sealed record OpeningHostElement(string ElementId, string UniqueId, string Category, string Family,
    string Type, string Mark, string Level, string HostId, string HostType, string Placement = "", string ParentId = "",
    string Workset = "", string HostUniqueId = "");

public sealed record OpeningHostWarning(OpeningHostElement Element, string Description);

public sealed class OpeningHostSnapshot
{
    public List<OpeningHostWarning> Warnings { get; set; } = [];
    public List<OpeningHostElement> WithoutHost { get; set; } = [];
    public List<string> InstanceIds { get; set; } = [];
    public List<OpeningHostElement> OnStructuralWall { get; set; } = [];
    public bool HasSplitData { get; set; }
    public List<OpeningFootprint> Footprints { get; set; } = [];
    public List<OpeningWallSolid> StructuralWalls { get; set; } = [];
    public string CoordinateIssue { get; set; } = "";
}

public sealed record OpeningHostModel(string Name, OpeningHostSnapshot? Data, string Status = "");
public sealed record OpeningHostReview(OpeningHostModel Model, string Comparison, string Source,
    IReadOnlyList<OpeningHostWarning> Warnings, IReadOnlyList<OpeningHostElement> Missing, bool Compared = false);

public static partial class OpeningHostAudit
{
    public static (string Role, string Pair) ModelName(string name)
    {
        var match = ModelRole().Match(name);
        return match.Success ? (match.Groups["role"].Value.ToUpperInvariant(),
            (match.Groups["stem"].Value + match.Groups["suffix"].Value).ToUpperInvariant()) : ("", "");
    }

    public static List<OpeningHostReview> Review(IReadOnlyList<OpeningHostModel> models)
    {
        var sources = models.Where(m => ModelName(m.Name).Role == "SA").ToLookup(m => ModelName(m.Name).Pair);
        var reports = new List<OpeningHostReview>();
        foreach (var model in models.Where(m => ModelName(m.Name).Role == "A"))
        {
            var data = model.Data;
            if (data == null) { reports.Add(new(model, "A 모델 조회 불가", "", [], [])); continue; }
            var options = sources[ModelName(model.Name).Pair].Take(2).ToList();
            if (options.Count != 1)
            {
                reports.Add(new(model, options.Count == 0 ? "짝이 되는 SA 미등록" : "동명의 SA가 여러 개", "", data.Warnings, []));
                continue;
            }
            var source = options[0];
            if (source.Data == null) { reports.Add(new(model, "SA 조회 불가", source.Name, data.Warnings, [])); continue; }
            var present = data.InstanceIds.ToHashSet(StringComparer.Ordinal);
            reports.Add(new(model, "SA와 요소 고유 ID 대조", source.Name, data.Warnings,
                source.Data.OnStructuralWall.Where(item => !present.Contains(item.UniqueId)).ToList(), Compared: true));
        }
        return reports;
    }

    [GeneratedRegex(@"\A(?<stem>.+)[-_](?<role>SA|EX|A|S)(?<suffix>(?:[\s_.(-].*)?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModelRole();
}
