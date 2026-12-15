using System.Text.Json;
using System.Text.Json.Serialization;

namespace SunnyParameterManager.Core;

// 실행 코드가 아닌 선언형 데이터만 읽는다. 알 수 없는 조건/속성을 무시하면 대상이 넓어지므로 거부한다.
public sealed class RuleSet
{
    public int Version { get; set; }
    public RuleKind GetKind() => (RuleKind)Version;
    public string Name { get; set; } = "";
    public bool SampleOnly { get; set; }
    public List<ParameterRule> Rules { get; set; } = [];
    public KacRuleProfile? Kac { get; set; }
    public SpaceRuleProfile? Space { get; set; }
    public SpecRuleProfile? Spec { get; set; }
    public bool Cleanup { get; set; }
    public List<string> PreserveWorksets { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CleanupWorksetTargets? CleanupWorksets { get; set; }
    public bool MaterialAudit { get; set; }
    public bool TypeCodeFix { get; set; }
    public bool ProjectBasePointAudit { get; set; }
    public bool RebuildCentral { get; set; }
    // 기준 RVT 하나에서 선택한 프로젝트 매개변수 정의를 여러 모델로 전송한다.
    public bool ProjectParameterTransfer { get; set; }
    // Room의 실명으로 용도와 선택한 공간분류코드를 판정한다.
    public RoomUseProfile? RoomUse { get; set; }
    // Room 전체를 읽기 전용 20열 Excel로 내보낸다.
    public bool RoomReview { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RoomReviewFields { get; set; }
    public TypePropertyReviewProfile? TypePropertyReview { get; set; }
    public ValueAuditProfile? ValueAudit { get; set; }
    public LibraryCodeRenameProfile? LibraryCodeRename { get; set; }
    public bool GuardhouseRooms { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OpeningHostAudit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpeningSplitSettings? OpeningSplit { get; set; }
}

public sealed class ParameterRule
{
    public string Name { get; set; } = "";
    public RuleMatch Match { get; set; } = new();
    public List<RuleValue> Set { get; set; } = [];
}

public sealed class RuleMatch
{
    public string Scope { get; set; } = "";
    public string? Model { get; set; }
    public string? Category { get; set; }
    public string? Family { get; set; }
    public string? Type { get; set; }
    public string TypeMatch { get; set; } = "일치";
}

public sealed class RuleValue
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "";
    public string Storage { get; set; } = "";
    public string? ParameterKey { get; set; }
    // 빈 문자열은 명시적 지우기지만 누락/null은 오류다.
    public string? Value { get; set; }
    // 생략하면 모든 현재값에 적용한다. 빈 문자열은 미지정·공백 텍스트를 포함한다.
    public List<string>? OnlyWhenCurrentIn { get; set; }
}

public sealed class RulePlan
{
    public List<ValueEdit> Edits { get; } = [];
    public List<string> Notes { get; } = [];
    public List<TypeCodeFinding> TypeCodeFindings { get; } = [];
    public List<GuardhouseRoomFinding> GuardhouseRoomFindings { get; } = [];
    public List<RoomEstimate> RoomEstimates { get; } = [];
    public Dictionary<KacRuleProfile, List<KacBlankItem>> KacBlankReports { get; } = [];
    internal void RecordKacBlanks(KacRuleProfile profile, ParameterRow owner, List<ParameterRow> candidates,
        string field, string? expected, string reason, bool planned = false)
    {
        if (!KacBlankReports.TryGetValue(profile, out var items)) return;
        if (candidates.Count == 0)
            items.Add(KacBlankItem.From(owner, field, expected, "매개변수 없음", reason, "", false));
        else
            foreach (var row in candidates.Where(KacBlankItem.IsBlank))
                items.Add(KacBlankItem.From(row, field, expected, candidates.Count > 1 ? $"동명 {candidates.Count}개 중 공란" : "공란",
                    reason, row.Key, planned));
    }
    public int MatchedOwners { get; set; }
}

public static class RulePlanner
{
    public static RuleSet Parse(string json)
    {
        if (json.Length > 2 * 1024 * 1024) throw new InvalidOperationException("룰셋은 2MB 이하만 지원합니다.");
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            CheckProperties(document.RootElement);
            var rules = JsonSerializer.Deserialize<RuleSet>(json, new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 16 });
            Validate(rules);
            return rules!;
        }
        catch (JsonException ex) { throw new InvalidOperationException("룰셋 형식이 올바르지 않습니다. 파일을 수정한 뒤 다시 불러오세요. " + ex.Message, ex); }
    }

