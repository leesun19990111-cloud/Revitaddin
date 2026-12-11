using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

// 엑셀을 분석해 확정한 표만 받는다. 룰셋에서 경로·코드·식은 실행하지 않는다.
public sealed class KacRuleProfile
{
    public string Scope { get; set; } = "유형";
    public string ManufacturerInfo { get; set; } = "";
    public string Company { get; set; } = "";
    public string MaterialPolicy { get; set; } = "";
    public string UnresolvedPolicy { get; set; } = "";
    public List<KacClassification> Classification { get; set; } = [];
    // 원본에 없는 코드에만 같은 접두어에서 두 코드가 모두 있는 가장 가까운 행을 사용한다.
    public bool UseNearestClassification { get; set; }
    public bool UseParentClassification { get; set; }
    public string MissingClassificationValue { get; set; } = "";
    public List<KacIfcMapping> Ifc { get; set; } = [];
    public List<string> Sources { get; set; } = [];
    // 명시한 항목만 실제 소속 유형 기준으로 배치 요소에도 입력한다. 기본은 기존 유형 전용.
    public List<string> InstanceFields { get; set; } = [];
    // 빈 값은 기존 유지 정책. ND는 기존 KAC 대상의 재료 미확인에만 적용한다.
    public string UnresolvedMaterialValue { get; set; } = "";
    // 기존 '층' 텍스트만 정리한다. 레벨 참조나 빈 값을 추정해 채우지 않는다.
    public bool FillMissingOnly { get; set; }
    public List<string> FillMissingFields { get; set; } = [];
    public bool ReportUnfilled { get; set; }
    public bool NormalizeFloorName { get; set; }
    public List<string> SelectedFields { get; set; } = [];
    public List<SpaceBuilding> Buildings { get; set; } = [];
    public string MissingBuildingNumberValue { get; set; } = "";
    public bool BuildingNumberFromFileName { get; set; }
    internal bool IncludesBuildingNumbers => BuildingNumberFromFileName || Buildings.Count > 0;
}
public sealed class KacClassification
{
    public string Code { get; set; } = "";
    public string Kbims { get; set; } = "";
    public string Procurement { get; set; } = "";
    public string KbimsSource { get; set; } = "";
    public string ProcurementSource { get; set; } = "";
}
public sealed class KacIfcMapping
{
    public string Prefix { get; set; } = "";
    public string Value { get; set; } = "";
    public string Source { get; set; } = "";
}

public static class KacRulePlanner
{
    // 설치된 Revit 2026 BuiltInParameter의 실제 값. 표시 언어·번역명에 의존하지 않는다.
    public const string IfcTypeKey = "builtin:-1019015";
    public const string IfcInstanceKey = "builtin:-1019014";
    private static readonly string[] Fields = ["다음으로 IFC로 내보내기", "제작정보", "KBIMS-부위코드", "조달청표준공사코드", "재료명", "업체명"];
    public static IEnumerable<string> TargetFields(KacRuleProfile profile) => profile.SelectedFields.Count > 0
        ? profile.SelectedFields : profile.NormalizeFloorName ? [.. Fields, "층"] : Fields;

