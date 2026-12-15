using System.Text.Json.Serialization;

namespace SunnyParameterManager.Core;

// 조회 범위는 결과와 함께 보관한다. null만 기존 전체 조회이며 빈 목록은 전체 조회가 아니다.
public sealed class QueryPlan
{
    public int Version { get; set; } = 1;
    public List<string> Scopes { get; set; } = [];
    public List<string> Names { get; set; } = [];
    public List<string> Keys { get; set; } = [];
    public bool IncludeOuterMaterial { get; set; }
    public bool IncludeCleanup { get; set; }
    public bool IncludeDefinitions { get; set; }
    // 모델 간 정의·값 전송 전용: 선택 항목만 읽고 요소 식별 목록을 쌓지 않는다.
    public bool TransferOnly { get; set; }
    public bool IncludeMaterialAudit { get; set; }
    public bool IncludeLibraryCodeRename { get; set; }
    public bool IncludeTypeCodeFix { get; set; }
    public bool IncludeProjectBasePointAudit { get; set; }
    public bool IncludeCentralRebuild { get; set; }
    public bool IncludeRoomUse { get; set; }
    public bool IncludeTypePropertyReview { get; set; }
    public TypePropertyReviewQuery? TypeReview { get; set; }
    public bool IncludeOtherElements { get; set; }
    public ValueAuditProfile? ValueAudit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeOpeningHostAudit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpeningSplitSettings? OpeningSplit { get; set; }
    // 이전 Room 조회에는 Revit 고유 이름이 없으므로 새 보고서에 재사용하지 않는다.
    public int RoomIdentityVersion { get; set; }

