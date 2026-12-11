using SunnyParameterManager.Core;
using System.Text.Json;

internal static class KacRuleTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        RuleSet File() => new() { Version = 2, Name = "분류표 검사", Kac = new()
        {
            ManufacturerInfo = "KAC-v1.0", Company = "ND", MaterialPolicy = "외측-상단-천장하단-단일재료", UnresolvedPolicy = "기존값유지-확인필요",
            Classification = [new() { Code = "CL1210", Kbims = "E22", Procurement = "AEA110", KbimsSource = "시트!I100", ProcurementSource = "시트!H100" }],
            Ifc = [new() { Prefix = "CL", Value = "IfcColumn", Source = "표!E6" }, new() { Prefix = "FA1", Value = "IfcShadingDevice", Source = "표!E29" }, new() { Prefix = "FA2", Value = "IfcFurniture", Source = "표!E30" }]
        }};
        List<ParameterRow> Rows(string type = "KAC-S-CL1210_기둥", string path = "A") =>
            new[] { "다음으로 IFC로 내보내기", "제작정보", "KBIMS-부위코드", "조달청표준공사코드", "재료명", "업체명" }.Select((name, i) => new ParameterRow
            {
                ModelPath = path, ModelTitle = path, OwnerId = "owner", TypeName = type, Scope = "유형", Name = name, ParameterKey = "id:" + i,
                DataType = "autodesk.spec:spec.string-2.0.0", Storage = "String", Editor = "텍스트", Raw = "기존", Display = "기존", HasValue = true,
                OuterMaterial = new() { Name = "KAC-철근콘크리트", Basis = "유형 단일 재료", Fingerprint = "M1" }
            }).ToList();
        RulePlan Plan(List<ParameterRow> rows, RuleSet? file = null) => RulePlanner.Plan(file ?? File(), rows, [], false);
        var file = RulePlanner.Parse(JsonSerializer.Serialize(File()));
        var rows = Rows(); var plan = Plan(rows, file);
        check(plan.Edits.Count == 6 && plan.MatchedOwners == 1, "KAC 6항목 미리보기");
        check(plan.Edits.Single(e => e.Field == "조달청표준공사코드").Value == "AEA110", "KAC 정확한 4자리 코드");
        check(plan.Edits.Single(e => e.Field == "KBIMS-부위코드").Value == "E22", "KAC 부위분류 코드");
        check(plan.Edits.Single(e => e.Field == "제작정보").Value == "KAC-v1.0" && plan.Edits.Single(e => e.Field == "업체명").Value == "ND", "KAC 고정값");
        check(plan.Edits.Single(e => e.Field == "재료명").Value == "철근콘크리트", "재료명 맨앞 KAC 접두어 제거");
        check(plan.Edits.Single(e => e.Field == "재료명").MaterialSource?.Fingerprint == "M1", "재료 입력의 원본 근거 보존");
        check(plan.Edits.Single(e => e.Field == "조달청표준공사코드").Reason.Contains("시트!H100"), "매핑 출처 표시");
        check(rows.All(r => r.Raw == "기존"), "KAC 미리보기는 조회값 불변");
        check(Plan(Rows("KAC-A-CL1210_기둥")).Edits.Count == 6, "건축과 구조 코드 지원");
        check(Plan([.. rows, .. Rows(path: "B")]).Edits.Count == 12, "KAC 파일별 동일 유형 격리");
        foreach (var name in new[] { "KAC-M-CL1210_기둥", "KAC-S-CL12101", "KAC-S-CL121", "앞_KAC-S-CL1210", "CL1210" })
            check(Plan(Rows(name)).Edits.Count == 0, "미지정 공정/코드 형식 제외 " + name);
        check(Plan(Rows("KAC-S-CL1210")).Edits.Count == 6, "유형명 코드로 끝나는 경우");
        check(Plan(Rows("KAC-A-FA1100_차양")).Edits.Any(e => e.Value == "IfcShadingDevice") && Plan(Rows("KAC-A-FA2100_사인")).Edits.Any(e => e.Value == "IfcFurniture"), "FA 숫자 분류별 IFC 구분");
        check(Plan(Rows("KAC-A-CL9999_미등록")).Edits.Count == 4, "미등록 세부코드는 분류값 유지");
        var fillOnly = File();
        fillOnly.Kac!.FillMissingOnly = true;
        fillOnly.Kac.ReportUnfilled = true;
        fillOnly.Kac.NormalizeFloorName = true;
        fillOnly.Kac.UseNearestClassification = true;
        fillOnly.Kac.Classification.Add(new() { Code = "FN9900", Kbims = "E81", Procurement = "EME" });
        fillOnly.Kac.Ifc.Add(new() { Prefix = "FN", Value = "IfcFurnishingElement", Source = "표!E27" });
        fillOnly.Kac.Buildings = [new() { Airport = "CJU", Name = "구관제탑", ManagementCode = "CJU1A002", Ownership = "1", SourceRow = 82 }];
        var rename = RulePlanner.Parse("""{"Version":16,"Name":"PX 코드 변경","LibraryCodeRename":{"SourcePrefix":"PX","TargetCode":"FN9910"}}""");
        var renameRows = Rows("KAC-A-PX517101_ND-960x1460", "CJU-1A002-1-구관제탑-SA.rvt");
        renameRows[0].Raw = renameRows[0].Display = "";
        renameRows[1].Raw = renameRows[1].Display = "기존 검수값";
        renameRows[2].Raw = renameRows[2].Display = "   ";
        renameRows[3].Raw = renameRows[3].Display = "ND";
        renameRows[4].Raw = renameRows[4].Display = "";
        renameRows[4].BlockReason = "다른 사용자가 소유";
        var floor = new ParameterRow
        {
            ModelPath = renameRows[0].ModelPath, OwnerId = "owner", TypeName = renameRows[0].TypeName,
            Scope = "유형", Name = "층", ParameterKey = "floor", HasValue = true, Raw = "GL+6300_지상2층", Display = "GL+6300_지상2층",
            Storage = "String", Editor = "텍스트", DataType = "autodesk.spec:spec.string-2.0.0"
        };
        var building = new ParameterRow
        {
            ModelPath = renameRows[0].ModelPath, OwnerId = "project", Scope = "프로젝트 정보", Name = "건축물번호", ParameterKey = "building",
            HasValue = true, Raw = "기존번호", Display = "기존번호", Storage = "String", Editor = "텍스트", DataType = "autodesk.spec:spec.string-2.0.0"
        };
        const string fileNumberRule = """
            {"Version":2,"Name":"파일명 건축물번호와 제작정보","Kac":{
            "ManufacturerInfo":"KAC-v1.0","Company":"ND","MaterialPolicy":"외측-상단-천장하단-단일재료",
            "UnresolvedPolicy":"기존값유지-확인필요","SelectedFields":["제작정보"],"InstanceFields":["제작정보"],
            "BuildingNumberFromFileName":true}}
            """;
        var fileNumber = RulePlanner.Parse(fileNumberRule);
        var fileNumberQuery = QueryPlan.FromRules(fileNumber);
        check(fileNumberQuery.Names.ToHashSet().SetEquals(["건축물번호", "제작정보"]) &&
            fileNumberQuery.Scopes.Contains("프로젝트 정보") && !fileNumberQuery.IncludeOuterMaterial,
            "파일번호·제작정보 룰셋 전용 조회");
        var fileNumberRows = Rows(path: building.ModelPath);
        var buildPlan = Plan([.. fileNumberRows, building], fileNumber);
        var numberEdit = buildPlan.Edits.Single(e => e.Field == "건축물번호");
        check(buildPlan.Edits.Count == 2 && numberEdit.Value == "1A002-1" && numberEdit.BuildingNumberFromFileName &&
            buildPlan.Edits.Single(e => e.Field == "제작정보").Value == "KAC-v1.0" && building.Raw == "기존번호",
            "엑셀 표 없이 파일번호와 제작정보만 기존값 교체로 검토");
        var previousCentralPath = building.ProjectCentralPath;
        building.ProjectCentralPath = @"Z:\BIM\mwx_1d005-0-관리동-SP.rvt";
        var centralEdit = Plan([building], fileNumber).Edits.Single();
        check(centralEdit.Value == "1D005-0", "로컬 이름보다 중앙파일명 우선, 0과 소문자 처리");
        SpaceRulePlanner.VerifySavedBuildingPlan(centralEdit, building.ProjectCentralPath);
        reject(() => SpaceRulePlanner.VerifySavedBuildingPlan(centralEdit, @"Z:\BIM\MWX-1D006-0-관리동-SP.rvt"),
            "적용 전 모델명의 번호 변경을 발견하면 중단");
        foreach (var invalid in new[] { "PUS-1A001-10-관제탑-SA.rvt", "PUS-11A001-1-SA.rvt", "GMP-1A001-1-SA.rvt", "복사_CJU-1A001-1-SA.rvt" })
        {
            building.ProjectCentralPath = invalid;
            var invalidPlan = Plan([building], fileNumber);
            check(invalidPlan.Edits.Count == 0 && invalidPlan.Notes.Any(note => note.Contains("확인 필요")), "파일번호 형식 밖은 기존값 유지 " + invalid);
            reject(() => SpaceRulePlanner.VerifySavedBuildingPlan(centralEdit, invalid), "적용 시 형식 밖 파일명의 저장된 계획 거부");
        }
        building.ProjectCentralPath = previousCentralPath;
        const string procurementField = "조달청표준공사코드";
        var selective = File();
        selective.Kac!.BuildingNumberFromFileName = true;
        selective.Kac.SelectedFields = ["제작정보", procurementField];
        selective.Kac.InstanceFields = ["제작정보"];
        selective.Kac.FillMissingFields = [procurementField];
        var selectiveRule = RulePlanner.Parse(JsonSerializer.Serialize(selective));
        var selectiveRows = Rows(path: building.ModelPath);
        var procurement = selectiveRows.Single(row => row.Name == procurementField);
        foreach (var existing in new[] { "검토 완료 코드", "ND" })
        {
            procurement.Raw = procurement.Display = existing;
            var kept = Plan([.. selectiveRows, building], selectiveRule);
            check(kept.Edits.Count == 2 && kept.Edits.Any(edit => edit.Field == "제작정보" && edit.Value == "KAC-v1.0") &&
                kept.Edits.Any(edit => edit.Field == "건축물번호" && edit.Value == "1A002-1") &&
                kept.Edits.All(edit => edit.Field != procurementField), "공란 전용 공사코드는 " + existing + " 보존, 건축물번호·제작정보 변경 가능");
        }
        procurement.Raw = procurement.Display = "  ";
        var filled = Plan([.. selectiveRows, building], selectiveRule).Edits.Single(edit => edit.Field == procurementField);
        check(filled.Value == "AEA110" && filled.Reason.Contains("시트!H100"), "공백뿐인 유형의 공사코드는 기준표와 출처로 보완");
        foreach (var row in selectiveRows) row.TypeName = "KAC-S-CL9999_미등록";
        check(Plan(selectiveRows, selectiveRule).Edits.All(edit => edit.Field != procurementField), "기준표에 없는 유형은 공사코드 추측 금지");
        selective.Kac.FillMissingFields = ["재료명"];
        reject(() => RulePlanner.Parse(JsonSerializer.Serialize(selective)), "선택하지 않은 매개변수의 공란 전용 조건 거부");
        var hierarchy = File();
        hierarchy.Kac!.SelectedFields = ["KBIMS-부위코드", procurementField];
        hierarchy.Kac.FillMissingFields = [.. hierarchy.Kac.SelectedFields];
        hierarchy.Kac.UseParentClassification = true;
        hierarchy.Kac.UseNearestClassification = true;
        hierarchy.Kac.MissingClassificationValue = "ND";
        hierarchy.Kac.Classification = [
            new() { Code = "WA8820", Kbims = "E24" },
            new() { Code = "WA8800", Procurement = "AOL" },
            new() { Code = "WA8000", Kbims = "E2", Procurement = "AOD" },
            new() { Code = "WA8821", Kbims = "E243", Procurement = "AOE140" },
            new() { Code = "RF8000", Kbims = "E26", Procurement = "AOD" },
            new() { Code = "AN0000" }
        ];
        RulePlan Inherited(string type)
        {
            var pendingRows = Rows(type);
            foreach (var pendingRow in pendingRows) pendingRow.Raw = pendingRow.Display = "";
            return Plan(pendingRows, hierarchy);
        }
        var parentPlan = Inherited("KAC-A-WA8825_벽");
        check(parentPlan.Edits.Single(edit => edit.Field == "KBIMS-부위코드").Reason.Contains("상위 분류 WA8820") &&
            parentPlan.Edits.Single(edit => edit.Field == procurementField).Reason.Contains("상위 분류 WA8800"),
            "정확 코드 미등록 시 십·백 단위로 두 기준을 독립 검색");
        check(Inherited("KAC-A-WA8820_벽").Edits.Single(edit => edit.Field == "KBIMS-부위코드").Value == "E24" &&
            Inherited("KAC-A-RF8820_지붕").Edits.All(edit => edit.Reason.Contains("상위 분류 RF8000")),
            "정확 값 우선, 8820 → 8800 → 8000 순서");
        check(Inherited("KAC-A-WA8880_벽").Edits.Single(edit => edit.Field == "KBIMS-부위코드").Value == "E2" &&
            Inherited("KAC-A-RF1234_지붕").Edits.All(edit => edit.Reason.Contains("같은 분류 최근접 RF8000")),
            "가까운 이웃보다 상위 분류를 우선하며 최후에 같은 분류 내 최근접 검색");
        var unknownClassification = Inherited("KAC-A-AN0000_기준 없음");
        check(unknownClassification.Edits.Count == 2 && unknownClassification.Edits.All(edit => edit.Value == "ND") &&
            unknownClassification.Notes.Count(note => note.Contains("기준값을 확인할 수 없습니다.")) == 2,
            "분류 전체에 기준값이 없으면 ND로 제안하고 항목별 근거 기록");
        ParameterRow NameRow(string id, string raw, string key, string group) => new()
        {
            ModelPath = renameRows[0].ModelPath, OwnerId = id, ParameterKey = key, Raw = raw, Display = raw,
            Name = key == LibraryCodeRenames.TypeKey ? "유형명" : "패밀리명", LibraryNameGroup = group
        };
        var typeName = NameRow("owner", renameRows[0].TypeName, LibraryCodeRenames.TypeKey, "symbol:family");
        var familyName = NameRow("family", "KAC-PX517101_대변기 칸막이", LibraryCodeRenames.FamilyKey, "family");
        var unrelated = NameRow("unrelated", "APX9100_PX91001T", LibraryCodeRenames.FamilyKey, "family");
        var single = RulePlanner.Plan(rename, [typeName, familyName, unrelated], [], false);
        check(single.Edits.Select(e => e.Value).ToHashSet().SetEquals(["KAC-A-FN9910_ND-960x1460", "KAC-FN9910_대변기 칸막이"]),
            "패밀리와 유형의 독립 PX 4~6자리 코드만 교체");
        var target = NameRow("collision", "KAC-A-FN9910_ND-960x1460", LibraryCodeRenames.TypeKey, "symbol:family");
        check(RulePlanner.Plan(rename, [typeName, target], [], false).Edits.Count == 0, "기존 대상 유형명 중복 제외");
        target = NameRow("collision", "KAC-A-PX9100_ND-960x1460", LibraryCodeRenames.TypeKey, "symbol:family");
        check(RulePlanner.Plan(rename, [typeName, target], [], false).Edits.Count == 0, "두 원본이 같은 이름을 만들면 둘 다 제외");
        var combined = RuleBatch.Plan([fillOnly, rename], [.. renameRows, floor, building, typeName, familyName], [], false);
        check(combined.Edits.Count == 4 && combined.Edits.Any(e => e.Value == "IfcFurnishingElement") &&
            combined.Edits.Any(e => e.Value == "E81" && e.ExpectedLibraryTypeName == "KAC-A-FN9910_ND-960x1460"),
            "룰셋 선택 순서와 상관없이 새 코드로 공란 IFC 및 KBIMS 계산");
        check(combined.Edits.All(e => e.Field is not ("제작정보" or "조달청표준공사코드" or "층" or "건축물번호")),
            "검수값·ND·원래 층 표기·건축물번호 보존");
        check(combined.KacBlankReports.Values.SelectMany(x => x).Any(x => x.Field == "재료명" && !x.Planned) &&
            combined.KacBlankReports.Values.SelectMany(x => x).All(x => x.Field != "건축물번호" && x.Field != "층"),
            "채우지 못한 재료명만 공란 사유에 기록");
        floor.Raw = floor.Display = "";
        check(RulePlanner.Plan(fillOnly, [.. Rows(), floor, building], [], false).KacBlankReports.Values
            .SelectMany(x => x).Any(x => x.Field == "층" && !x.Planned), "빈 층은 근거 부족으로 보고");
        var combinedQuery = RuleBatch.Query([rename, fillOnly]);
        check(combinedQuery.IncludeLibraryCodeRename && combinedQuery.IncludeOuterMaterial &&
            combinedQuery.Covers(QueryPlan.FromRules(rename)) && combinedQuery.Covers(QueryPlan.FromRules(fillOnly)), "두 룰셋이 같은 조회를 공유");
        reject(() => QueryPlan.RequireCoverage([new() { Path = "A" }], rename), "패밀리명 조회 없는 기존 스냅샷 재사용 금지");
        var nearest = File();
        nearest.Kac!.UseNearestClassification = true;
        nearest.Kac.Classification.AddRange([
            new() { Code = "CL1220", Kbims = "E22", Procurement = "AEA122", KbimsSource = "시트!I120", ProcurementSource = "시트!H120" },
            new() { Code = "CL1214", Kbims = "E20" },
            new() { Code = "WA1215", Kbims = "E24", Procurement = "AD" },
            new() { Code = "SI0000" }]);
        var nearestFile = RulePlanner.Parse(JsonSerializer.Serialize(nearest));
        var nearestPlan = Plan(Rows("KAC-S-CL1215_미등록"), nearestFile);
        check(nearestPlan.Edits.Single(e => e.Field == "KBIMS-부위코드").Reason.Contains("최근접 CL1210") &&
            nearestPlan.Edits.Single(e => e.Field == "조달청표준공사코드").Value == "AEA110", "동일 분류 최근접·숫자 동률 시 작은 완전 행과 출처");
        check(Plan(Rows("KAC-S-CL1219"), nearestFile).Edits.Single(e => e.Field == "조달청표준공사코드").Value == "AEA122",
            "미등록 코드는 더 가까운 위 또는 아래 숫자 사용");
        check(Plan(Rows("KAC-S-CL1214"), nearestFile).Edits.All(e => e.Field != "조달청표준공사코드"),
            "등록 코드의 원본 상속 값은 룰셋에 저장하며 최근접의 미등록 분기를 사용하지 않음");
        check(Plan(Rows("KAC-A-SI9999"), nearestFile).Edits.All(e => e.Field is not ("조달청표준공사코드" or "KBIMS-부위코드")),
            "동일 접두어에 확정값이 없으면 다른 분류에서 차용하지 않음");
        rows = Rows(); rows[0].OuterMaterial!.Reason = "다중 재료 외측 불명";
        plan = Plan(rows); check(plan.Edits.Count == 5 && plan.Notes.Any(n => n.Contains("다중 재료")), "외측 불명 기존 재료명 유지와 안내");
        rows = Rows(); rows.ForEach(r => r.OuterMaterial = null);
        check(Plan(rows).Edits.Count == 5 && Plan(rows).Notes.Any(n => n.Contains("다시 조회")), "이전 조회 기록 재료 자동 추정 금지");
        rows = Rows(); rows[0].OuterMaterial!.Name = "도료-KAC-백색";
        check(Plan(rows).Edits.Single(e => e.Field == "재료명").Value == "도료-KAC-백색", "중간 KAC 문자열 유지");
        rows = Rows(); rows[0].OuterMaterial!.Name = "KAC-";
        check(Plan(rows).Edits.Count == 5, "접두어만 있는 재료명 자동 지우기 금지");
        rows = Rows(); rows[1].BlockReason = "수식";
        check(Plan(rows).Edits.Count == 5, "읽기전용은 유지하고 나머지 검토");
        rows = Rows(); rows[1].Storage = "Integer";
        check(Plan(rows).Edits.Count == 5, "KAC 문자 아닌 자료형 건너뛰기");
        rows = Rows(); rows[1].DataType = "autodesk.spec.aec:number-2.0.0";
        check(Plan(rows).Edits.Count == 5, "자료형 불일치 차단");
        rows = Rows(); rows[1].DataType = "autodesk.spec.aec:multilineText-2.0.0";
        check(Plan(rows).Edits.Count == 6, "실제 Revit 여러 줄 텍스트 자료형 지원");
        rows = Rows(); rows[1].DataType = "autodesk.spec:string.text-2.0.0";
        check(Plan(rows).Edits.Count == 5, "존재하지 않는 추정 텍스트 자료형 거부");
        rows = Rows(); rows[1].DataType = "autodesk.spec.string:url-2.0.0";
        check(Plan(rows).Edits.Count == 5, "URL을 텍스트 업무 항목으로 오인하지 않기");
        rows = Rows(); var duplicate = Rows()[1]; duplicate.ParameterKey = "guid:다른매개변수"; rows.Add(duplicate);
        check(Plan(rows).Edits.Count == 5, "동명 매개변수 임의 선택 금지");
        rows = Rows(); rows.ForEach(r => r.Scope = "인스턴스"); check(Plan(rows).Edits.Count == 0, "유형 규칙 인스턴스 오적용 금지");
        rows = Rows(); rows[1].Raw = rows[1].Display = "KAC-v1.0";
        check(Plan(rows).Edits.Count == 5, "KAC 동일값 제외");
        rows = Rows(); var pending = EditPlanner.Stage([rows[1]], "수동값");
        reject(() => RulePlanner.Plan(File(), rows, pending, false), "KAC 수동 변경 충돌 전체 보류");
        check(pending.Single().Value == "수동값", "충돌 기존 변경 보존");
        file = File(); file.Kac!.Classification.Add(file.Kac.Classification[0]); reject(() => Plan(Rows(), file), "확정표의 중복코드는 거부");
        file = File(); file.Kac!.MaterialPolicy = "임의"; reject(() => Plan(Rows(), file), "임의 재료 정책 거부");
        file = File(); file.Kac!.Scope = "인스턴스"; reject(() => Plan(Rows(), file), "KAC 범위 무단 확장 거부");
        reject(() => RulePlanner.Parse(JsonSerializer.Serialize(File()).Replace("\"Company\":", "\"Typo\":")), "KAC 알 수 없는 속성 거부");
        var retry = File();
        retry.Kac!.Buildings = [new() { Airport="CJU", Name="구관제탑", ManagementCode="CJU1A002", Ownership="1", SourceRow=82 }];
        retry.Kac.SelectedFields = ["KBIMS-부위코드","조달청표준공사코드","제작정보"];
        var retryPath = "CJU-1A002-1-구관제탑-SA.rvt";
        var retryRows = Rows(path:retryPath);
        var projectNumber = new ParameterRow { Scope="프로젝트 정보", ModelPath=retryPath, OwnerId="project", Name="건축물번호",
            DataType="autodesk.spec:spec.string-2.0.0", ParameterKey="id:42", Storage="String", Editor="텍스트", Display="1A001-1", HasValue=true };
        retryRows.Add(projectNumber);
        var retryPlan = Plan(retryRows, retry);
        check(retryPlan.Edits.Count==4 && retryPlan.Edits.Single(e=>e.Field=="건축물번호").Value=="1A002-1" &&
            retryPlan.Edits.All(e=>e.Field=="건축물번호" || retry.Kac.SelectedFields.Contains(e.Field)) &&
            !QueryPlan.FromRules(retry).IncludeOuterMaterial, "프로젝트정보와 지정한 세 속성만 재검토·복구");
        projectNumber.Display="1A002-1";
        check(Plan(retryRows,retry).Edits.All(e=>e.Field!="건축물번호"), "재실행 때 정상 건축물번호 변경 없음");
        var blankRule = File();
        blankRule.Kac!.ReportUnfilled = true;
        blankRule.Kac.NormalizeFloorName = true;
        blankRule.Kac.Classification[0].Procurement = "";
        var blankRows = Rows();
        foreach (var r in blankRows.Where(r => r.Name is "제작정보" or "조달청표준공사코드" or "업체명"))
        { r.Display = r.Raw = " "; }
        blankRows.Single(r => r.Name == "제작정보").BlockReason = "그룹 제한";
        var blankPlan = Plan(blankRows, blankRule);
        var blanks = blankPlan.KacBlankReports[blankRule.Kac];
        check(blanks.Count == 4 && blanks.Single(b => b.Field == "층").Condition == "매개변수 없음" &&
            blanks.Single(b => b.Field == "제작정보") is { Reason: "그룹 제한", Expected: "KAC-v1.0" } &&
            blanks.Single(b => b.Field == "조달청표준공사코드").Reason.Contains("시트!H100"), "빈 값·정의 없음·기준표 공란을 근거와 함께 구분");
        var approved = blankPlan.Edits.ToDictionary(e => e.Original.Key);
        var outcomes = new Dictionary<string, Response?> { ["A"] = new() { Success = true } };
        check(KacBlankItem.AfterApply(blanks, approved, outcomes).Count() == 3, "저장된 공란은 미입력 엑셀에서 제외");
        outcomes["A"] = new() { RequiresAttention=true, CentralSynchronized=true };
        check(KacBlankItem.AfterApply(blanks, approved, outcomes).Count() == 3, "동기화 후 반환 경고를 미입력으로 오인하지 않음");
        outcomes["A"] = new() { Message="차용 중" };
        check(KacBlankItem.AfterApply(blanks, approved, outcomes).Single(b => b.Field == "업체명").Reason.Contains("차용 중"), "저장 실패 원인 표시");
        outcomes["A"] = null;
        check(KacBlankItem.AfterApply(blanks, approved, outcomes).Single(b => b.Field == "업체명").Condition.Contains("확인 필요"), "응답 불명은 공란 확정 금지");
        outcomes.Clear();
        check(KacBlankItem.AfterApply(blanks, approved, outcomes).Any(b => b.Reason.Contains("시작하지 않았")), "후속 모델 미처리 구분");
        check(KacBlankItem.AfterApply(blanks, new Dictionary<string,ValueEdit>(), outcomes).Any(b => b.Reason.Contains("목록에 포함되지")), "직접 제외한 변경 구분");
        var second = blanks[0] with { ModelPath = "B", Model = "B" };
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SunnyKac-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        var rulePath = System.IO.Path.Combine(folder, "보고서.sunnyrules.json");
        try
        {
            string Save() => SunnyParameterManager.Desktop.KacBlankWorkbook.Save(rulePath, [.. blanks, second])!;
            var first = Save();
            var bytes = System.IO.File.ReadAllBytes(first);
            var next = Save();
            check(first != next && System.IO.File.ReadAllBytes(first).SequenceEqual(bytes), "같은 날 두 번 저장해도 최초 미입력 엑셀 보존");
            using var zip = System.IO.Compression.ZipFile.OpenRead(first);
            string Xml(string name) { using var stream = zip.GetEntry(name)!.Open(); return System.Xml.Linq.XDocument.Load(stream).ToString(); }
            check(Xml("xl/workbook.xml").Contains("미입력 요약") && Xml("xl/worksheets/sheet2.xml").Contains("그룹 제한") &&
                Xml("xl/worksheets/sheet3.xml").Contains(">B<") && Xml("xl/worksheets/sheet1.xml").Contains("건수"), "모델별 상세와 요약 XLSX 내용 검증");
            check(SunnyParameterManager.Desktop.KacBlankWorkbook.Save(rulePath, []) == null, "미입력 0건은 빈 파일 생성 안 함");
        }
        finally
        {
            foreach (var output in System.IO.Directory.EnumerateFiles(folder, "*.xlsx")) System.IO.File.Delete(output);
            System.IO.Directory.Delete(folder);
        }
        var materialEdit = Plan(Rows()).Edits.Single(e => e.Field == "재료명");
        KacRulePlanner.CheckMaterial(materialEdit, materialEdit.MaterialSource); check(true, "재료 최신성 일치");
        reject(() => KacRulePlanner.CheckMaterial(materialEdit, new() { Name = "KAC-철근콘크리트", Basis = "유형 단일 재료", Fingerprint = "다른층" }), "외측층 변경 차단");
        reject(() => KacRulePlanner.CheckMaterial(materialEdit, null), "재료 근거 상실 차단");
        reject(() => KacRulePlanner.CheckMaterial(materialEdit, new() { Name = "KAC-다른이름", Basis = "유형 단일 재료", Fingerprint = "M1" }), "재료 이름 변경 차단");
        var roundTrip = JsonSerializer.Deserialize<ValueEdit>(JsonSerializer.Serialize(materialEdit))!;
        check(roundTrip.MaterialSource!.Fingerprint == "M1", "작업 저장 시 재료 근거 보존");
        rows = Rows(); rows[0].ParameterKey = KacRulePlanner.IfcTypeKey; rows[0].Name = "IFC로 다음 유형 내보내기";
        check(Plan(rows).Edits.Any(e => e.Original.ParameterKey == KacRulePlanner.IfcTypeKey && e.Value == "IfcColumn"), "실제 Revit 유형 IFC 번역명 연결");
        rows[0].Name = "Export Type to IFC As";
        check(Plan(rows).Edits.Count == 6, "IFC 기본 식별자는 영문 Revit에서도 연결");
        var impostor = Rows()[0]; rows.Add(impostor);
        check(Plan(rows).Edits.Count == 6 && Plan(rows).Edits.All(e => e.Original.ParameterKey != impostor.ParameterKey), "기본 IFC 존재 시 동명 사용자 필드로 오입력 금지");
        rows = Rows(); rows[0].ParameterKey = "builtin:-1019017";
        check(Plan(rows).Edits.Count == 5, "이름이 같아도 미리 정의된 IFC 유형을 엔티티 필드로 오인 금지");
        List<ParameterRow> Mixed()
        {
            var typeRows = Rows(); typeRows.ForEach(r => r.TypeOwnerId = r.OwnerId);
            typeRows.RemoveAll(r => r.Name is "재료명" or "업체명");
            typeRows[0].Name = "IFC로 다음 유형 내보내기"; typeRows[0].ParameterKey = KacRulePlanner.IfcTypeKey;
            foreach (var id in new[] { "instance-1", "instance-2" })
            {
                var items = Rows().Where(r => r.Name is "재료명" or "업체명" or "다음으로 IFC로 내보내기").ToList();
                foreach (var r in items)
                { r.Scope = "인스턴스"; r.OwnerId = r.ElementId = id; r.TypeOwnerId = "owner"; r.OuterMaterial = null; if (r.Name == "다음으로 IFC로 내보내기") r.ParameterKey = KacRulePlanner.IfcInstanceKey; }
                typeRows.AddRange(items);
            }
            return typeRows;
        }
        file = File(); file.Kac!.InstanceFields = ["재료명", "업체명", "다음으로 IFC로 내보내기"];
        rows = Mixed(); plan = Plan(rows, file);
        check(plan.Edits.Count == 10 && plan.Edits.Count(e => e.Original.Scope == "인스턴스") == 6, "실제 유형 기준으로 모든 배치 요소의 세 항목 준비");
        check(plan.Edits.Where(e => e.Field == "재료명").All(e => e.Value == "철근콘크리트" && e.MaterialSource?.Fingerprint == "M1"), "인스턴스 재료명은 유형 외측 근거 사용");
        check(plan.Edits.Count(e => e.Value == "IfcColumn") == 3, "유형 IFC와 인스턴스 IFC를 각각 정확한 필드에 지정");
        check(plan.Notes.Any(n => n.Contains("재료명: 변경 예정 2개")), "항목별 변경 개수 요약");
        check(Plan(Mixed()).Edits.All(e => e.Original.Scope == "유형"), "기존 룰셋 인스턴스 범위 자동 확대 금지");
        rows = Mixed(); rows.Where(r => r.Scope == "인스턴스").ToList().ForEach(r => r.TypeOwnerId = "");
        check(Plan(rows, file).Edits.Count == 4 && Plan(rows, file).Notes.Any(n => n.Contains("다시 조회")), "구버전 조회의 이름 기반 유형 연결 금지");
        rows = Mixed(); rows.Where(r => r.Scope == "인스턴스").ToList().ForEach(r => r.TypeOwnerId = "동명다른유형");
        check(Plan(rows, file).Edits.Count == 4, "동명 다른 유형 식별자 연결 금지");
        rows = Mixed(); rows.Where(r => r.Scope == "인스턴스").ToList().ForEach(r => r.ModelPath = "B");
        check(Plan(rows, file).Edits.Count == 4, "다른 모델의 같은 유형 ID 연결 금지");
        rows = Mixed(); rows.Single(r => r.OwnerId == "instance-1" && r.Name == "재료명").BlockReason = "수식";
        check(Plan(rows, file).Edits.Count == 9, "읽기전용 인스턴스는 보존하고 사유 표시");
        rows = Mixed(); var extra = Rows()[4]; extra.Scope = "프로젝트 정보"; rows.Add(extra);
        check(Plan(rows, file).Edits.Count == 10, "프로젝트 정보의 동명 재료명 제외");
        rows = Mixed(); rows[0].OuterMaterial!.Reason = "일반 유형 다중 재료";
        check(Plan(rows, file).Edits.Count == 8, "외측 불명은 같은 유형 모든 인스턴스 재료명 유지");
        rows = Mixed(); var pendingInstance = EditPlanner.Stage([rows.First(r => r.Scope == "인스턴스" && r.Name == "업체명")], "수동 업체");
        reject(() => RulePlanner.Plan(file, rows, pendingInstance, false), "인스턴스 기존 입력 충돌 전체 보류");
        var actualRow = Mixed().First(r => r.Scope == "인스턴스");
        var expectedRow = JsonSerializer.Deserialize<ParameterRow>(JsonSerializer.Serialize(actualRow))!;
        actualRow.TypeOwnerId = "동명 교체 유형";
        reject(() => EditPlanner.CheckFresh(expectedRow, actualRow), "조회 후 동명 유형 교체도 실제 ID로 차단");
        file = File(); file.Kac!.InstanceFields = ["임의 항목"];
        reject(() => Plan(Mixed(), file), "승인하지 않은 인스턴스 항목 범위 거부");
        file = File(); file.Kac!.InstanceFields = ["재료명", "재료명"];
        reject(() => Plan(Mixed(), file), "인스턴스 항목 중복 거부");
        var ndFile = File(); ndFile.Kac!.InstanceFields = ["재료명", "업체명", "다음으로 IFC로 내보내기"];
        ndFile.Kac.UnresolvedMaterialValue = "ND";
        MaterialEvidence Missing() => new() { FallbackAllowed = true, Reason = "유형에 지정된 재료 없음" };
        rows = Rows(); rows.ForEach(r => r.OuterMaterial = Missing());
        plan = Plan(rows, ndFile); var ndEdit = plan.Edits.Single(e => e.Field == "재료명");
        check(ndEdit.Value == "ND" && ndEdit.MaterialSource?.FallbackAllowed == true, "미확인 유형 재료명 ND와 재검증 근거");
        check(ndEdit.Reason.Contains("재료 미확인 → ND"), "ND 입력 근거와 사유 표시");
        check(plan.Notes.Any(n => n.Contains("ND 변경 예정 1개")), "ND 별도 요약 개수");
        check(Plan(rows).Edits.All(e => e.Field != "재료명"), "기존 룰셋은 미확인 재료명 유지");
        check(Plan(Rows(), ndFile).Edits.Single(e => e.Field == "재료명").Value == "철근콘크리트", "확인한 재료를 ND로 바꾸지 않기");
        rows = Mixed(); rows.Where(r => r.Scope == "유형").ToList().ForEach(r => r.OuterMaterial = Missing());
        check(Plan(rows, ndFile).Edits.Count(e => e.Field == "재료명" && e.Value == "ND") == 2, "미확인 유형의 모든 배치 요소에 ND");
        rows.ForEach(r => r.TypeName = "일반 유형");
        check(Plan(rows, ndFile).Edits.Count == 0, "ND도 기존 KAC 범위 밖으로 확장 금지");
        rows = Rows(); rows.ForEach(r => r.Scope = "프로젝트 정보");
        check(Plan(rows, ndFile).Edits.Count == 0, "ND 프로젝트 정보 제외");
        rows = Rows(); rows.ForEach(r => r.OuterMaterial = null);
        check(Plan(rows, ndFile).Edits.All(e => e.Field != "재료명"), "조회 누락은 재료 없음으로 취급하지 않기");
        rows.ForEach(r => r.OuterMaterial = new() { Reason = "재료 조회 실패" });
        check(Plan(rows, ndFile).Edits.All(e => e.Field != "재료명"), "재료 API 조회 실패는 ND로 덮어쓰지 않기");
        rows.ForEach(r => r.OuterMaterial = Missing()); rows[4].BlockReason = "수식";
        check(Plan(rows, ndFile).Edits.All(e => e.Field != "재료명"), "ND 실제 읽기전용 유지");
        rows[4].BlockReason = ""; rows[4].Raw = rows[4].Display = "ND";
        check(Plan(rows, ndFile).Edits.All(e => e.Field != "재료명"), "이미 ND는 재입력 제외");
        rows[4].Raw = rows[4].Display = "기존 수동명";
        check(Plan(rows, ndFile).Edits.Single(e => e.Field == "재료명").Before == "기존 수동명", "ND 덮어쓰기의 기존값 표시");
        reject(() => RulePlanner.Plan(ndFile, rows, EditPlanner.Stage([rows[4]], "다른 예정값"), false), "ND와 수동 변경 충돌 보류");
        rows.Add(new() { ModelPath = "A", OwnerId = "owner", Scope = "유형", TypeName = rows[0].TypeName, Name = "재료명", ParameterKey = "id:duplicate" });
        check(Plan(rows, ndFile).Edits.All(e => e.Field != "재료명"), "ND 동명 다중 후보 차단");
        KacRulePlanner.CheckMaterial(ndEdit, Missing()); check(true, "ND 미확인 상태 재검증 성공");
        reject(() => KacRulePlanner.CheckMaterial(ndEdit, new() { Name = "KAC-새 재료", Fingerprint = "new" }), "ND 계획 뒤 실제 재료 발견 시 차단");
        reject(() => KacRulePlanner.CheckMaterial(ndEdit, new() { Reason = "재료 조회 실패" }), "ND 재검증 중 API 실패 차단");
        reject(() => KacRulePlanner.CheckMaterial(ndEdit, null), "ND 재검증 정보 상실 차단");
        reject(() => KacRulePlanner.CheckMaterial(ndEdit, new() { FallbackAllowed = true, Reason = "다른 미확인 상태" }), "ND 미확인 사유 변경 차단");
        var ndRoundTrip = JsonSerializer.Deserialize<ValueEdit>(JsonSerializer.Serialize(ndEdit))!;
        check(ndRoundTrip.MaterialSource!.FallbackAllowed, "ND 근거 작업 저장 왕복");
        ndRoundTrip.Value = "다른값";
        reject(() => KacRulePlanner.CheckMaterial(ndRoundTrip, Missing()), "미확인 근거로 ND 이외 값 쓰기 금지");
        file = File(); file.Kac!.UnresolvedMaterialValue = "임의";
        reject(() => Plan(Rows(), file), "임의 미확인 대체값 거부");
        check(RulePlanner.Parse(JsonSerializer.Serialize(ndFile)).Kac!.UnresolvedMaterialValue == "ND", "새 ND 룰셋 파싱");
        var allFieldsFile = File();
        allFieldsFile.Kac!.InstanceFields = ["다음으로 IFC로 내보내기", "제작정보", "KBIMS-부위코드", "조달청표준공사코드", "재료명", "업체명"];
        List<ParameterRow> AllScopes(bool typeFields)
        {
            var result = Rows(); result.ForEach(r => r.TypeOwnerId = r.OwnerId);
            if (!typeFields) result.RemoveAll(r => r.Name != "다음으로 IFC로 내보내기");
            foreach (var id in new[] { "instance-1", "instance-2" })
            {
                var batch = Rows();
                foreach (var r in batch)
                {
                    r.Scope = "인스턴스"; r.OwnerId = r.ElementId = id; r.TypeOwnerId = "owner"; r.OuterMaterial = null;
                    if (r.Name == "다음으로 IFC로 내보내기") r.ParameterKey = KacRulePlanner.IfcInstanceKey;
                }
                result.AddRange(batch);
            }
            return result;
        }
        check(RulePlanner.Parse(JsonSerializer.Serialize(allFieldsFile)).Kac!.InstanceFields.Count == 6, "6항목 인스턴스 명시 허용");
        rows = AllScopes(false); plan = Plan(rows, allFieldsFile);
        check(plan.Edits.Count == 13, "유형에 없는 업무 필드도 실제 인스턴스에서 입력");
        foreach (var (name, value) in new[] { ("제작정보", "KAC-v1.0"), ("KBIMS-부위코드", "E22"), ("조달청표준공사코드", "AEA110") })
        {
            check(plan.Edits.Count(e => e.Field == name && e.Value == value && e.Original.Scope == "인스턴스") == 2, name + " 같은 유형 모든 요소 적용");
            check(plan.Notes.Any(n => n.Contains(name + ": 변경 예정 2개")), name + " 인스턴스 요약");
        }
        check(Plan(AllScopes(true), allFieldsFile).Edits.Count == 18, "유형과 인스턴스 양쪽에 있으면 각 실제 필드 편집");
        rows = AllScopes(true); rows.RemoveAll(r => r.Scope == "인스턴스" && r.Name is "KBIMS-부위코드" or "조달청표준공사코드");
        plan = Plan(rows, allFieldsFile);
        check(plan.Edits.Count(e => e.Field is "KBIMS-부위코드" or "조달청표준공사코드") == 2 &&
            !plan.Notes.Any(n => n.Contains("/ 인스턴스") && (n.Contains("/ KBIMS-부위코드:") || n.Contains("/ 조달청표준공사코드:"))), "유형 전용 코드의 인스턴스 누락 오안내 방지");
        rows = AllScopes(false); rows.RemoveAll(r => r.Name == "KBIMS-부위코드");
        check(Plan(rows, allFieldsFile).Notes.Any(n => n.Contains("/ KBIMS-부위코드: 확인 필요") && n.Contains("매개변수 0개")), "양쪽 모두 없는 필드는 조용히 생략하지 않기");
        check(Plan(AllScopes(false), ndFile).Edits.All(e => e.Field is not ("제작정보" or "KBIMS-부위코드" or "조달청표준공사코드")), "기존 3항목 룰셋의 인스턴스 범위 보존");
        rows = AllScopes(false); rows.Single(r => r.OwnerId == "instance-1" && r.Name == "KBIMS-부위코드").BlockReason = "수식";
        check(Plan(rows, allFieldsFile).Edits.Count(e => e.Field == "KBIMS-부위코드") == 1, "인스턴스 KBIMS 읽기전용은 우회하지 않기");
        rows = AllScopes(false); var secondCode = JsonSerializer.Deserialize<ParameterRow>(JsonSerializer.Serialize(rows.First(r => r.Name == "KBIMS-부위코드")))!;
        secondCode.ParameterKey = "guid:other"; rows.Add(secondCode);
        check(Plan(rows, allFieldsFile).Edits.Count(e => e.Field == "KBIMS-부위코드") == 1, "인스턴스 동명 KBIMS 후보 중 임의 선택 금지");
        rows = AllScopes(false); rows.Where(r => r.Name == "조달청표준공사코드").ToList().ForEach(r => r.DataType = "autodesk.spec.aec:number-2.0.0");
        check(Plan(rows, allFieldsFile).Edits.All(e => e.Field != "조달청표준공사코드"), "인스턴스 조달청 자료형 불일치 유지");
        rows = AllScopes(false); rows.Where(r => r.Scope == "인스턴스").ToList().ForEach(r => r.TypeOwnerId = "다른 유형");
        check(Plan(rows, allFieldsFile).Edits.Count == 1, "6항목도 실제 소속 유형 불일치 시 차단");
        rows = AllScopes(false); rows.ForEach(r => r.TypeName = "KAC-A-CL9999_미등록");
        check(Plan(rows, allFieldsFile).Edits.All(e => e.Field is not ("KBIMS-부위코드" or "조달청표준공사코드")), "인스턴스라도 미등록 분류코드는 추정 금지");
        var blankMapping = File(); blankMapping.Kac!.InstanceFields = [.. allFieldsFile.Kac.InstanceFields];
        blankMapping.Kac.Classification[0].Kbims = blankMapping.Kac.Classification[0].Procurement = "";
        check(Plan(AllScopes(false), blankMapping).Edits.All(e => e.Field is not ("KBIMS-부위코드" or "조달청표준공사코드")), "빈 분류코드는 인스턴스 기존값도 지우지 않기");
        rows = AllScopes(false); rows.Where(r => r.Name == "KBIMS-부위코드").ToList().ForEach(r => r.Raw = r.Display = "E22");
        check(Plan(rows, allFieldsFile).Edits.All(e => e.Field != "KBIMS-부위코드"), "인스턴스 KBIMS 동일값 제외");
        rows = AllScopes(false); var pendingCode = EditPlanner.Stage([rows.First(r => r.Name == "조달청표준공사코드")], "수동 코드");
        reject(() => RulePlanner.Plan(allFieldsFile, rows, pendingCode, false), "인스턴스 조달청 수동 변경 충돌 보류");
        rows = AllScopes(false); rows.Where(r => r.Scope == "인스턴스").ToList().ForEach(r => r.Scope = "프로젝트 정보");
        check(Plan(rows, allFieldsFile).Edits.Count == 1, "6항목도 프로젝트 정보로 확장 금지");
        var floorFile = File(); floorFile.Kac!.NormalizeFloorName = true; floorFile.Kac.InstanceFields = ["층"];
        ParameterRow Floor(string value, string id = "owner", string scope = "유형") => new()
        {
            ModelPath = "A", ModelTitle = "A", OwnerId = id, TypeOwnerId = "owner", Scope = scope,
            TypeName = "KAC-S-CL1210_기둥", Name = "층", ParameterKey = "guid:floor",
            DataType = "autodesk.spec:spec.string-2.0.0", Storage = "String", Editor = "텍스트", HasValue = true, Raw = value, Display = value
        };
        foreach (var (input, output) in new[] { ("GL+6300_지상2층", "지상2층"), ("GL-3000_지하1층", "지하1층"),
            ("GL±0_지상1층", "지상1층"), (" gl + 6300.5 _ 지상 2 층 ", "지상2층"), ("지하 12 층", "지하12층") })
        {
            var f = Floor(input); var result = Plan([.. Rows(), f], floorFile);
            check(result.Edits.Single(e => e.Field == "층").Value == output && f.Raw == input, "층 기존값 정리: " + input);
        }
        foreach (var input in new[] { "", " ", "지상2층", "GL+6300_옥탑층", "지상1층~지상3층", "GL+6300_지상2층_기계실", "임의_지상2층", "지상1층_지상2층", "ND" })
            check(Plan([.. Rows(), Floor(input)], floorFile).Edits.All(e => e.Field != "층"), "빈 값·동일값·모호한 층 보존: " + input);
        check(!RulePlanner.Parse(JsonSerializer.Serialize(File())).Kac!.NormalizeFloorName, "구 룰셋 층 정리 기본 꺼짐");
        check(RulePlanner.Parse(JsonSerializer.Serialize(floorFile)).Kac!.NormalizeFloorName, "층 정책 파일 왕복");
        check(Plan([.. Rows(), Floor("GL+6300_지상2층")]).Edits.Count == 6, "구 룰셋의 6항목만 적용");
        List<ParameterRow> floorRows = [.. Rows(), Floor("GL+6300_지상2층"), Floor("GL±0_지상1층", "i1", "인스턴스"), Floor("GL-3000_지하1층", "i2", "인스턴스"), Floor("", "i3", "인스턴스")];
        var floorsPlan = Plan(floorRows, floorFile);
        check(floorsPlan.Edits.Count == 9 && floorsPlan.Edits.Single(e => e.Original.OwnerId == "i1").Value == "지상1층" &&
            floorsPlan.Edits.Single(e => e.Original.OwnerId == "i2").Value == "지하1층", "같은 유형도 각 요소 현재 층 유지하고 빈 요소 채우지 않기");
        check(floorsPlan.Notes.Any(n => n.Contains("빈 값 1개 유지")), "빈 층 유지 요약");
        var floorRow = Floor("GL+6300_지상2층"); floorRow.HasValue = false;
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "HasValue 없는 층은 유지");
        floorRow.HasValue = true; floorRow.BlockReason = "수식";
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "읽기전용 층 유지");
        floorRow.BlockReason = ""; floorRow.Storage = "ElementId";
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "실제 레벨 참조 변경 금지");
        floorRow = Floor("GL+6300_지상2층"); var otherFloor = Floor("GL+6300_지상2층"); otherFloor.ParameterKey = "guid:other";
        check(Plan([.. Rows(), floorRow, otherFloor], floorFile).Edits.Count == 6, "동명 층 매개변수 임의 선택 금지");
        reject(() => RulePlanner.Plan(floorFile, [.. Rows(), floorRow], EditPlanner.Stage([floorRow], "수동층"), false), "층 수동 변경 충돌 보류");
        var changedFloor = Floor("GL+10000_지상3층");
        reject(() => EditPlanner.CheckFresh(floorRow, changedFloor), "조회 후 층 변경은 저장 전 차단");
        floorRow.Scope = "프로젝트 정보";
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "층 프로젝트 정보 제외");
        floorRow = Floor("GL+6300_지상2층"); floorRow.TypeName = "일반 유형"; floorRow.OwnerId = "other";
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "층 KAC 범위 외 제외");
        floorRow = Floor("GL+6300_지상2층", "i1", "인스턴스"); floorRow.TypeOwnerId = "다른 유형";
        check(Plan([.. Rows(), floorRow], floorFile).Edits.Count == 6, "층 실제 유형 연결 불일치 차단");
        floorFile.Kac.InstanceFields = [];
        check(Plan(floorRows, floorFile).Edits.Count == 7, "층 인스턴스는 명시한 경우만 적용");
        floorFile.Kac.NormalizeFloorName = false; floorFile.Kac.InstanceFields = ["층"];
        reject(() => Plan(Rows(), floorFile), "층 정책 없이 인스턴스 항목 추가 거부");
        // 사용자 원본은 저장소/배포에 넣지 않는다. 환경변수로 지정했을 때만 생성한 실제 룰셋도 평가한다.
        var actualFile = Environment.GetEnvironmentVariable("SUNNY_KAC_RULE_TEST_FILE");
        if (!string.IsNullOrWhiteSpace(actualFile))
        {
            var actual = RulePlanner.Parse(System.IO.File.ReadAllText(actualFile));
            if (actual.Kac!.NormalizeFloorName)
                check(Plan([.. Rows(), Floor("GL+6300_지상2층")], actual).Edits.Single(e => e.Field == "층").Value == "지상2층", "전달할 실제 7항목 룰셋 층 정리");
            check(Plan(Rows(), actual).Edits.Count == 6, "실제 생성한 룰셋 불러오기와 6항목 적용 계획");
            check(Plan(Rows("KAC-A-WA7140_벽"), actual).Edits.Single(e => e.Field == "조달청표준공사코드").Value == "ANC362", "실제 표 중복 코드 첫 값");
            if (actual.Kac!.UnresolvedMaterialValue == "ND")
            {
                var realRows = Mixed(); realRows.Where(r => r.Scope == "유형").ToList().ForEach(r => r.OuterMaterial = Missing());
                check(Plan(realRows, actual).Edits.Count(e => e.Field == "재료명" && e.Value == "ND") == 2, "전달할 실제 룰셋의 인스턴스 ND 적용");
            }
            var snapshotPath = Environment.GetEnvironmentVariable("SUNNY_KAC_SNAPSHOT_FILE");
            if (!string.IsNullOrWhiteSpace(snapshotPath))
            {
                var snapshot = JsonSerializer.Deserialize<Response>(System.IO.File.ReadAllText(snapshotPath), Protocol.Json)!.Snapshot!;
                var recorded = Plan(snapshot.Rows, actual);
                check(recorded.Edits.Any(e => e.Original.ParameterKey == KacRulePlanner.IfcTypeKey), "실제 조회 기록의 유형 IFC 누락 재현 후 수정 확인");
                check(recorded.Edits.All(e => e.Original.Scope != "인스턴스"), "기존 조회 기록의 소속 유형 ID 부재는 쓰기 차단");
                check(recorded.Notes.Any(n => n.Contains("실제 소속 유형 식별 정보")), "실제 구버전 기록의 새 조회 필요 안내");
                Console.WriteLine($"조회 기록 재평가: 유형 IFC 변경 예정 {recorded.Edits.Count(e => e.Original.ParameterKey == KacRulePlanner.IfcTypeKey)}개. RVT 쓰기 없음.");
            }
        }
    }
}