    private static bool Format(string value, string pattern) => value != null && Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    public static string TypeCode(string name)
    {
        // 코드 다음의 다섯 번째 숫자까지 잘못 포함하는 부분일치를 금지한다.
        var match = Regex.Match(name ?? "", @"\AKAC-[AS]-([A-Z]{2}[0-9]{4})(?=\z|[_\-\s])", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return match.Success ? match.Groups[1].Value : "";
    }
    public static void Validate(RuleSet file)
    {
        var p = file.Kac;
        if (string.IsNullOrWhiteSpace(file.Name) || file.Space != null || file.Rules == null || file.Rules.Count != 0 || p == null || p.Scope != "유형" ||
            p.MaterialPolicy != "외측-상단-천장하단-단일재료" || p.UnresolvedPolicy != "기존값유지-확인필요" ||
            string.IsNullOrWhiteSpace(p.ManufacturerInfo) || string.IsNullOrWhiteSpace(p.Company) || p.Sources == null ||
            p.Classification == null || p.Classification.Count > 5000 || p.Ifc == null || p.Ifc.Count > 200 ||
            p.UnresolvedMaterialValue is not ("" or "ND") ||
            p.SelectedFields == null || p.SelectedFields.Distinct().Count() != p.SelectedFields.Count ||
            p.SelectedFields.Any(n => !Fields.Contains(n) && !(n == "층" && p.NormalizeFloorName)) ||
            p.MissingBuildingNumberValue is not ("" or "ND") || p.Buildings == null || p.Buildings.Count > 5000 ||
            p.Buildings.Any(b => b == null || b.Airport is not ("CJU" or "PUS" or "MWX" or "GMP") ||
                string.IsNullOrWhiteSpace(b.Name) || b.ManagementCode == null || b.Ownership == null ||
                b.SourceRow < 1 || b.NameAliases == null || b.NameAliases.Any(string.IsNullOrWhiteSpace)) ||
            p.Buildings.DistinctBy(b => b.SourceRow).Count() != p.Buildings.Count ||
            p.InstanceFields == null || p.InstanceFields.Distinct().Count() != p.InstanceFields.Count ||
            p.InstanceFields.Any(n => !Fields.Contains(n) && !(n == "층" && p.NormalizeFloorName)))
            throw new InvalidOperationException("버전2 KAC 룰셋의 유형 범위·재료/미확인 정책·고정값·매핑표를 확인하세요. 일반 규칙과 혼합할 수 없습니다.");
        var fields = TargetFields(p).ToHashSet(StringComparer.Ordinal);
        if (p.FillMissingFields == null || p.FillMissingFields.Distinct(StringComparer.Ordinal).Count() != p.FillMissingFields.Count ||
            p.FillMissingFields.Any(name => !fields.Contains(name)))
            throw new InvalidOperationException("공란만 채울 항목은 KAC 룰셋에서 선택한 매개변수 중 중복 없이 지정하세요.");
        if (p.MissingClassificationValue is not ("" or "ND") ||
            !p.UseParentClassification && p.MissingClassificationValue != "")
            throw new InvalidOperationException("분류표 기준을 확인할 수 없을 때의 ND 입력은 상위 분류 조회를 켠 룰셋에서 지정하세요.");
        if ((!p.BuildingNumberFromFileName || fields.Contains("KBIMS-부위코드") || fields.Contains("조달청표준공사코드")) && p.Classification.Count == 0 ||
            (!p.BuildingNumberFromFileName || fields.Contains(Fields[0])) && p.Ifc.Count == 0 ||
            p.BuildingNumberFromFileName && (p.Buildings.Count != 0 || p.MissingBuildingNumberValue.Length != 0))
            throw new InvalidOperationException("사용하는 KAC 기준표를 지정하세요. 파일명에서 직접 건축물번호를 읽는 옵션에는 건물 기준표나 누락 대체값을 함께 지정할 수 없습니다.");
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in p.Classification)
            if (row == null || !Format(row.Code, @"\A[A-Z]{2}[0-9]{4}\z") || !codes.Add(row.Code) || row.Kbims == null || row.Procurement == null ||
                row.KbimsSource == null || row.ProcurementSource == null || row.Kbims.Length > 100 || row.Procurement.Length > 100)
                throw new InvalidOperationException("분류 코드는 중복 없이 영문2자+숫자4자리여야 합니다. 중복 원본은 상위 행의 값을 확정해 넣으세요.");
        codes.Clear();
        foreach (var row in p.Ifc)
            if (row == null || !Format(row.Prefix, @"\A[A-Z]{2}[0-9]{0,4}\z") || !codes.Add(row.Prefix) ||
                !Format(row.Value, @"\AIfc[A-Za-z0-9]+\z") || string.IsNullOrWhiteSpace(row.Source))
                throw new InvalidOperationException("IFC 코드 접두어는 중복될 수 없으며, 하나의 Ifc 값과 출처가 필요합니다.");
    }