    private static void CheckProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
            {
                if (!names.Add(p.Name)) throw new InvalidOperationException("룰셋에 같은 속성이 중복되었습니다: " + p.Name);
                CheckProperties(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) CheckProperties(item);
    }

    public static void Validate(RuleSet? file)
    {
        if (file == null) throw new InvalidOperationException("룰셋 버전과 이름을 확인하세요.");
        switch (file.GetKind())
        {
            case RuleKind.ParameterValues:
                ValidateLayout(file, RuleKind.ParameterValues);
                ValidateParameterRules(file);
                break;
            case RuleKind.KacProperties:
                KacRulePlanner.Validate(file);
                break;
            case RuleKind.ProjectInformation:
                SpaceRulePlanner.Validate(file);
                break;
            case RuleKind.PropertyDefinitions:
                SpecRulePlanner.Validate(file);
                break;
            case RuleKind.RoomUse:
                RoomUsePlanner.Validate(file);
                break;
            case RuleKind.TypePropertyReview:
                TypePropertyReview.Validate(file);
                break;
            case RuleKind.LibraryCodeRename:
                ValidateLayout(file, RuleKind.LibraryCodeRename);
                file.LibraryCodeRename!.Validate();
                break;
            case RuleKind.ValueAudit:
                ValidateLayout(file, RuleKind.ValueAudit);
                file.ValueAudit!.Validate();
                break;
            default:
                ValidateLayout(file, file.GetKind());
                break;
        }
    }

    internal static void ValidateLayout(RuleSet? file, RuleKind expected)
    {
        if (file == null || !Enum.IsDefined(expected) || file.GetKind() != expected || string.IsNullOrWhiteSpace(file.Name) ||
            (expected == RuleKind.ParameterValues ? file.Rules?.Count is not (>= 1 and <= 500) : file.Rules?.Count != 0))
            throw new InvalidOperationException("룰셋 버전과 이름을 확인하세요. 일반 입력은 1~500개 규칙이 필요하며 전용 룰셋은 일반 규칙과 함께 사용할 수 없습니다.");
        if (file.OpeningSplit != null && expected != RuleKind.OpeningHostAudit)
            throw new InvalidOperationException("분리 모델 설정은 호스트 절단 점검에서만 사용할 수 있습니다.");
        file.OpeningSplit?.Validate();

        (RuleKind Kind, bool Active)[] profiles =
        [
            (RuleKind.KacProperties, file.Kac != null), (RuleKind.ProjectInformation, file.Space != null),
            (RuleKind.ModelCleanup, file.Cleanup), (RuleKind.PropertyDefinitions, file.Spec != null),
            (RuleKind.MaterialAudit, file.MaterialAudit), (RuleKind.TypeCodeFix, file.TypeCodeFix),
            (RuleKind.BasePointAudit, file.ProjectBasePointAudit), (RuleKind.CentralRebuild, file.RebuildCentral),
            (RuleKind.ProjectParameterTransfer, file.ProjectParameterTransfer), (RuleKind.RoomUse, file.RoomUse != null),
            (RuleKind.RoomReview, file.RoomReview), (RuleKind.GuardhouseRooms, file.GuardhouseRooms),
            (RuleKind.TypePropertyReview, file.TypePropertyReview != null), (RuleKind.ValueAudit, file.ValueAudit != null),
            (RuleKind.LibraryCodeRename, file.LibraryCodeRename != null), (RuleKind.OpeningHostAudit, file.OpeningHostAudit)
        ];
        if (profiles.Any(profile => profile.Active != (profile.Kind == expected)))
            throw new InvalidOperationException($"버전 {file.Version}의 전용 설정을 확인하세요. 한 파일에는 한 종류의 작업만 지정할 수 있습니다.");

        if (!ValidNames(file.PreserveWorksets) || expected != RuleKind.ModelCleanup &&
            (file.PreserveWorksets.Count > 0 || file.CleanupWorksets != null))
            throw new InvalidOperationException("버전4에서만 유지할 작업세트의 중복 없는 정확한 이름을 지정할 수 있습니다.");
        if (file.CleanupWorksets is { } targets && !targets.HasValidNames())
            throw new InvalidOperationException("건축·구조·매스의 작업세트 이름을 정확히 입력하세요.");
        if (file.RoomReviewFields is { } fields && (expected != RuleKind.RoomReview ||
            !ValidNames(fields) || fields.Any(field => !RoomReviewRules.Columns.Contains(field))))
            throw new InvalidOperationException("룸 검토 항목은 버전12의 검토표에 있는 항목 중에서 중복 없이 선택하세요.");

        if (file.SampleOnly && expected is not (RuleKind.ParameterValues or RuleKind.KacProperties or RuleKind.ProjectInformation
            or RuleKind.ModelCleanup or RuleKind.PropertyDefinitions or RuleKind.LibraryCodeRename))
            throw new InvalidOperationException("이 전용 룰셋은 연습용으로 설정할 수 없습니다.");
    }

