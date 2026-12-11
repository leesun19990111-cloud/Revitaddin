using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

// SP 공간파일과 SA 건축파일의 프로젝트 정보만 지원한다. 업무 엑셀/확정표는 설치 파일과 분리한다.
public sealed class SpaceRuleProfile
{
    public string Scope { get; set; } = "프로젝트 정보";
    public string UnresolvedPolicy { get; set; } = "건축물번호유지-확인필요";
    // 명시한 룰셋만 누락값을 대체한다. 미등록/중복 건물과 비어 있지 않은 형식 오류는 제외한다.
    public string MissingBuildingNumberValue { get; set; } = "";
    // 자산번호는 명시적으로 켠 룰셋만 입력한다. 원본 값은 숫자만 허용하고, 빈 값은 지정한 정책(ND)으로만 대체한다.
    public bool MapAssetNumber { get; set; }
    public string MissingAssetNumberValue { get; set; } = "";
    // 자산번호 매개변수가 없는 모델에, 함께 조회한 모델의 같은 공유 매개변수를 추가(프로젝트 표준 전송과 같은 결과)한 뒤 값을 넣는다.
    public bool AddMissingAssetParameter { get; set; }
    public string Source { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public List<SpaceBuilding> Buildings { get; set; } = [];
}

public sealed class SpaceBuilding
{
    public string Airport { get; set; } = "";
    public string Number { get; set; } = "";
    public string Name { get; set; } = "";
    public string ManagementCode { get; set; } = "";
    public string Ownership { get; set; } = "";
    public string AssetNumber { get; set; } = "";
    public int SourceRow { get; set; }
    // 사용자가 동일 건물로 확정한 파일명 속 건물명만 별도 연결한다.
    public List<string> NameAliases { get; set; } = [];
}

public static class SpaceRulePlanner
{
    private const string TextSpec = "autodesk.spec:spec.string-2.0.0";
    private static bool Format(string? value, string pattern) => value != null && Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static string Number(string value) => string.Join("-", value.Split('-').Select(s => s.TrimStart('0') is { Length: > 0 } n ? n : "0"));

    // 등록한 원본 경로를 사용한다. Revit이 임시 로컬에 붙인 제목으로 매칭하지 않는다.
    public static (string Airport, string Number)? FileKey(string path)
    {
        var identity = FileIdentity(path);
        return identity == null ? null : (identity.Value.Airport, identity.Value.Number);
    }

