using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace SunnyParameterManager.Core;

public sealed class ValueAuditProfile
{
    public string SearchText { get; set; } = "ND";
    public bool IgnoreCase { get; set; } = true;
    public bool IncludeLinks { get; set; } = true;

    [JsonIgnore]
    public bool UsesPlacedModelScope => string.Equals(SearchText, "ND", StringComparison.OrdinalIgnoreCase);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(SearchText) || SearchText.Length > 100 || SearchText.Any(char.IsControl))
            throw new InvalidOperationException("값 검토 검색어를 1~100자로 지정하세요.");
    }

    private StringComparison Comparison => IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public bool Matches(string? value) => value != null && (UsesPlacedModelScope
        ? HasSeparatedMatch(value)
        : value.Contains(SearchText, Comparison));

    public string MatchKind(string value)
    {
        if (string.Equals(value.Trim(), SearchText, Comparison)) return "값 전체";
        return HasSeparatedMatch(value) ? "구분된 값" : "문자열 일부";
    }

    private bool HasSeparatedMatch(string value)
    {
        for (int index = value.IndexOf(SearchText, Comparison); index >= 0; index = value.IndexOf(SearchText, index + 1, Comparison))
            if (!IsWordAt(value, index - 1) && !IsWordAt(value, index + SearchText.Length))
                return true;
        return false;
    }

    private static bool IsWordAt(string value, int index)
    {
        if ((uint)index >= (uint)value.Length) return false;
        if (index > 0 && char.IsSurrogatePair(value, index - 1)) index--;
        return Rune.TryGetRuneAt(value, index, out var rune) &&
            (Rune.IsLetterOrDigit(rune) ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
    }
}

public sealed record ValueAuditHit(string OwnerKey, string Kind, string Category, string Name, string ElementId,
    string FieldKey, string Field, string Value, string MatchKind, string Context, string Description = "");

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