    public void Validate()
    {
        if (OpeningSplit != null && !IncludeOpeningHostAudit)
            throw new InvalidOperationException("분리 모델 설정은 호스트 절단 점검에서만 사용할 수 있습니다.");
        OpeningSplit?.Validate();
        if (ValueAudit != null || IncludeOpeningHostAudit)
        {
            if (Version != 1 || Scopes?.Count != 0 || Names?.Count != 0 || Keys?.Count != 0 ||
                TransferOnly || IncludeOuterMaterial || IncludeCleanup || IncludeDefinitions || IncludeMaterialAudit ||
                IncludeLibraryCodeRename || IncludeTypeCodeFix || IncludeProjectBasePointAudit || IncludeCentralRebuild || IncludeRoomUse ||
                IncludeTypePropertyReview || TypeReview != null || IncludeOtherElements || RoomIdentityVersion != 0)
                throw new InvalidOperationException("값 검토는 매개변수 편집 조회와 함께 수행할 수 없습니다.");
            if (ValueAudit != null && IncludeOpeningHostAudit)
                throw new InvalidOperationException("호스트 절단 점검과 다른 값 검토는 별도로 실행하세요.");
            ValueAudit?.Validate();
            return;
        }
        if (Version != 1 || Scopes == null || Names == null || Keys == null || Scopes.Count is < 1 or > 3 ||
            Scopes.Any(s => s is not ("유형" or "인스턴스" or "프로젝트 정보")) || Names.Count is < 1 or > 50000 ||
            Names.Any(string.IsNullOrWhiteSpace) || Keys.Count > 50000 || Keys.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("선택 조회 범위가 올바르지 않습니다. 룰셋을 다시 불러오세요.");
        if (IncludeTypePropertyReview && (Scopes.Count != 3 || Scopes.Distinct().Count() != 3 ||
            TypeReview == null || TransferOnly || IncludeOuterMaterial || IncludeDefinitions ||
            IncludeCleanup || IncludeMaterialAudit || IncludeTypeCodeFix || IncludeProjectBasePointAudit || IncludeCentralRebuild || IncludeRoomUse))
            throw new InvalidOperationException("유형속성검토는 룰셋에서 지정한 항목의 읽기 전용 조회를 사용합니다.");
        if (IncludeTypePropertyReview) TypeReview!.Validate();
        if (IncludeLibraryCodeRename && (!Scopes.Contains("유형") || TransferOnly || IncludeDefinitions ||
            IncludeCleanup || IncludeMaterialAudit || IncludeTypeCodeFix || IncludeProjectBasePointAudit ||
            IncludeCentralRebuild || IncludeRoomUse || IncludeTypePropertyReview))
            throw new InvalidOperationException("패밀리·유형 이름은 KAC 속성 조회와 함께 수행할 수 있습니다.");
        if (IncludeCleanup && (!Scopes.Contains("유형") || !Scopes.Contains("인스턴스")))
            throw new InvalidOperationException("유형 정리는 유형·인스턴스 전체 근거 조회가 필요합니다.");
        if (IncludeTypeCodeFix && (Scopes.Count != 1 || Scopes[0] != "유형"))
            throw new InvalidOperationException("유형 코드 보정은 유형 범위만 조회합니다.");
        if (IncludeProjectBasePointAudit && (Scopes.Count != 1 || Scopes[0] != "프로젝트 정보"))
            throw new InvalidOperationException("프로젝트 기준점 점검은 프로젝트 정보 범위만 조회합니다.");
        if (IncludeCentralRebuild && (Scopes.Count != 1 || Scopes[0] != "프로젝트 정보" || IncludeProjectBasePointAudit || IncludeDefinitions || IncludeCleanup || IncludeMaterialAudit || IncludeTypeCodeFix))
            throw new InvalidOperationException("중앙모델 재생성은 파일 상태만 별도로 조회합니다.");
        if (TransferOnly && (IncludeCentralRebuild || IncludeProjectBasePointAudit || IncludeCleanup || IncludeMaterialAudit || IncludeTypeCodeFix || IncludeOuterMaterial))
            throw new InvalidOperationException("매개변수 전송 조회는 다른 점검·정리 작업과 함께 실행하지 않습니다.");
        if (IncludeRoomUse && (RoomIdentityVersion is < 0 or > 3 || !Scopes.Contains("인스턴스") ||
            !IncludeOtherElements && (Scopes.Count != 1 || IncludeOuterMaterial) || !Names.Contains("실명") ||
            (!Names.Contains("용도") && !Keys.Contains(GuardhouseRoomRules.LevelKey)) ||
            TransferOnly || IncludeCentralRebuild || IncludeProjectBasePointAudit || IncludeDefinitions || IncludeCleanup || IncludeMaterialAudit || IncludeTypeCodeFix))
            throw new InvalidOperationException("Room 용도 판정은 Room 인스턴스의 실명·용도 필드를 읽습니다.");
    }
    private bool UseKeysOnly => TransferOnly && Keys.Count > 0;

    public bool Includes(string name, string key) =>
        (!UseKeysOnly && Names.Contains(name, StringComparer.Ordinal)) || Keys.Contains(key, StringComparer.OrdinalIgnoreCase);

    // 이 결과는 파일 조회 동안 재사용한다. 저장하는 QueryPlan의 목록과 형식은 그대로 유지한다.
    public (HashSet<string> Names, HashSet<string> Keys) IndexParameters() =>
        (UseKeysOnly ? new(StringComparer.Ordinal) : Names.ToHashSet(StringComparer.Ordinal),
            Keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
    public bool Covers(QueryPlan required)
    {
        required.Validate();
        // 이전 조회 파일의 전용 조회 범위는 새 설정을 충족한다고 추정하지 않는다.
        if (IncludeTypePropertyReview && TypeReview == null) return false;
        Validate();
        if (ValueAudit != null || required.ValueAudit != null || IncludeOpeningHostAudit != required.IncludeOpeningHostAudit ||
            !Equals(OpeningSplit, required.OpeningSplit))
            return false;
        return (!required.IncludeLibraryCodeRename || IncludeLibraryCodeRename)
            && IncludeTypePropertyReview == required.IncludeTypePropertyReview
            && (!required.IncludeTypePropertyReview || TypeReview!.Covers(required.TypeReview!)) && (!IncludeRoomUse || IncludeOtherElements || required.IncludeRoomUse && !required.IncludeOtherElements) &&
            required.Scopes.All(Scopes.Contains) && required.Names.All(Names.Contains) &&
            required.Keys.All(k => Keys.Contains(k, StringComparer.OrdinalIgnoreCase)) && (!required.IncludeOuterMaterial || IncludeOuterMaterial) && (!required.IncludeCleanup || IncludeCleanup) && (!required.IncludeDefinitions || IncludeDefinitions) && (!required.IncludeMaterialAudit || IncludeMaterialAudit) && (!required.IncludeTypeCodeFix || IncludeTypeCodeFix) && (!required.IncludeProjectBasePointAudit || IncludeProjectBasePointAudit) && (!required.IncludeCentralRebuild || IncludeCentralRebuild) && (!required.IncludeRoomUse || IncludeRoomUse && RoomIdentityVersion >= required.RoomIdentityVersion);
    }
    public static QueryPlan FromRules(RuleSet rules)
    {
        RulePlanner.Validate(rules);
        var kind = rules.GetKind();
        if (kind == RuleKind.ValueAudit) return new QueryPlan { ValueAudit = rules.ValueAudit };
        if (kind == RuleKind.OpeningHostAudit) return new QueryPlan { IncludeOpeningHostAudit = true, OpeningSplit = rules.OpeningSplit };
        if (kind == RuleKind.ProjectParameterTransfer) return ProjectParameterTransfer.DefinitionQuery();
        QueryPlan plan = kind switch
        {
            RuleKind.LibraryCodeRename => new()
            {
                Scopes = ["유형"], Names = [LibraryCodeRenames.QueryName], IncludeLibraryCodeRename = true
            },
            RuleKind.TypePropertyReview => TypeReviewQuery(rules.TypePropertyReview!),
            RuleKind.GuardhouseRooms => new()
            {
                Scopes = ["인스턴스"], Names = ["실명", "지상지하", "층"], IncludeRoomUse = true, RoomIdentityVersion = 3,
                Keys = [GuardhouseRoomRules.NameKey, GuardhouseRoomRules.NumberKey, GuardhouseRoomRules.LevelKey]
            },
            RuleKind.RoomReview => new()
            {
                Scopes = ["인스턴스"], Names = [.. RoomReviewRules.Fields], IncludeRoomUse = true, RoomIdentityVersion = 3
            },
            RuleKind.RoomUse => RoomUseQuery(rules.RoomUse!),
            RuleKind.CentralRebuild => new()
            {
                Scopes = ["프로젝트 정보"], Names = ["중앙모델 파일 상태"], IncludeCentralRebuild = true
            },
            RuleKind.BasePointAudit => new()
            {
                Scopes = ["프로젝트 정보"], Names = ["프로젝트 기준점 공유대지"], IncludeProjectBasePointAudit = true
            },
            RuleKind.TypeCodeFix => new()
            {
                Scopes = ["유형"], Names = ["유형명 정리"], IncludeTypeCodeFix = true
            },
            RuleKind.MaterialAudit => new()
            {
                Scopes = ["유형", "인스턴스"], Names = ["재료"], IncludeMaterialAudit = true
            },
            RuleKind.PropertyDefinitions => new()
            {
                Scopes = ["프로젝트 정보"], IncludeDefinitions = true,
                Names = (rules.Spec!.RemoveOnly
                    ? rules.Spec.RemovalTargets.SelectMany(t => new[] { t.Name, t.KeepName }).Where(n => n.Length > 0)
                    : rules.Spec.Parameters.Select(p => p.Name)).Distinct().ToList()
            },
            RuleKind.ModelCleanup => new()
            {
                Scopes = ["유형", "인스턴스"], Names = ["유형명 정리", .. CleanupPlanner.Flags], IncludeCleanup = true,
                Keys = [CleanupPlanner.WorksetKey, CleanupPlanner.RoomKey, KacRulePlanner.IfcInstanceKey]
            },
            RuleKind.ProjectInformation => new()
            {
                Scopes = ["프로젝트 정보"], Names = rules.Space!.MapAssetNumber ? ["공항코드", "건축물번호", "자산번호"] : ["공항코드", "건축물번호"]
            },
            RuleKind.KacProperties => KacQuery(rules.Kac!),
            _ => new()
            {
                Scopes = rules.Rules.Select(r => r.Match.Scope).Distinct().ToList(),
                Names = rules.Rules.SelectMany(r => r.Set).Select(v => v.Name).Distinct().ToList(),
                Keys = rules.Rules.SelectMany(r => r.Set).Select(v => v.ParameterKey).OfType<string>().Distinct().ToList()
            }
        };
        plan.Validate();
        return plan;
    }

    private static QueryPlan TypeReviewQuery(TypePropertyReviewProfile profile)
    {
        var settings = profile.Settings ?? new TypePropertyReviewSettings();
        return new()
        {
            Scopes = ["유형", "인스턴스", "프로젝트 정보"], IncludeTypePropertyReview = true,
            TypeReview = TypePropertyReviewQuery.FromSettings(settings),
            Names = settings.Columns.Select(c => c.Field).Distinct(StringComparer.Ordinal).ToList()
        };
    }

    private static QueryPlan RoomUseQuery(RoomUseProfile profile)
    {
        var plan = new QueryPlan { Scopes = ["인스턴스"], Names = ["실명", "용도"], IncludeRoomUse = true };
        if (profile.SpaceClassification) plan.Names.Add("공간분류코드");
        if (profile.Finish == null) return plan;
        plan.Names.AddRange(RoomFinishMatcher.Fields);
        plan.Names.AddRange(RoomFinishMatcher.ContextFields);
        plan.Keys = [GuardhouseRoomRules.NumberKey, GuardhouseRoomRules.LevelKey];
        plan.RoomIdentityVersion = 3;
        return plan;
    }

    private static QueryPlan KacQuery(KacRuleProfile profile)
    {
        // 누락을 판정할 때 유형과 인스턴스 양쪽의 필드가 필요하다.
        var plan = new QueryPlan { Scopes = ["유형", "인스턴스"], Names = KacRulePlanner.TargetFields(profile).ToList() };
        if (plan.Names.Contains("다음으로 IFC로 내보내기"))
            plan.Keys = [KacRulePlanner.IfcTypeKey, KacRulePlanner.IfcInstanceKey];
        plan.IncludeOuterMaterial = plan.Names.Contains("재료명");
        if (profile.IncludesBuildingNumbers)
        {
            plan.Scopes.Add("프로젝트 정보");
            plan.Names.Add("건축물번호");
        }
        return plan;
    }

    public bool CanReview(ModelSnapshot model) =>
        (model.Query?.Covers(this) ?? !(IncludeCleanup || IncludeLibraryCodeRename || IncludeTypeCodeFix)) &&
        (RoomIdentityVersion == 0 || model.RoomIdentityVersion >= RoomIdentityVersion) &&
        (!IncludeDefinitions || model.Definitions != null) &&
        (!IncludeOpeningHostAudit || model.Query?.IncludeOpeningHostAudit == true && model.OpeningHosts != null &&
            (OpeningSplit == null || model.OpeningHosts.HasSplitData)) &&
        (!IncludeMaterialAudit || model.MaterialAuditItems != null) &&
        (!IncludeTypePropertyReview || model.Query?.TypeReview != null &&
            model.TypePropertyReview?.FormatVersion == TypePropertyReviewSnapshot.CurrentFormatVersion) &&
        (!IncludeProjectBasePointAudit || model.ProjectBasePointAudit?.FormatVersion == 3) &&
        (!IncludeCentralRebuild || model.CentralRebuild?.FormatVersion == 2);

    public static void RequireCoverage(IEnumerable<ModelSnapshot> models, RuleSet rules)
    {
        var required = FromRules(rules);
        foreach (var model in models)
            if (!required.CanReview(model))
                throw new InvalidOperationException(model.Title + ": 이 룰셋에 필요한 항목을 아직 조회하지 않았습니다. 변경 예정을 적용하거나 정리한 뒤 ‘다시 조회’를 누르세요. 미조회 값은 빈 값이나 ND로 처리하지 않습니다.");
    }
}