    private static string Alias(string name) => Regex.Replace(name, @"\s+", "").ToUpperInvariant();
    private static (string Airport, string Number, string Name)? FileIdentity(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096) return null;
        var filename = path.Replace('\\', '/').Split('/').Last();
        if (!filename.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) return null;
        // 관리코드를 옛 일련번호로 축약해 읽으면 1A002, 1B003 등이 모두 1번 건물에 연결된다.
        if (Regex.IsMatch(filename, @"\A[A-Za-z]{3}[-_][0-9]+[A-Za-z][0-9]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) return null;
        var m = Regex.Match(filename[..^4], @"\A(PUS|MWX|CJU)-([0-9]+(?:-[0-9]+)?)[_\-]?([^0-9_\-\s].*)-(?:SP|SA)\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        return m.Success ? (m.Groups[1].Value.ToUpperInvariant(), Number(m.Groups[2].Value), m.Groups[3].Value) : null;
    }

    public static void Validate(RuleSet file)
    {
        var p = file.Space;
        if (file.Version != 3 || string.IsNullOrWhiteSpace(file.Name) || file.Kac != null || file.Rules == null || file.Rules.Count != 0 ||
            p == null || p.Scope != "프로젝트 정보" || p.UnresolvedPolicy != "건축물번호유지-확인필요" || p.MissingBuildingNumberValue is not ("" or "ND") || string.IsNullOrWhiteSpace(p.Source) ||
            !Format(p.SourceSha256, @"\A[0-9a-fA-F]{64}\z") || p.Buildings == null || p.Buildings.Count is < 1 or > 5000 ||
            p.MissingAssetNumberValue is not ("" or "ND") || !p.MapAssetNumber && (p.MissingAssetNumberValue != "" || p.AddMissingAssetParameter))
            throw new InvalidOperationException("버전3 공간파일 룰셋의 프로젝트 정보 범위·유지 정책·출처·건물 표를 확인하세요. 다른 규칙과 혼합할 수 없습니다.");
        var rows = new HashSet<int>();
        var aliases = new HashSet<(string, string)>();
        foreach (var b in p.Buildings)
        {
            if (b == null || b.Airport is not ("PUS" or "MWX" or "CJU") || !Format(b.Number, @"\A[0-9]{1,6}(?:-[0-9]{1,6})?\z") ||
                b.Name == null || b.ManagementCode == null || b.Ownership == null || b.ManagementCode.Length > 100 || b.Ownership.Length > 100 ||
                b.SourceRow < 1 || !rows.Add(b.SourceRow) || b.NameAliases == null || b.NameAliases.Count > 100 ||
                b.AssetNumber == null || b.AssetNumber.Length > 0 && (!p.MapAssetNumber || !Format(b.AssetNumber, @"\A[0-9]{1,20}\z")))
                throw new InvalidOperationException("공간파일 건물 표의 공항·건물번호·원본 행·자산번호를 확인하세요. 출처 행은 중복될 수 없고, 자산번호는 자산번호 입력을 켠 룰셋에서 숫자만 사용할 수 있습니다.");
            foreach (var name in b.NameAliases)
                if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || !aliases.Add((b.Airport, Alias(name))))
                    throw new InvalidOperationException("공간파일의 확정 건물명 별칭은 공항별로 비어 있거나 중복될 수 없습니다.");
        }
    }

    // 함께 조회한 모델의 자산번호 공유 매개변수 정의가 하나로 일치할 때만 추가 기준으로 쓴다.
    private static (SharedParameterAddition? Spec, string Error)? AssetSource(List<ParameterRow> rows)
    {
        var found = rows.Where(r => r.Scope == "프로젝트 정보" && r.Name == "자산번호").ToList();
        if (found.Count == 0) return (null, "함께 조회한 모델 중 자산번호 매개변수가 있는 모델이 없어 전송 기준이 없습니다. 자산번호가 있는 모델을 함께 등록·조회하세요.");
        var specs = found.Select(r => (Key: r.ParameterKey.ToLowerInvariant(), r.DataType, r.Storage, r.ParameterGroup)).Distinct().ToList();
        if (specs.Count != 1) return (null, "모델마다 자산번호 매개변수 정의(GUID·자료형·그룹)가 달라 하나로 정할 수 없습니다.");
        var s = specs[0];
        if (!s.Key.StartsWith("guid:", StringComparison.Ordinal) || !Guid.TryParse(s.Key[5..], out var guid))
            return (null, "기준 모델의 자산번호가 공유 매개변수가 아니라 같은 매개변수로 전송할 수 없습니다.");
        if (s.Storage != "String" || s.DataType != TextSpec) return (null, "기준 자산번호가 텍스트 매개변수가 아닙니다.");
        if (s.ParameterGroup.Length == 0) return (null, "기준 모델의 매개변수 그룹 정보가 없습니다(0.3.3 이전 조회). 기준 모델을 다시 조회하세요.");
        var first = found.OrderBy(r => r.ModelTitle, StringComparer.Ordinal).First();
        return (new SharedParameterAddition { Guid = guid.ToString("D"), Name = "자산번호", DataType = TextSpec, Group = s.ParameterGroup, Source = first.ModelTitle }, "");
    }

    public static string? BuildingValue(SpaceBuilding b)
    {
        // 빈 칸을 위 행에서 상속하지 않는다. 0은 유효한 소유구분이며 글자는 숫자로 추측하지 않는다.
        if (!Format(b.ManagementCode, @"\A" + b.Airport + @"[0-9A-Z]+\z") || !Format(b.Ownership, @"\A[0-9]+\z")) return null;
        return b.ManagementCode[3..] + "-" + b.Ownership;
    }

    public static void VerifySavedBuildingPlan(ValueEdit edit, string sourcePath)
    {
        if (edit.Original.Scope != "프로젝트 정보" || edit.Field != "건축물번호") return;
        if (edit.BuildingNumberFromFileName)
        {
            var number = BuildingFileMatch.NumberFromFileName(sourcePath);
            if (number != null && number == edit.Value) return;
            throw new InvalidOperationException("RVT 파일명의 건축물번호가 변경 예정 값과 다릅니다. 모델을 다시 조회하세요.");
        }
        var previousRule = edit.Reason.StartsWith("룰셋: ", StringComparison.Ordinal) &&
            edit.Reason.Contains("Model Data 작성", StringComparison.OrdinalIgnoreCase);
        if (!edit.CheckedBuildingNumber && !previousRule) return;
        var file = BuildingFileMatch.Parse(sourcePath);
        if (file == null || edit.Value == file.Code || edit.CheckedBuildingNumber && edit.Value == "ND") return;
        throw new InvalidOperationException($"건축물번호 변경 예정 {edit.Value}와 중앙파일명 {file.Code}의 근거가 다릅니다. 이전 변경 예정을 제외하고 새 룰셋으로 다시 조회·검토하세요.");
    }

    public static RulePlan Plan(RuleSet file, IEnumerable<ParameterRow> available, IEnumerable<ValueEdit> pending)
    {
        Validate(file);
        var profile = file.Space!;
        var table = profile.Buildings.GroupBy(b => (b.Airport, Number(b.Number))).ToDictionary(g => g.Key, g => g.ToList());
        var aliases = profile.Buildings.SelectMany(b => b.NameAliases.Select(n => (Key: (b.Airport, Alias(n)), Entry: b))).ToDictionary(a => a.Key, a => a.Entry);
        var plan = new RulePlan();
        var assignments = new Dictionary<string, (ParameterRow Row, string Value, string Reason)>();
        var additions = new Dictionary<string, SharedParameterAddition>();
        var all = available.ToList();
        var assetSource = profile.AddMissingAssetParameter ? AssetSource(all) : null;
        var errors = new List<string>();
        foreach (var model in all.GroupBy(r => r.ModelPath, StringComparer.OrdinalIgnoreCase))
        {
            var label = model.First().ModelTitle;
            var path = model.FirstOrDefault(r => r.Scope == "프로젝트 정보" && !string.IsNullOrWhiteSpace(r.ProjectCentralPath))?.ProjectCentralPath ?? model.Key;
            var coded = BuildingFileMatch.Parse(path);
            var identity = coded == null ? FileIdentity(path) : (coded.Airport, coded.Code, coded.Name);
            var key = identity == null ? ((string Airport, string Number)?)null : (identity.Value.Airport, identity.Value.Number);
            if (key == null)
            {
                plan.Notes.Add(label + ": 제외 — 파일명이 공항코드-건물번호건물명-SP.rvt 또는 -SA.rvt 형식이 아닙니다. 파일명을 임의로 추정하지 않습니다.");
                continue;
            }
            var owners = model.Where(r => r.Scope == "프로젝트 정보").GroupBy(r => r.OwnerId).ToList();
            if (owners.Count != 1 || string.IsNullOrWhiteSpace(owners[0].Key))
            {
                errors.Add(label + ": 프로젝트 정보가 유일하게 조회되지 않았습니다. 새로 조회하세요.");
                continue;
            }
            plan.MatchedOwners++;
            var fields = owners[0].ToList();
            table.TryGetValue(key.Value, out var matches);
            var aliasMatched = aliases.TryGetValue((key.Value.Airport, Alias(identity!.Value.Name)), out var aliasEntry);
            var entry = aliasMatched ? aliasEntry : matches?.Count == 1 ? matches[0] : null;
            if (coded == null && aliasMatched) plan.Notes.Add($"{label}: 확정 별칭 '{identity.Value.Name}' → {entry!.Name} ({entry.Airport}-{entry.Number}).");
            var decision = coded?.Resolve(profile.Buildings, profile.MissingBuildingNumberValue);
            if (decision != null) entry = decision.Entry;
            var building = decision != null ? decision.Value : entry == null ? null : BuildingValue(entry);
            var source = decision != null ? profile.Source + " / " + decision.Reason : entry == null ? "파일명" : profile.Source + " / " + entry.SourceRow + "행";
            var missingReason = "";
            var assetReason = "";
            if (decision == null && entry != null && profile.MissingBuildingNumberValue == "ND" &&
                (string.IsNullOrWhiteSpace(entry.ManagementCode) || string.IsNullOrWhiteSpace(entry.Ownership)))
            {
                missingReason = string.Join("·", new[] {
                    string.IsNullOrWhiteSpace(entry.ManagementCode) ? "건축물 관리코드" : "",
                    string.IsNullOrWhiteSpace(entry.Ownership) ? "소유구분" : "" }.Where(s => s.Length > 0)) + " 누락 → ND";
                building = "ND";
                plan.Notes.Add($"{label}: {missingReason}. 건축물번호의 기존 값도 ND로 교체합니다. ({source})");
            }
            if (building == null)
            {
                var why = decision != null ? decision.Reason : entry != null ? "건축물 관리코드 또는 소유구분 숫자 누락/형식 확인" : matches == null ? "엑셀에 건물번호 없음" : "동일 건물번호가 여러 행에 존재";
                plan.Notes.Add($"{label}: 확인 필요 — {why}. 공항코드만 입력하고 건축물번호는 기존 값 유지. ({source})");
            }
            Assign("공항코드", key.Value.Airport);
            if (building != null) Assign("건축물번호", building);
            if (profile.MapAssetNumber)
            {
                string? asset = entry == null ? null : entry.AssetNumber.Length > 0 ? entry.AssetNumber : profile.MissingAssetNumberValue == "ND" ? "ND" : null;
                if (entry != null && entry.AssetNumber.Length == 0)
                {
                    assetReason = profile.MissingAssetNumberValue == "ND" ? "자산번호 누락 → ND" : "";
                    plan.Notes.Add(asset == "ND" ? $"{label}: 자산번호 누락 → ND. 자산번호의 기존 값도 ND로 교체합니다. ({source})"
                        : $"{label}: 확인 필요 — 자산번호 누락. 자산번호는 기존 값 유지. ({source})");
                }
                else if (entry == null) plan.Notes.Add($"{label}: 확인 필요 — 건물을 확정하지 못해 자산번호는 기존 값 유지.");
                if (asset != null) Assign("자산번호", asset);
            }

            void Assign(string name, string value)
            {
                // 동명 다른 자료형/읽기전용 필드를 무시하고 엉뚱한 필드에 쓰지 않는다.
                var candidates = fields.Where(r => r.Name == name).ToList();
                var fieldLabel = label + " / " + name;
                if (candidates.Count == 0 && name == "자산번호" && profile.AddMissingAssetParameter)
                {
                    if (assetSource == null || assetSource.Value.Error.Length > 0)
                    {
                        plan.Notes.Add(fieldLabel + ": 확인 필요 — 매개변수가 없어 추가해야 하지만 " + (assetSource?.Error ?? "기준을 찾지 못했습니다.") + " 이 모델의 자산번호는 건너뛰고 나머지 항목만 적용합니다.");
                        return;
                    }
                    var spec = assetSource.Value.Spec!;
                    var owner = fields.First();
                    var added = new ParameterRow
                    {
                        ModelPath = owner.ModelPath, ModelTitle = owner.ModelTitle, OwnerId = owner.OwnerId, ElementId = owner.ElementId, Scope = owner.Scope,
                        Category = owner.Category, CategoryKey = owner.CategoryKey, TypeName = owner.TypeName, ParameterKey = "guid:" + spec.Guid, Name = spec.Name,
                        DataType = spec.DataType, Storage = "String", Editor = "텍스트", ParameterGroup = spec.Group
                    };
                    if (fields.Any(r => string.Equals(r.ParameterKey, added.ParameterKey, StringComparison.OrdinalIgnoreCase)))
                    { errors.Add(fieldLabel + ": 같은 GUID 매개변수가 다른 이름으로 있습니다. 추가하지 않습니다."); return; }
                    assignments.Add(added.Key, (added, value, $"룰셋: {file.Name} / {source} / {key.Value.Airport}-{key.Value.Number}" +
                        (assetReason.Length > 0 ? " / " + assetReason : "") + " / 매개변수 없음 → " + spec.Source + "에서 공유 매개변수 추가"));
                    additions[added.Key] = spec;
                    plan.Notes.Add(fieldLabel + $": 매개변수 없음 → {spec.Source}의 공유 매개변수(GUID {spec.Guid})를 프로젝트 정보에 추가한 뒤 입력합니다.");
                    return;
                }
                if (candidates.Count != 1) { errors.Add(fieldLabel + $": 매개변수 {candidates.Count}개 — 유일하게 연결되지 않습니다."); return; }
                var row = candidates[0];
                if (row.Storage != "String" || row.DataType != TextSpec || row.Editor != "텍스트")
                { errors.Add(fieldLabel + ": 지원하는 텍스트 매개변수가 아닙니다."); return; }
                var error = EditPlanner.Validate(row, value);
                if (error.Length > 0) { errors.Add(fieldLabel + ": " + error); return; }
                assignments.Add(row.Key, (row, value, $"룰셋: {file.Name} / {source} / {key.Value.Airport}-{key.Value.Number}" +
                    (name == "건축물번호" && missingReason.Length > 0 ? " / " + missingReason : "") +
                    (name == "자산번호" && assetReason.Length > 0 ? " / " + assetReason : "")));
            }
        }
        foreach (var edit in pending)
            if (assignments.TryGetValue(edit.Original.Key, out var a) && (edit.Mode != "입력" || edit.Value != a.Value))
                errors.Add(edit.Model + " / " + edit.Field + ": 이미 준비한 변경과 룰셋 값이 다릅니다. 기존 변경을 제외한 후 다시 불러오세요.");
        if (errors.Count > 0)
            throw new InvalidOperationException("공간파일 룰셋 전체를 보류했습니다. 기존 변경 예정 목록은 그대로입니다.\n" + string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? $"\n외 {errors.Count - 12}개 문제" : ""));
        foreach (var a in assignments.Values)
            foreach (var edit in EditPlanner.Stage([a.Row], a.Value))
            { edit.Reason = a.Reason; edit.CheckedBuildingNumber = edit.Field == "건축물번호"; edit.AddParameter = additions.GetValueOrDefault(a.Row.Key); plan.Edits.Add(edit); }
        plan.Notes.Insert(0, $"SP·SA 파일 {plan.MatchedOwners:N0}개 · 프로젝트 정보 변경 {plan.Edits.Count:N0}개 · 동일값 {assignments.Count - plan.Edits.Count:N0}개 제외");
        return plan;
    }
}
