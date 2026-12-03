namespace SunnyParameterManager.Core;

public sealed class ValueAuditProfile
{
    public string SearchText { get; set; } = "ND";
    public bool IgnoreCase { get; set; } = true;
    public bool IncludeLinks { get; set; } = true;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(SearchText) || SearchText.Length > 100 || SearchText.Any(char.IsControl))
            throw new InvalidOperationException("값 검토 검색어를 1~100자로 지정하세요.");
    }

    public bool Matches(string? value) => value?.Contains(SearchText, IgnoreCase
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == true;

    public string MatchKind(string value)
    {
        var comparison = IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(value.Trim(), SearchText, comparison)) return "값 전체";
        static bool Word(char ch) => char.IsAsciiLetterOrDigit(ch);
        for (int index = value.IndexOf(SearchText, comparison); index >= 0; index = value.IndexOf(SearchText, index + 1, comparison))
        {
            var end = index + SearchText.Length;
            if ((index == 0 || !Word(value[index - 1])) && (end == value.Length || !Word(value[end])))
                return "구분된 값";
        }
        return "문자열 일부";
    }
}

public sealed record ValueAuditHit(string OwnerKey, string Kind, string Category, string Name, string ElementId,
    string FieldKey, string Field, string Value, string MatchKind, string Context);

public sealed record ValueAuditLink(string Path, string Name, string Issue = "");

public sealed class ValueAuditSnapshot
{
    public List<ValueAuditHit> Hits { get; set; } = [];
    public List<ValueAuditLink> Links { get; set; } = [];
    public List<string> Issues { get; set; } = [];
    public List<string> CoverageNotes { get; set; } = [];
}

public sealed class ValueAuditModel
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Selected { get; set; }
    public HashSet<string> Parents { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ValueAuditSnapshot? Data { get; set; }
    public string Issue { get; set; } = "";
    public string Status => Data != null ? (Data.Issues.Count == 0 ? "완료" : "일부 조회")
        : Issue.Length == 0 ? "미조회" : "조회 불가";
    public string Connection => string.Join(" · ", (Selected ? new[] { "선택 모델" } : Array.Empty<string>())
        .Concat(Parents.Order(StringComparer.OrdinalIgnoreCase).Select(name => name + "에서 연결")));
    public int? ObjectCount => Data?.Hits.Select(h => h.OwnerKey).Distinct(StringComparer.Ordinal).Count();
    public int? HitCount => Data?.Hits.Count;
}