    public static string MaterialName(MaterialEvidence evidence) => evidence.Name.StartsWith("KAC-", StringComparison.Ordinal) ? evidence.Name[4..] : evidence.Name;

    public static string? NormalizedFloorName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1000) return null;
        // 전체 문자열이 알려진 표기일 때만 처리. 범위·복수층·옥탑 등은 추측하지 않는다.
        var match = Regex.Match(value, @"\A\s*(?:GL\s*[+\-±]\s*[0-9]+(?:\.[0-9]+)?\s*_\s*)?(지상|지하)\s*([0-9]+)\s*층\s*\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        return match.Success ? match.Groups[1].Value + match.Groups[2].Value + "층" : null;
    }

    public static bool CanUseMaterialFallback(MaterialEvidence? evidence) => evidence is
        { FallbackAllowed: true, Reason.Length: > 0, Name.Length: 0, Fingerprint.Length: 0 };

    public static void CheckMaterial(ValueEdit edit, MaterialEvidence? actual)
    {
        var expected = edit.MaterialSource;
        if (expected == null) return;
        if (expected.FallbackAllowed)
        {
            if (edit.Mode != "입력" || edit.Field != "재료명" || edit.Value != "ND" ||
                !CanUseMaterialFallback(expected) || !CanUseMaterialFallback(actual) || expected.Reason != actual!.Reason)
                throw new InvalidOperationException(edit.Type + ": 조회 후 재료 미확인 상태가 달라졌습니다. ND로 덮어쓰지 않고 중단합니다. 다시 조회하세요.");
            return;
        }
        if (edit.Mode != "입력" || expected.Fingerprint.Length == 0 || actual == null || actual.Reason.Length > 0 ||
            expected.Fingerprint != actual.Fingerprint || expected.Name != actual.Name || expected.Basis != actual.Basis ||
            MaterialName(actual) != edit.Value)
            throw new InvalidOperationException(edit.Type + ": 조회 후 외측 재료 또는 층 구성이 달라졌습니다. 다시 조회하고 룰셋을 불러오세요.");
    }

    private static List<ParameterRow> Candidates(List<ParameterRow> rows, string field, bool instance)
    {
        if (field != Fields[0]) return rows.Where(r => r.Name == field).ToList();
        var builtin = rows.Where(r => r.ParameterKey == (instance ? IfcInstanceKey : IfcTypeKey)).ToList();
        return builtin.Count > 0 ? builtin : rows.Where(r => r.Name == field && !r.ParameterKey.StartsWith("builtin:", StringComparison.Ordinal)).ToList();
    }

    private static void PlanBuildingNumbers(KacRuleProfile profile, List<ParameterRow> all,
        Dictionary<string, ValueEdit> pending, RulePlan plan)
    {
        var projects = all.Where(r => r.Scope == "프로젝트 정보").ToLookup(r => r.ModelPath, StringComparer.OrdinalIgnoreCase);
        foreach (var modelPath in all.Select(r => r.ModelPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var info = projects[modelPath];
            var path = info.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.ProjectCentralPath))?.ProjectCentralPath ?? modelPath;
            var label = Path.GetFileNameWithoutExtension(path) + " / 건축물번호";
            var candidates = info.Where(r => r.Name == "건축물번호").ToList();
            var owner = info.FirstOrDefault() ?? new ParameterRow { ModelPath = modelPath, ModelTitle = Path.GetFileNameWithoutExtension(path), Scope = "프로젝트 정보" };
            void Report(string reason, string? expected = null, bool planned = false) =>
                plan.RecordKacBlanks(profile, owner, candidates, "건축물번호", expected, reason, planned);
            if (profile.FillMissingOnly && PreservePopulated(candidates, pending)) continue;
            var decision = profile.BuildingNumberFromFileName ? DecideFileNumber(path) :
                BuildingFileMatch.Parse(path)?.Resolve(profile.Buildings, profile.MissingBuildingNumberValue) ??
                new BuildingDecision(null, "중앙파일명에서 관리코드·소유구분을 확인할 수 없습니다.");
            if (decision.Value == null || candidates.Count != 1)
            {
                Report(decision.Reason, decision.Value);
                plan.Notes.Add($"{label}: 확인 필요 — {decision.Reason} · 건축물번호 매개변수 {candidates.Count}개");
                continue;
            }
            var row = candidates[0];
            if (!row.Editable || row.Storage != "String" || row.Editor != "텍스트" || row.DataType != "autodesk.spec:spec.string-2.0.0")
            {
                Report(row.Editable ? "텍스트 자료형이 아님 · " + row.DataType : row.BlockReason, decision.Value);
                plan.Notes.Add($"{label}: 확인 필요 — {row.Status} / {row.DataType}");
                continue;
            }
            if (pending.TryGetValue(row.Key, out var prior) && (prior.Mode != "입력" || prior.Value != decision.Value))
                throw new InvalidOperationException(label + ": 기존 변경 예정과 기준값이 다릅니다. 다시 검토하세요.");
            foreach (var edit in EditPlanner.Stage([row], decision.Value))
            {
                Report(decision.Reason, decision.Value, planned: true);
                edit.CheckedBuildingNumber = !profile.BuildingNumberFromFileName;
                edit.BuildingNumberFromFileName = profile.BuildingNumberFromFileName;
                edit.Reason = label + " / " + decision.Reason;
                plan.Edits.Add(edit);
            }
            plan.Notes.Add($"{label}: {row.Display} → {decision.Value} · {decision.Reason}");
        }
    }

    private static BuildingDecision DecideFileNumber(string path)
    {
        var number = BuildingFileMatch.NumberFromFileName(path);
        return number == null
            ? new(null, "PUS·CJU·MWX 파일명에서 공항코드 다음의 다섯 자리-한 자리 건축물번호를 확인할 수 없습니다.")
            : new(number, "RVT 파일명에서 직접 확인");
    }

    private static bool PreservePopulated(List<ParameterRow> candidates, Dictionary<string, ValueEdit> pending)
    {
        foreach (var row in candidates.Where(r => !KacBlankItem.IsBlank(r)))
            if (pending.ContainsKey(row.Key))
                throw new InvalidOperationException(row.ModelTitle + " / " + row.Name + ": 기존 값이 있는 항목의 변경 예정이 있습니다. 해당 변경을 제외한 뒤 공란 보완을 다시 검토하세요.");
        return candidates.Count == 1 && !KacBlankItem.IsBlank(candidates[0]);
    }

    public static RulePlan Plan(RuleSet file, IEnumerable<ParameterRow> available, IEnumerable<ValueEdit> pending, bool sample,
        IReadOnlyDictionary<(string Model, string Owner), string>? renamedTypes = null)
    {
        var profile = file.Kac!;
        var plan = new RulePlan();
        if (profile.ReportUnfilled) plan.KacBlankReports.Add(profile, []);
        var classifications = profile.Classification.ToDictionary(x => x.Code, StringComparer.Ordinal);
        var classificationByPrefix = profile.UseNearestClassification
            ? profile.Classification.ToLookup(r => r.Code[..2], StringComparer.Ordinal)
            : null;
        var nearestByCode = new Dictionary<string, KacClassification?>(StringComparer.Ordinal);
        var inheritedByField = new Dictionary<(string Code, string Field), (string? Value, string Basis)>();

        static int CodeNumber(string code) => int.Parse(code.AsSpan(2), System.Globalization.CultureInfo.InvariantCulture);

        KacClassification? ResolveClassification(string code)
        {
            if (classifications.TryGetValue(code, out var exact)) return exact;
            if (classificationByPrefix == null) return null;
            if (nearestByCode.TryGetValue(code, out var cached)) return cached;
            var number = CodeNumber(code);
            // 숫자 차이가 같다면 작은 코드가 먼저다. 두 값은 같은 기준 유형에서 찾는다.
            var nearest = classificationByPrefix[code[..2]]
                .Where(r => !string.IsNullOrWhiteSpace(r.Kbims) && !string.IsNullOrWhiteSpace(r.Procurement)).MinBy(r =>
            {
                var candidate = CodeNumber(r.Code);
                return (Math.Abs(candidate - number), candidate);
            });
            nearestByCode.Add(code, nearest);
            return nearest;
        }
        (string? Value, string Basis) ResolveInherited(string code, string field,
            Func<KacClassification, string> value, Func<KacClassification, string> sourceCell)
        {
            var key = (code, field);
            if (inheritedByField.TryGetValue(key, out var saved)) return saved;
            return inheritedByField[key] = Find();

            (string? Value, string Basis) Find()
            {
                var prefix = code[..2];
                var number = CodeNumber(code);
                string previous = "";
                // 끝 자리부터 하나씩 0으로 내려, 상위 분류를 가까운 순서로 확인한다.
                for (int unit = 1; unit <= 10000; unit *= 10)
                {
                    var candidate = prefix + (number / unit * unit).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                    if (candidate == previous) continue;
                    previous = candidate;
                    if (classifications.TryGetValue(candidate, out var row) && !string.IsNullOrWhiteSpace(value(row)))
                        return (value(row), Source(row, "상위 분류"));
                }
                var nearest = classificationByPrefix?[prefix].Where(r => !string.IsNullOrWhiteSpace(value(r)))
                    .MinBy(r => (Math.Abs(CodeNumber(r.Code) - number), CodeNumber(r.Code)));
                if (nearest != null) return (value(nearest), Source(nearest, "같은 분류 최근접"));
                var reason = $"분류표의 {code}와 상위 분류에서 {field} 기준값을 확인할 수 없습니다.";
                return profile.MissingClassificationValue.Length > 0
                    ? (profile.MissingClassificationValue, reason + " ND로 입력")
                    : (null, reason);
            }

            string Source(KacClassification row, string relationship)
            {
                var cell = string.IsNullOrWhiteSpace(sourceCell(row)) ? $"분류표 {row.Code} · {field}" : sourceCell(row);
                return row.Code == code ? cell : $"{code} → {relationship} {row.Code} · {cell}";
            }
        }
        var ifcs = profile.Ifc.OrderByDescending(x => x.Prefix.Length).ToList();
        var pendingByKey = pending.ToDictionary(e => e.Original.Key);
        var notes = new List<string>();
        var all = available.Where(r => !LibraryCodeRenames.IsNameKey(r.ParameterKey)).ToList();
        var types = all.Where(r => r.Scope == "유형").GroupBy(r => (r.ModelPath.ToUpperInvariant(), r.OwnerId))
            .ToDictionary(g => g.Key, g => g.ToList());
        // 실제 소속 유형이 일치하는 배치 요소의 필드만 반대 범위의 존재 근거로 쓴다.
        var instanceNames = all.Where(r => r.Scope == "인스턴스" && !string.IsNullOrEmpty(r.TypeOwnerId) &&
                types.TryGetValue((r.ModelPath.ToUpperInvariant(), r.TypeOwnerId), out var t) &&
                t[0].TypeName == r.TypeName && t[0].Family == r.Family && t[0].CategoryKey == r.CategoryKey)
            .GroupBy(r => (r.ModelPath.ToUpperInvariant(), r.TypeOwnerId))
            .ToDictionary(g => g.Key, g => g.Select(r => r.Name).ToHashSet(StringComparer.Ordinal));
        var fields = TargetFields(profile).ToArray();
        var changed = fields.ToDictionary(n => n, _ => 0);
        var same = fields.ToDictionary(n => n, _ => 0);
        var skipped = fields.ToDictionary(n => n, _ => 0);
        int emptyFloors = 0;
        int identical = 0, outside = 0, instances = 0, materialFallbacks = 0;
        foreach (var owner in all.Where(r => r.Scope == "유형" || r.Scope == "인스턴스" && profile.InstanceFields.Count > 0)
                     .GroupBy(r => (r.ModelPath.ToUpperInvariant(), r.OwnerId)))
        {
            var rows = owner.ToList(); var first = rows[0];
            var instance = first.Scope == "인스턴스";
            var typeId = instance ? first.TypeOwnerId : first.OwnerId;
            var projectedName = renamedTypes?.GetValueOrDefault((owner.Key.Item1, typeId));
            var code = TypeCode(projectedName ?? first.TypeName);
            void RecordPresentBlanks(string reason)
            {
                if (!profile.ReportUnfilled) return;
                foreach (var field in fields.Where(n => !instance || profile.InstanceFields.Contains(n)))
                {
                    var candidates = Candidates(rows, field, instance);
                    if (candidates.Count > 0) plan.RecordKacBlanks(profile, first, candidates, field, null, reason);
                }
            }
            if (code.Length == 0)
            {
                outside++;
                if (first.TypeName.StartsWith("KAC-A-", StringComparison.Ordinal) || first.TypeName.StartsWith("KAC-S-", StringComparison.Ordinal))
                    RecordPresentBlanks("유형명에서 영문 2자와 숫자 4자리의 KAC 유형 코드를 확인할 수 없습니다.");
                continue;
            }
            var source = first;
            var sourceRows = rows;
            var label = $"{first.ModelTitle} / {first.TypeName} / {first.Scope} {first.ElementId}";
            if (instance)
            {
                if (string.IsNullOrEmpty(first.TypeOwnerId) || rows.Any(r => r.TypeOwnerId != first.TypeOwnerId) ||
                    !types.TryGetValue((first.ModelPath.ToUpperInvariant(), first.TypeOwnerId), out var linkedRows) ||
                    linkedRows[0].TypeName != first.TypeName || linkedRows[0].Family != first.Family || linkedRows[0].CategoryKey != first.CategoryKey)
                {
                    notes.Add($"{label}: 실제 소속 유형 식별 정보 없음/불일치 — 모델 다시 조회 필요. 이름만으로 연결하지 않습니다");
                    RecordPresentBlanks("실제 소속 유형 식별자가 없거나 조회한 유형과 다릅니다. 모델을 다시 조회하세요.");
                    foreach (var name in fields.Where(profile.InstanceFields.Contains)) skipped[name]++;
                    continue;
                }
                sourceRows = linkedRows;
                source = linkedRows[0];
                instances++;
            }
            else plan.MatchedOwners++;
            void Assign(string name, string? value, string basis, MaterialEvidence? material = null)
            {
                if (!changed.ContainsKey(name) || instance && !profile.InstanceFields.Contains(name)) return;
                // 한 범위에만 있는 필드를 반대 범위의 누락으로 중복 보고하지 않는다.
                // 양쪽 모두 없거나 실제 필드가 모호/읽기전용이면 아래에서 사유를 표시한다.
                if (name != Fields[0] && profile.InstanceFields.Contains(name) && rows.All(r => r.Name != name) &&
                    (instance ? sourceRows.Any(r => r.Name == name) :
                        instanceNames.TryGetValue((first.ModelPath.ToUpperInvariant(), first.OwnerId), out var names) && names.Contains(name))) return;
                var candidates = Candidates(rows, name, instance);
                void Skip(string why)
                {
                    skipped[name]++;
                    notes.Add($"{label} / {name}: 확인 필요 — {why}. 기존값 유지");
                    plan.RecordKacBlanks(profile, first, candidates, name, value, why);
                }
                if ((profile.FillMissingOnly || profile.FillMissingFields.Contains(name)) && PreservePopulated(candidates, pendingByKey)) return;
                if (string.IsNullOrWhiteSpace(value)) { Skip(basis); return; }
                if (candidates.Count != 1) { Skip($"{first.Scope} 매개변수 {candidates.Count}개 · {basis}"); return; }
                var row = candidates[0];
                if (row.Storage != "String" || row.Editor != "텍스트" ||
                    !(row.DataType == "autodesk.spec:spec.string-2.0.0" || row.DataType == "autodesk.spec.aec:multilineText-2.0.0" || sample && row.DataType == "text") || !row.Editable)
                { Skip(!row.Editable ? (string.IsNullOrWhiteSpace(row.Status) ? "지원하는 편집 방식이 없습니다." : row.Status) : "텍스트 자료형이 아님 · " + row.DataType); return; }
                if (pendingByKey.TryGetValue(row.Key, out var old) && (old.Mode != "입력" || old.Value != value))
                    throw new InvalidOperationException($"{label} / {name}: 기존 변경과 룰셋 값이 달라 전체 보류했습니다. 기존 변경을 제외한 뒤 다시 불러오세요.");
                var staged = EditPlanner.Stage([row], value);
                if (staged.Count == 0) { identical++; same[name]++; }
                foreach (var edit in staged)
                {
                    plan.RecordKacBlanks(profile, first, candidates, name, value, basis, planned: true);
                    edit.MaterialSource = material;
                    edit.ExpectedLibraryTypeName = projectedName;
                    edit.Reason = $"룰셋: {file.Name} / {code} / {basis}";
                    plan.Edits.Add(edit);
                    changed[name]++;
                    if (material?.FallbackAllowed == true) materialFallbacks++;
                }
            }
            var ifc = ifcs.FirstOrDefault(x => code.StartsWith(x.Prefix, StringComparison.Ordinal));
            Assign("다음으로 IFC로 내보내기", ifc?.Value, ifc?.Source ?? "IFC 매핑 없음");
            Assign("제작정보", profile.ManufacturerInfo, "고정값");
            var classification = profile.UseParentClassification ? null : ResolveClassification(code);
            string ClassificationBasis(string field, string? value, string? sourceCell)
            {
                if (classification == null)
                    return classificationByPrefix == null ? $"분류표에 유형 코드 {code}가 없습니다." :
                        $"분류표에 유형 코드 {code} 및 두 기준값이 있는 같은 {code[..2]} 분류 행이 없습니다.";
                if (string.IsNullOrWhiteSpace(value))
                    return $"분류표의 {code} 행에 {field} 값이 없습니다. {sourceCell}".TrimEnd();
                var cell = string.IsNullOrWhiteSpace(sourceCell) ? $"분류표 {classification.Code} · {field}" : sourceCell;
                return classification.Code == code ? cell : $"미등록 {code} → 최근접 {classification.Code} · {cell}";
            }
            void AssignClassification(string name, string legacyLabel,
                Func<KacClassification, string> value, Func<KacClassification, string> cell)
            {
                if (!changed.ContainsKey(name) || instance && !profile.InstanceFields.Contains(name)) return;
                if (profile.UseParentClassification)
                {
                    var resolved = ResolveInherited(code, name, value, cell);
                    var count = changed[name];
                    Assign(name, resolved.Value, resolved.Basis);
                    if (resolved.Value == "ND" && changed[name] > count)
                        notes.Add($"{label} / {name}: 확인 필요 — {resolved.Basis}");
                    return;
                }
                var actual = classification == null ? null : value(classification);
                Assign(name, actual, ClassificationBasis(legacyLabel, actual, classification == null ? null : cell(classification)));
            }
            AssignClassification("KBIMS-부위코드", "KBIMS", static row => row.Kbims, static row => row.KbimsSource);
            AssignClassification("조달청표준공사코드", "조달청", static row => row.Procurement, static row => row.ProcurementSource);
            var material = source.OuterMaterial;
            var materialOk = material != null && material.Reason.Length == 0 && material.Fingerprint.Length > 0;
            var fallback = profile.UnresolvedMaterialValue == "ND" && CanUseMaterialFallback(material);
            Assign("재료명", materialOk ? MaterialName(material!) : fallback ? "ND" : null,
                materialOk ? (string.IsNullOrWhiteSpace(MaterialName(material!)) ? "재료명에서 KAC- 접두어를 제외하면 이름이 비어 있습니다." : material!.Basis + " / " + material.Name) : fallback ? "재료 미확인 → ND / " + material!.Reason : material?.Reason is { Length: > 0 } mr ? mr : "외측 재료 정보 없음 — 모델 다시 조회 필요",
                materialOk || fallback ? material : null);
            Assign("업체명", profile.Company, "고정값");
            if (changed.ContainsKey("층") && (!instance || profile.InstanceFields.Contains("층")))
            {
                var floors = rows.Where(r => r.Name == "층").ToList();
                if (floors.Count > 1)
                {
                    plan.RecordKacBlanks(profile, first, floors, "층", null, "동명 매개변수를 하나로 특정할 수 없습니다.");
                    skipped["층"]++;
                    notes.Add($"{label} / 층: 확인 필요 — 동명 매개변수 {floors.Count}개. 기존값 유지");
                }
                else if (floors.Count == 1)
                {
                    var floor = floors[0];
                    if (!floor.HasValue || string.IsNullOrWhiteSpace(floor.Raw))
                    {
                        emptyFloors++;
                        plan.RecordKacBlanks(profile, first, floors, "층", null, "기존 층 표기를 정리하는 규칙입니다. 원래 층 값이 비어 있어 기준층을 정할 수 없습니다.");
                    }
                    else Assign("층", NormalizedFloorName(floor.Raw), "기존 층 텍스트 정리 (GL 높이 접두어 제거 / 지상·지하 층명). 인식 불가 값은 유지");
                }
                else if (profile.ReportUnfilled) Assign("층", null, "정리할 층 매개변수가 없습니다.");
            }
        }
        plan.Notes.Add($"KAC-A-/KAC-S- 유형 {plan.MatchedOwners:N0}개 · 배치 요소 {instances:N0}개 · 변경 {plan.Edits.Count:N0}개 · 동일값 {identical:N0}개 · 확인 필요 {notes.Count:N0}개 · 코드 형식 제외 {outside:N0}개");
        foreach (var name in fields) plan.Notes.Add($"{name}: 변경 예정 {changed[name]:N0}개 · 이미 동일 {same[name]:N0}개 · 확인 필요 {skipped[name]:N0}개");
        if (changed.ContainsKey("층")) plan.Notes.Add($"층: 빈 값 {emptyFloors:N0}개 유지. 각 유형/요소의 현재 텍스트만 정리하며 실제 레벨·위치·높이는 변경하지 않습니다.");
        if (changed.ContainsKey("재료명") && profile.UnresolvedMaterialValue == "ND") plan.Notes.Add($"재료 미확인 → ND 변경 예정 {materialFallbacks:N0}개. 기존 KAC 대상만 적용하며, 재료 조회 실패·정보 누락·실제 읽기전용은 제외합니다.");
        plan.Notes.Add(profile.InstanceFields.Count == 0 ? "유형 매개변수만 변경합니다." : "배치 요소 추가 대상: " + string.Join(", ", fields.Where(profile.InstanceFields.Contains)) + ". 실제 유형 식별자로 연결합니다.");
        if (profile.FillMissingOnly) plan.Notes.Add("공란 보완: 조회 시 값이 있던 매개변수는 유지합니다.");
        else if (profile.FillMissingFields.Count > 0)
            plan.Notes.Add("공란만 채우는 항목: " + string.Join(", ", profile.FillMissingFields));
        if (profile.IncludesBuildingNumbers) PlanBuildingNumbers(profile, all, pendingByKey, plan);
        plan.Notes.Add("확인 필요 항목은 기존값을 유지합니다.");
        plan.Notes.AddRange(notes);
        return plan;
    }
}