    internal static bool ValidName(string? text) => !string.IsNullOrWhiteSpace(text) &&
        text.Length <= 255 && text == text.Trim() && !text.Any(char.IsControl);

    internal static bool ValidNames(IReadOnlyCollection<string>? names, StringComparer? comparer = null) =>
        names is { Count: <= 200 } && names.All(ValidName) && names.Distinct(comparer ?? StringComparer.Ordinal).Count() == names.Count;

    private static void ValidateParameterRules(RuleSet file)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in file.Rules)
        {
            if (rule == null || string.IsNullOrWhiteSpace(rule.Name) || !names.Add(rule.Name) || rule.Match == null || rule.Set == null || rule.Set.Count is < 1 or > 100)
                throw new InvalidOperationException("규칙 이름은 비어 있거나 중복될 수 없으며, 조건과 1~100개 입력값이 필요합니다.");
            var match = rule.Match;
            if (match.Scope is not ("유형" or "인스턴스" or "프로젝트 정보") || match.TypeMatch is not ("일치" or "시작" or "포함"))
                throw new InvalidOperationException(rule.Name + ": 지원하지 않는 범위 또는 유형명 비교 방식입니다.");
            if (match.Scope != "프로젝트 정보" && string.IsNullOrWhiteSpace(match.Type))
                throw new InvalidOperationException(rule.Name + ": 유형명 조건을 반드시 지정하세요. 전체 유형 자동 적용은 지원하지 않습니다.");
            if (new[] { match.Model, match.Category, match.Family, match.Type }.Any(s => s != null && string.IsNullOrWhiteSpace(s)))
                throw new InvalidOperationException(rule.Name + ": 비어 있는 조건 대신 해당 속성을 생략하세요.");
            foreach (var value in rule.Set)
            {
                if (value == null || string.IsNullOrWhiteSpace(value.Name) || string.IsNullOrWhiteSpace(value.DataType) || value.Storage is not ("String" or "Integer" or "Double" or "ElementId") || value.Value == null)
                    throw new InvalidOperationException(rule.Name + ": 매개변수 이름·자료형·저장형식·입력값을 모두 지정하세요.");
                if (value.OnlyWhenCurrentIn is { } allowed &&
                    (allowed.Count is < 1 or > 500 || allowed.Any(text => text == null || text != text.Trim()) ||
                     allowed.Distinct(StringComparer.Ordinal).Count() != allowed.Count))
                    throw new InvalidOperationException(rule.Name + ": 현재값 조건에는 중복되지 않는 문자열 목록을 지정하세요. 공란은 빈 문자열로 지정합니다.");
                if (value.ParameterKey != null &&
                    !(value.ParameterKey.StartsWith("guid:", StringComparison.Ordinal) && Guid.TryParse(value.ParameterKey[5..], out _) ||
                      value.ParameterKey.StartsWith("builtin:", StringComparison.Ordinal) && long.TryParse(value.ParameterKey[8..], out var id) && id < 0))
                    throw new InvalidOperationException(rule.Name + ": 매개변수 식별자는 공유 GUID 또는 기본 매개변수 ID만 지원합니다. 모델별 id는 사용할 수 없습니다.");
            }
        }
    }

    public static RulePlan Plan(RuleSet file, IEnumerable<ParameterRow> available, IEnumerable<ValueEdit> pending, bool sample)
    {
        Validate(file);
        if (file.SampleOnly && !sample) throw new InvalidOperationException("연습용 룰셋은 실제 모델에 사용할 수 없습니다.");
        var kind = file.GetKind();
        if (kind == RuleKind.PropertyDefinitions) throw new InvalidOperationException("속성규격 룰셋은 모델별 매개변수 정의로 평가합니다.");
        if (pending.Any(e => e.DefinitionFix != null)) throw new InvalidOperationException("매개변수 정의 정리와 다른 룰셋은 별도로 적용하세요. 기존 변경은 보존했습니다.");
        if (kind is not (RuleKind.ModelCleanup or RuleKind.TypeCodeFix) && pending.Any(e => e.KacCleanup))
            throw new InvalidOperationException("유형 정리와 다른 룰셋은 별도로 적용하세요. 기존 변경은 보존했습니다.");
        return kind switch
        {
            RuleKind.ModelCleanup => CleanupPlanner.Plan(available, pending, file.PreserveWorksets, file.CleanupWorksets),
            RuleKind.TypeCodeFix => TypeCodePlanner.Plan(available, pending),
            RuleKind.LibraryCodeRename => LibraryCodeRenames.Plan(file.LibraryCodeRename!, available, pending),
            RuleKind.KacProperties => KacRulePlanner.Plan(file, available, pending, sample),
            RuleKind.ProjectInformation => SpaceRulePlanner.Plan(file, available, pending),
            RuleKind.RoomUse => RoomUsePlanner.Plan(file, available, pending),
            RuleKind.GuardhouseRooms => GuardhouseRoomRules.Plan(file, available, pending),
            RuleKind.TypePropertyReview => throw new InvalidOperationException("유형속성검토는 읽기 전용입니다. 룰셋 변경 검토에서 엑셀을 만듭니다."),
            RuleKind.ValueAudit => throw new InvalidOperationException("값 검토는 읽기 전용입니다. ‘값 검토 · 엑셀 저장’에서 실행하세요."),
            RuleKind.OpeningHostAudit => throw new InvalidOperationException("호스트 절단 점검은 엑셀로만 결과를 저장합니다."),
            RuleKind.RoomReview => throw new InvalidOperationException("룸 검토 룰셋은 읽기 전용입니다. '룰셋 변경 검토'에서 엑셀만 만듭니다."),
            _ => PlanParameterValues(file, available, pending)
        };
    }

    private static RulePlan PlanParameterValues(RuleSet file, IEnumerable<ParameterRow> available, IEnumerable<ValueEdit> pending)
    {
        var owners = available.GroupBy(r => (r.ModelPath, r.OwnerId, r.Scope)).Select(rows => (First: rows.First(), Rows: rows)).ToList();
        var ownersByScope = owners.ToLookup(owner => owner.First.Scope, StringComparer.Ordinal);
        var ownersByType = file.Rules.Any(rule => rule.Match is { Type: not null, TypeMatch: "일치" })
            ? owners.ToLookup(owner => (owner.First.Scope, owner.First.TypeName))
            : null;
        var assignments = new Dictionary<string, (ParameterRow Row, string Value, string Rule)>();
        var matched = new HashSet<(string, string, string)>();
        var errors = new HashSet<string>();
        var plan = new RulePlan();
        foreach (var rule in file.Rules)
        {
            var candidatesByMatch = rule.Match is { Type: { } type, TypeMatch: "일치" }
                ? ownersByType![(rule.Match.Scope, type)] : ownersByScope[rule.Match.Scope];
            var found = false;
            foreach (var owner in candidatesByMatch.Where(owner => Matches(rule.Match, owner.First)))
            {
                found = true;
                var first = owner.First;
                matched.Add((first.ModelPath, first.OwnerId, first.Scope));
                foreach (var value in rule.Set)
                {
                    var candidates = owner.Rows.Where(r => r.Name == value.Name && r.DataType == value.DataType && r.Storage == value.Storage &&
                        (value.ParameterKey == null || string.Equals(value.ParameterKey, r.ParameterKey, StringComparison.OrdinalIgnoreCase))).ToList();
                    var label = $"{rule.Name} / {first.ModelTitle} / {first.TypeName} / {value.Name}";
                    if (candidates.Count != 1) { errors.Add(label + $": 매개변수 {candidates.Count}개 — 유일하게 연결되지 않습니다."); continue; }
                    var row = candidates[0];
                    var current = row.HasValue ? row.Display.Trim() : "";
                    if (value.OnlyWhenCurrentIn is { } allowed && !allowed.Contains(current, StringComparer.Ordinal)) continue;
                    var error = EditPlanner.Validate(row, value.Value!);
                    if (error.Length > 0) { errors.Add(label + ": " + error); continue; }
                    if (assignments.TryGetValue(row.Key, out var previous) && previous.Value != value.Value)
                        errors.Add(label + ": 다른 규칙(" + previous.Rule + ")과 입력값이 충돌합니다.");
                    else assignments[row.Key] = (row, value.Value!, rule.Name);
                }
            }
            if (!found) plan.Notes.Add(rule.Name + ": 조건에 맞는 대상 없음");
        }
        foreach (var edit in pending)
            if (assignments.TryGetValue(edit.Original.Key, out var assigned) && (edit.Mode != "입력" || edit.Value != assigned.Value))
                errors.Add(edit.Model + " / " + edit.Field + ": 이미 준비한 변경과 룰셋 값이 다릅니다. 기존 변경을 제외한 후 다시 불러오세요.");
        if (errors.Count > 0) throw new InvalidOperationException("룰셋 전체를 보류했습니다. 기존 변경 예정 목록은 그대로입니다.\n" + string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? $"\n외 {errors.Count - 12}개 문제" : ""));
        foreach (var assignment in assignments.Values)
            foreach (var edit in EditPlanner.Stage([assignment.Row], assignment.Value))
            {
                edit.Reason = "룰셋: " + file.Name + " / " + assignment.Rule;
                plan.Edits.Add(edit);
            }
        plan.MatchedOwners = matched.Count;
        plan.Notes.Insert(0, $"조건 일치 {matched.Count:N0}개 대상 · 변경 {plan.Edits.Count:N0}개 값 · 동일값 {assignments.Count - plan.Edits.Count:N0}개 제외");
        return plan;
    }

    private static bool Matches(RuleMatch m, ParameterRow r) => m.Scope == r.Scope &&
        (m.Model == null || m.Model == r.ModelTitle) && (m.Category == null || m.Category == r.Category) && (m.Family == null || m.Family == r.Family) &&
        (m.Type == null || (m.TypeMatch switch { "시작" => r.TypeName.StartsWith(m.Type, StringComparison.Ordinal), "포함" => r.TypeName.Contains(m.Type, StringComparison.Ordinal), _ => r.TypeName == m.Type }));
}
