using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

public sealed class LibraryCodeRenameProfile
{
    public string SourcePrefix { get; set; } = "";
    public string TargetCode { get; set; } = "";

    public void Validate()
    {
        if (SourcePrefix == null || TargetCode == null || !Regex.IsMatch(SourcePrefix, @"\A[A-Z]{2}\z") ||
            !Regex.IsMatch(TargetCode, @"\A[A-Z]{2}[0-9]{4}\z") ||
            TargetCode.StartsWith(SourcePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("원본 접두어는 영문 대문자 2자, 새 코드는 다른 접두어와 숫자 4자리여야 합니다.");
    }

    internal Regex Pattern() => new(@"(?<![A-Za-z0-9])" + Regex.Escape(SourcePrefix) + @"[0-9]{4,6}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
}

public static class LibraryCodeRenames
{
    public const string QueryName = "패밀리·유형 라이브러리 코드";
    public const string FamilyKey = "sunny:library-family-name";
    public const string TypeKey = "sunny:library-type-name";
    public static bool IsNameKey(string key) => key is FamilyKey or TypeKey;

    public static RulePlan Plan(LibraryCodeRenameProfile profile, IEnumerable<ParameterRow> available, IEnumerable<ValueEdit> pending)
    {
        profile.Validate();
        var pattern = profile.Pattern();
        var plan = new RulePlan();
        var previous = pending.Where(e => IsNameKey(e.Original.ParameterKey)).ToDictionary(e => e.Original.Key);
        var names = available.Where(r => IsNameKey(r.ParameterKey)).DistinctBy(r => r.Key).ToList();
        var proposed = names.Select(r => (Row: r, Name: pattern.Replace(r.Raw, profile.TargetCode)))
            .Where(x => x.Name != x.Row.Raw).ToList();
        static (string, string, string) Key(ParameterRow row, string name) =>
            (row.ModelPath.ToUpperInvariant(), row.LibraryNameGroup ?? "", name.ToUpperInvariant());
        var occupied = names.ToLookup(r => Key(r, r.Raw));
        var requested = proposed.ToLookup(x => Key(x.Row, x.Name));
        foreach (var (row, name) in proposed)
        {
            var key = Key(row, name);
            var problem = string.IsNullOrEmpty(row.LibraryNameGroup) ? "이름 중복을 검사할 패밀리 식별 정보가 없습니다." :
                row.BlockReason.Length > 0 ? row.BlockReason :
                occupied[key].Any(r => r.Key != row.Key) || requested[key].Count() > 1 ? "같은 범위에 변경 후 이름이 중복됩니다." : "";
            if (problem.Length > 0)
            {
                plan.Notes.Add($"{row.ModelTitle} / {row.Name} / {row.Raw} → {name} · {problem}");
                continue;
            }
            if (previous.TryGetValue(row.Key, out var prior) && (prior.Mode != "이름 변경" || prior.Value != name ||
                prior.LibraryCodeRename?.SourcePrefix != profile.SourcePrefix || prior.LibraryCodeRename.TargetCode != profile.TargetCode))
                throw new InvalidOperationException($"{row.ModelTitle} / {row.Raw}: 기존 이름 변경 예정과 충돌합니다.");
            plan.Edits.Add(new ValueEdit
            {
                Original = row, Mode = "이름 변경", Value = name, LibraryCodeRename = profile,
                Reason = $"라이브러리 코드 {profile.SourcePrefix} → {profile.TargetCode}"
            });
        }
        plan.MatchedOwners = proposed.Count;
        plan.Notes.Insert(0, $"패밀리명 {plan.Edits.Count(e => e.Original.ParameterKey == FamilyKey):N0}개 · 유형명 {plan.Edits.Count(e => e.Original.ParameterKey == TypeKey):N0}개 변경 예정 · 제외 {proposed.Count - plan.Edits.Count:N0}개");
        return plan;
    }
}
