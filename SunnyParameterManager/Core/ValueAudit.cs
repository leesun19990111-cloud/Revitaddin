using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

public sealed class ValueAuditProfile
{
    public string SearchText { get; set; } = "ND";
    public bool IgnoreCase { get; set; } = true;
    public bool IncludeLinks { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RoomFields { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ModelFields { get; set; }

    [JsonIgnore]
    public bool UsesPlacedModelScope => string.Equals(SearchText, "ND", StringComparison.OrdinalIgnoreCase);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(SearchText) || SearchText.Length > 100 || SearchText.Any(char.IsControl))
            throw new InvalidOperationException("값 검토 검색어를 1~100자로 지정하세요.");
        foreach (var fields in new[] { RoomFields, ModelFields })
            if (fields != null && (!UsesPlacedModelScope || !RulePlanner.ValidNames(fields, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("ND 검토 항목은 SP 및 SA·A·S·EX별로 중복 없는 이름을 지정하세요.");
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

public enum NdAuditScope { Unsupported, Rooms, ModelTypes }

public static class NdAuditFields
{
    private static readonly Regex Discipline = new(@"(?:^|[-_ .])(?<role>SP|SA|EX|S|A)(?=$|[-_ .(])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, string> RoomFields = Aliases(
        [.. RoomReviewRules.Fields, "이름", "계약번호", "점유"], ("기존실번호", "기존 실번호"));
    private static readonly Dictionary<string, string> ModelFields = Aliases(
        ["유형명", "개수", "다음으로 IFC로 내보내기", "작업세트", "공항코드", "건축물번호", "제작근거", "제작정보",
         "IsExternal", "층", "KBIMS-부위코드", "조달청표준공사코드", "재료명", "업체명", "계약번호",
         "조치 일자 및 내용", "조치 주체"],
        ("다음으로IFC내보내기", "다음으로 IFC로 내보내기"), ("다음으로 IFC 내보내기", "다음으로 IFC로 내보내기"),
        ("제작 근거", "제작근거"), ("제작 정보", "제작정보"), ("계약 번호", "계약번호"), ("건축물 번호", "건축물번호"),
        ("조치일자 및 내용", "조치 일자 및 내용"), ("조치주체", "조치 주체"));

    public static NdAuditScope Scope(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
        var matches = Discipline.Matches(name);
        if (matches.Count == 0) return NdAuditScope.Unsupported;
        return matches[^1].Groups["role"].Value.Equals("SP", StringComparison.OrdinalIgnoreCase)
            ? NdAuditScope.Rooms : NdAuditScope.ModelTypes;
    }

    public static string? Field(NdAuditScope scope, string name) => FieldsFor(scope, null).GetValueOrDefault(name);

    public static IReadOnlyDictionary<string, string> FieldsFor(NdAuditScope scope, ValueAuditProfile? profile)
    {
        if (scope == NdAuditScope.Unsupported) return new Dictionary<string, string>();
        var defaults = scope == NdAuditScope.Rooms ? RoomFields : ModelFields;
        var selection = scope == NdAuditScope.Rooms ? profile?.RoomFields : profile?.ModelFields;
        if (selection == null) return defaults;
        var names = selection.Select(name => defaults.GetValueOrDefault(name, name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var configured = defaults.Where(pair => names.Contains(pair.Value)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names) configured.TryAdd(name, name);
        return configured;
    }

    private static Dictionary<string, string> Aliases(string[] names, params (string Name, string Canonical)[] alternatives)
    {
        var fields = names.ToDictionary(name => name, name => name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, canonical) in alternatives) fields.Add(name, canonical);
        return fields;
    }
}

public sealed record ValueAuditHit(string OwnerKey, string Kind, string Category, string Name, string ElementId,
    string FieldKey, string Field, string Value, string MatchKind, string Context, string Description = "")
{
    public int? PlacementCount { get; init; }
}

public sealed record ValueAuditLink(string Path, string Name, string Issue = "");

public sealed class ValueAuditSnapshot
{
    public NdAuditScope? NdScope { get; set; }
    [JsonIgnore] public bool OutOfScope => NdScope == NdAuditScope.Unsupported;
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
    public string Status => Data != null ? (Data.OutOfScope ? "대상 제외" : Data.Issues.Count == 0 ? "완료" : "일부 조회")
        : Issue.Length == 0 ? "미조회" : "조회 불가";
    public string Connection => string.Join(" · ", (Selected ? new[] { "선택 모델" } : Array.Empty<string>())
        .Concat(Parents.Order(StringComparer.OrdinalIgnoreCase).Select(name => name + "에서 연결")));
    public int? ObjectCount => Data is { OutOfScope: false } data ? data.Hits.Select(h => h.OwnerKey).Distinct(StringComparer.Ordinal).Count() : null;
    public int? HitCount => Data is { OutOfScope: false } data ? data.Hits.Count : null;
}
