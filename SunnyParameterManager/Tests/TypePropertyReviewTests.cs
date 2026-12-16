using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using SunnyParameterManager.Core;
using SunnyParameterManager.Desktop;

internal static class TypePropertyReviewTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        CheckInputStandards(check);
        const string definition = """
            {"Version":14,"Name":"유형속성검토","Rules":[],"TypePropertyReview":{
            "Classification":[{"Code":"CL1210","Kbims":"E22","Procurement":"AEA110"},{"Code":"WA1110","Kbims":"E2","Procurement":""}],
            "Ifc":[{"Prefix":"CL","Value":"IfcColumn"},{"Prefix":"WA","Value":"IfcWall"}],
            "Buildings":[{"Airport":"MWX","Name":"여객터미널 (국제/국내)","Number":"15","ManagementCode":"MWX1D001","Ownership":"1","SourceRow":208},
            {"Airport":"PUS","Name":"망루초소","Number":"19","ManagementCode":"PUS1B001","Ownership":"","SourceRow":36}],
            "Sources":["대역"]}}
            """;
        var rules = RulePlanner.Parse(definition);
        var query = QueryPlan.FromRules(rules);
        check(query.IncludeTypePropertyReview && query.Names.Count == 10, "유형속성검토 10항목 전용 조회");
        reject(() => QueryPlan.RequireCoverage([new ModelSnapshot()], rules), "전용 조회값 없는 캐시 재조회 요구");
        reject(() => QueryPlan.RequireCoverage([new ModelSnapshot { Query = query, TypePropertyReview = new() }], rules),
            "유형명 범위가 좁았던 이전 조회 결과를 새 검토에 사용하지 않음");
        reject(() => RulePlanner.Plan(rules, [], [], false), "유형속성검토는 저장 가능한 변경을 만들지 않음");
        reject(() => RulePlanner.Parse(definition.Replace("\"Rules\":[]", "\"Rules\":[],\"Cleanup\":true")), "쓰기 모드와 검토 룰셋 혼합 차단");

        var model = new ModelSnapshot
        {
            Path = @"C:\local\개인 로컬.rvt", CentralPath = @"\\server\projects\MWX-15여객터미널-SA.rvt", Title = "여객터미널",
            Query = query, TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion, ProjectValues = new() { ["공항코드"] = new("MWX"), ["건축물번호"] = new("1D001-1") } }
        };
        var column = new TypePropertyEntry
        {
            Name = "KAC-S-CL1210", ElementId = "12", InstanceCount = 2,
            TypeValues = new()
            {
                ["다음으로 IFC로 내보내기"] = new("IfcColumn"),
                ["제작정보"] = new("KAC-v1.0"), ["KBIMS-부위코드"] = new("E22"), ["조달청표준공사코드"] = new("AEA110")
            },
            InstanceValues = new()
            {
                ["작업세트"] = [new("02_구조"), new("01_건축")],
                ["층"] = [new("PIT층"), new("지하2층"), new("GL+6000_지상2층")],
                ["IsExternal"] = [new("아니요")], ["재료명"] = [new("ND"), new("")]
            }
        };
        model.TypePropertyReview.Types.Add(column);
        model.TypePropertyReview.Types.Add(new TypePropertyEntry
        {
            Name = "KAC-A-WA1110", ElementId = "13", InstanceCount = 1,
            InstanceValues = new() { ["작업세트"] = [new("01_건축")] }
        });
        var unplaced = new TypePropertyEntry { Name = "KAC-A-WA1111", ElementId = "14" };
        model.TypePropertyReview.Types.Add(unplaced);
        model.TypePropertyReview.Types.Add(new TypePropertyEntry
        {
            Name = "기본 벽", ElementId = "15", InstanceCount = 1,
            InstanceValues = new() { ["작업세트"] = [new("01_건축")] }
        });
        var audit = new TypePropertyReview(rules.TypePropertyReview!);
        var rows = audit.Inspect(model).ToList();
        check(rows.Select(row => row.Type.ElementId).SequenceEqual(new[] { "13", "12", "15" }) && rows[0].Cells[1].Issue == "", "미배치 유형을 제외하고 배치 유형만 점검");
        check(rows[2].NameIssue.Length != 0 && rows[2].Cells[1].Value == "01_건축" &&
            rows[2].Cells.All(cell => cell.Issue.Length == 0), "기본 유형명은 이름만 강조하고 실제 작업세트 표시");
        QueryPlan.RequireCoverage([model], rules);
        var scoped = RulePlanner.Parse(definition.Replace("\"Classification\"", "\"Settings\":{\"ExcludedKinds\":[\"Imports\",\"Balusters\",\"PointClouds\",\"DetailItems\"]},\"Classification\""));
        var scopedQuery = QueryPlan.FromRules(scoped);
        check(scopedQuery.TypeReview?.ExcludedKinds.Count == 4 && scopedQuery.Names.SequenceEqual(query.Names),
            "유형속성검토 제외 설정이 기존 10개 속성은 유지하고 조회에 전달됨");
        reject(() => QueryPlan.RequireCoverage([model], scoped), "제외 조건이 바뀐 유형 검토는 다시 조회");
        reject(() => RulePlanner.Parse(definition.Replace("\"Classification\"", "\"Settings\":{\"ExcludedKinds\":[\"Unknown\"]},\"Classification\"")),
            "지원하지 않는 유형 검토 제외 조건은 룰셋을 읽을 때 안내");
        var excludedCategories = RulePlanner.Parse(definition.Replace("\"Classification\"",
            "\"Settings\":{\"ExcludedCategories\":[\"OST_StairsRuns\",\"OST_MechanicalEquipment\"]},\"Classification\""));
        check(QueryPlan.FromRules(excludedCategories).TypeReview?.ExcludedCategories.Count == 2,
            "Revit 카테고리 식별자 제외 목록을 조회로 전달");
        reject(() => QueryPlan.RequireCoverage([model], excludedCategories), "카테고리 제외 범위가 바뀌면 다시 조회");
        reject(() => RulePlanner.Parse(definition.Replace("\"Classification\"", "\"Settings\":{\"ExcludedCategories\":[\"계단진행\"]},\"Classification\"")),
            "유형속성검토 제외 목록은 Revit 카테고리 식별자로 지정");
        (string Name, bool Valid)[] formats = [("KAC-A-WA1100_벽체", true), ("KAC-S-CL1210-기둥", true),
            ("KAC-A-WA1100", true), ("KAC-A-WA110 벽", false), ("KAC-S-CL12101", false), ("KAC-A-WA1100A", false),
            ("kac-a-wa1100", false), ("KAC-M-WA1100", false)];
        var examples = new ModelSnapshot
        {
            Path = model.Path, CentralPath = model.CentralPath,
            TypePropertyReview = new()
            {
                FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion,
                Types = formats.Select(example => new TypePropertyEntry { Name = example.Name, InstanceCount = 1 }).ToList()
            }
        };
        var inspectedFormats = audit.Inspect(examples).ToDictionary(row => row.Type.Name);
        check(formats.All(example => (inspectedFormats[example.Name].NameIssue.Length == 0) == example.Valid),
            "KAC-A/S·대문자 2자·숫자 4자리와 코드 경계의 이름 형식 점검");
        check(rows[0].Cells[8].Issue.Contains("조달청 기준값 없음"), "원본 조달청 매핑 공란은 붉은 셀에 사유 표시");
        check(rows[1].Cells.Select((c, i) => (c.Issue, i)).Where(c => c.Issue.Length > 0).Select(c => c.i).SequenceEqual(new[] { 1, 6, 9 }),
            "배치 작업세트·층 형식 오류·혼재 재료 공란만 강조");
        check(rows[0].Cells[5] == new TypePropertyCell("") && rows[1].Cells[5] == new TypePropertyCell("아니요"), "빈 IsExternal과 아니요는 값 표시만");
        column.InstanceValues["IsExternal"] = [new("예"), new("아니요"), new(Ambiguous: true)];
        var external = audit.Inspect(model).Single(row => row.Type == column).Cells[5];
        check(external.Value.Contains("예") && external.Value.Contains("아니요") && external.Issue == "", "여러 IsExternal 값과 동명 필드도 강조하지 않음");
        check(rows[1].Cells[2].Value == "MWX" && rows[1].Cells[3].Value == "1D001-1", "로컬명이 다르더라도 중앙파일명 기준 공항·건축물번호");
        model.CentralPath = @"C:\중앙\MWX-1D001-1-여객터미널 (국제국내)-SA.rvt";
        check(audit.Inspect(model).Single(row => row.Type == column).Cells[3].Issue == "", "검토도 전체 관리코드와 원본 기준을 함께 판정");
        model.CentralPath = @"C:\중앙\MWX-1D999-1-여객터미널 (국제국내)-SA.rvt";
        check(audit.Inspect(model).Single(row => row.Type == column).Cells[3].Issue.Contains("불일치"), "파일명·건물 기준 충돌을 검토에 표시");
        model.CentralPath = @"\\server\projects\MWX-15여객터미널-SA.rvt";
        column.InstanceValues["다음으로 IFC로 내보내기"] = [new("IfcWall")];
        check(audit.Inspect(model).Single(row => row.Type == column).Cells[0].Issue.Contains("IfcColumn"), "유형 IFC와 다른 배치 요소 IFC 검출");
        column.InstanceValues.Remove("다음으로 IFC로 내보내기");
        var gmpModel = new ModelSnapshot { Path = @"C:\GMP-99시범-SA.rvt", Title = "시범", TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion, ProjectValues = new() { ["공항코드"] = new("GMP") } } };
        gmpModel.TypePropertyReview.Types.Add(new TypePropertyEntry { Name = "KAC-A-WA1110", InstanceCount = 1 });
        check(audit.Inspect(gmpModel).Single().Cells[2].Issue == "" && audit.Inspect(gmpModel).Single().Cells[3].Issue.Contains("없음"),
            "배치 유형이 있는 모델은 기존 GMP 공항코드 판정과 원본에 없는 건물 검토를 유지");

        var noIssues = new ModelSnapshot
        {
            Path = @"C:\local\미작성 매개변수 검토.rvt",
            Title = "여객터미널",
            TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion, Types = [unplaced] }
        };
        ModelSnapshot[] models = [model, gmpModel, noIssues];
        var work = Path.Combine(Path.GetTempPath(), "SunnyTypeReview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var rulePath = Path.Combine(work, "유형속성검토.sunnyrules.json");
            File.WriteAllText(rulePath, definition);
            var (file, issues) = TypePropertyReviewWorkbook.Save(rulePath, models, rules.TypePropertyReview!);
            var first = File.ReadAllBytes(file);
            var (repeat, _) = TypePropertyReviewWorkbook.Save(rulePath, models, rules.TypePropertyReview!);
            check(Path.GetFileNameWithoutExtension(repeat).EndsWith("_2") && first.SequenceEqual(File.ReadAllBytes(file)) && issues > 4,
                "엑셀 다시 저장 시 새 이름 생성 및 기존 보고서 보존");
            using var zip = ZipFile.OpenRead(file);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using var bookStream = zip.GetEntry("xl/workbook.xml")!.Open();
            var names = XDocument.Load(bookStream).Descendants(ns + "sheet").Select(s => (string)s.Attribute("name")!).ToList();
            check(names.Count == 4 && names[0] == TypePropertyReviewWorkbook.SummarySheetName &&
                names[^1] == TypePropertyReviewWorkbook.SummarySheetName + " (2)", "첫 시트 요약 및 동일한 이름의 모델 시트 구분");

            Dictionary<string, XElement> ReadCells(int index)
            {
                using var sheet = zip.GetEntry($"xl/worksheets/sheet{index}.xml")!.Open();
                return XDocument.Load(sheet).Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
            }

            var summary = ReadCells(1);
            check(summary["B1"].Value == "유형명", "요약 첫 항목은 유형명 오류 수");
            int SummaryCount(char column, int row)
            {
                var cell = summary[$"{column}{row}"];
                if ((string?)cell.Attribute("t") != "n") throw new Exception("유형속성검토 집계가 숫자 셀이 아닙니다.");
                return (int)cell.Element(ns + "v")!;
            }

            string[] checkedFields = ["유형명", .. audit.Settings.Columns.Select(c => c.Name)];
            var totals = new int[checkedFields.Length];
            for (var m = 0; m < models.Length; m++)
            {
                var detailed = ReadCells(m + 2);
                var modelTotal = 0;
                for (var f = 0; f < totals.Length; f++)
                {
                    var detailColumn = f == 0 ? 'D' : (char)('F' + f);
                    int count = detailed.Count(c => c.Key[0] == detailColumn && (string?)c.Value.Attribute("s") == "5");
                    check(SummaryCount((char)('B' + f), m + 2) == count, $"모델 {m + 1}의 {checkedFields[f]} 집계가 빨간 셀 수와 일치");
                    totals[f] += count;
                    modelTotal += count;
                }
                check(SummaryCount('M', m + 2) == modelTotal, $"모델 {m + 1} 집계 합계");
            }
            check(totals.Select((total, f) => total == SummaryCount((char)('B' + f), models.Length + 2)).All(matches => matches)
                && SummaryCount('M', models.Length + 2) == issues, "매개변수별 총합과 보고서 문제 셀 합계 일치");
            check(summary["A2"].Value != summary["A4"].Value && SummaryCount('M', 4) == 0, "동명 모델 구분 및 미배치 유형만 있는 모델의 0건 표시");
            check(ReadCells(4).Keys.All(reference => reference.EndsWith('1') && reference.Length == 2), "미배치 유형만 있는 상세 시트는 머리글만 표시");
            check(SummaryCount('H', 2) == 0 && SummaryCount('H', models.Length + 2) == 0, "IsExternal의 모델별 집계와 전체 합계는 0");
            const string customJson = """
                {"Version":14,"Name":"사용자 점검","TypePropertyReview":{"Settings":{
                "TypePrefixes":[],"IncludeUnplaced":true,"TypeNamePattern":"","ShowSummary":false,
                "Columns":[{"Name":"층 확인","Parameter":"층","Scope":"인스턴스","Check":"AllowedValues","AllowedValues":["지상1층","지하2층"]},
                {"Name":"발주처","Scope":"프로젝트 정보","Check":"Required"},{"Name":"재료명","Check":"Display"}]}}}
                """;
            var custom = RulePlanner.Parse(customJson);
            var customQuery = QueryPlan.FromRules(custom);
            var relaxed = RulePlanner.Parse(customJson.Replace("지상1층", "PIT층"));
            var narrow = RulePlanner.Parse(customJson.Replace("\"TypePrefixes\":[]", "\"TypePrefixes\":[\"KAC-S-\"]"));
            check(customQuery.Covers(QueryPlan.FromRules(relaxed)) && !query.Covers(customQuery) &&
                customQuery.Covers(QueryPlan.FromRules(narrow)) && !QueryPlan.FromRules(narrow).Covers(customQuery),
                "기준값 변경은 기존 조회 이용, 새 필드·범위는 다시 조회");
            reject(() => RulePlanner.Parse(customJson.Replace("AllowedValues\",", "잘못된검사\",")), "잘못된 설정은 조회 전에 안내");
            column.InstanceValues["층"] = [new("PIT층")];
            model.TypePropertyReview.ProjectValues["발주처"] = new("발주 기관");
            var customReview = new TypePropertyReview(custom.TypePropertyReview!);
            var row = customReview.Inspect(model).Single(r => r.Type == column);
            check(row.Cells[0].Issue.Length > 0 && row.Cells[1] == new TypePropertyCell("발주 기관") &&
                row.Cells[2].Issue == "" && new TypePropertyReview(relaxed.TypePropertyReview!).Inspect(model)
                    .Single(r => r.Type == column).Cells[0].Issue == "", "같은 조회값을 변경한 룰셋으로 즉시 재판정");
            check(customReview.Inspect(model).Any(r => r.Type == unplaced && r.Cells[0].Issue.Length == 0),
                "미배치 포함 설정과 인스턴스 필드 적용 범위");
            var opts = custom.TypePropertyReview!.Settings!;
            for (var i = 1; i <= 21; i++) opts.Columns.Add(new() { Name = "추가" + i, Width = 22 });
            var (widePath, _) = TypePropertyReviewWorkbook.Save(rulePath, [model], custom.TypePropertyReview);
            using var wide = ZipFile.OpenRead(widePath);
            using var wideSheet = wide.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var wideXml = XDocument.Load(wideSheet);
            var header = wideXml.Descendants(ns + "row").First().Elements(ns + "c").ToList();
            check(wide.GetEntry("xl/worksheets/sheet2.xml") == null && header[6].Value == "층 확인" &&
                header[7].Value == "발주처" && header[26].Attribute("r")?.Value == "AA1" &&
                wideXml.Descendants(ns + "autoFilter").Single().Attribute("ref")?.Value == "A1:AE5",
                "룰셋 열 순서·요약 생략·Z 이후 열과 필터 범위");
            var cells = ReadCells(2);
            check((string?)cells["D4"].Attribute("s") == "5" && (string?)cells["D3"].Attribute("s") != "5" &&
                cells["Q4"].Value.Contains("유형명 ·") && SummaryCount('B', 2) == 1 && SummaryCount('B', 5) == 1,
                "기본 이름의 상세 셀과 점검 사유 강조 및 요약에서 한 건 집계");
            check(cells.Values.All(cell => cell.Value != unplaced.Name) && !cells.ContainsKey("D5"), "미배치 유형 행과 해당 강조 셀 모두 제외");
            check((string?)cells["H3"].Attribute("s") == "5" && (string?)cells["M3"].Attribute("s") == "5" && (string?)cells["L3"].Attribute("s") != "5" &&
                (string?)cells["K3"].Attribute("s") != "5" && cells["Q3"].Value.Contains("재료명"), "문제 셀만 빨간 스타일로 표시하고 원인을 기록");

            const string splitDefinition = """
                {"Version":14,"Name":"값 조합별 검토","TypePropertyReview":{"Settings":{
                "TypePrefixes":[],"SplitValueRows":true,"Columns":[{"Name":"IsExternal"},
                {"Name":"층","Check":"AllowedValues","AllowedValues":["지상1층","지상2층"]}]}}}
                """;
            var splitRules = RulePlanner.Parse(splitDefinition);
            var groupedType = new TypePropertyEntry
            {
                Name = "KAC-A-WA1110", InstanceCount = 3, ElementId = "18",
                TypeValues = new() { ["층"] = new("지상3층") },
                InstanceGroups = [
                    new() { Count = 2, Values = new() { ["IsExternal"] = new("아니오"), ["층"] = new("지상1층") } },
                    new() { Count = 1, Values = new() { ["IsExternal"] = new("예"), ["층"] = new("지상2층") } }]
            };
            var groupedModel = new ModelSnapshot { Title = "값 조합", Path = "PUS-SA.rvt", Query = QueryPlan.FromRules(splitRules),
                TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion, Types = [groupedType] } };
            QueryPlan.RequireCoverage([groupedModel], splitRules);
            reject(() => QueryPlan.RequireCoverage([model], splitRules), "이전 값 집계 조회는 행 분리 전에 재조회");
            var splitReport = TypePropertyReviewWorkbook.Save(rulePath, [groupedModel], splitRules.TypePropertyReview!);
            using var splitZip = ZipFile.OpenRead(splitReport.Path);
            using var detailStream = splitZip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            var detail = XDocument.Load(detailStream).Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
            check(detail["D2"].Value == detail["D3"].Value && detail["F2"].Value == "2" && detail["F3"].Value == "1" &&
                detail["G2"].Value == "아니오" && detail["H2"].Value == "지상1층" &&
                detail["G3"].Value == "예" && detail["H3"].Value == "지상2층" && detail["F4"].Value == "" &&
                detail["H4"].Value == "지상3층" && detail["I4"].Value.Contains("유형 매개변수 별도 값") &&
                (string?)detail["H4"].Attribute("s") == "5" && splitReport.IssueCount == 1,
                "엑셀에 실제 속성 조합별 배치 수와 별도의 유형값을 표시하고 강조 셀 집계");

            const string worksetDefinition = """
                {"Version":14,"Name":"작업세트 예외","TypePropertyReview":{"Settings":{"SplitValueRows":true,"Columns":[
                {"Name":"작업세트","Scope":"인스턴스","Source":"Workset","Check":"ContainsByTypePrefix",
                "ValuesByTypePrefix":{"KAC-A-":"건축","KAC-S-":"구조"},"AlwaysAllowedValues":["00_외장"]}]}}}
                """;
            var worksetRule = RulePlanner.Parse(worksetDefinition);
            reject(() => RulePlanner.Parse(worksetDefinition.Replace("[\"00_외장\"]", "[\"00_외장\",\"00_외장\"]")),
                "같은 작업세트 예외를 중복 등록하면 안내");
            var worksetExamples = new ModelSnapshot
            {
                Title = "작업세트 검토", Path = "PUS-SA.rvt", Query = QueryPlan.FromRules(worksetRule),
                TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion }
            };
            foreach (var (type, correct, wrong) in new[] { ("KAC-A-WA1110", "01_건축", "02_구조"), ("KAC-S-CL1210", "02_구조", "01_건축") })
                worksetExamples.TypePropertyReview.Types.Add(new()
                {
                    Name = type, InstanceCount = 5, InstanceGroups = new[] { "00_외장", correct, wrong, "00_외장_임시", "" }
                        .Select(value => new TypePropertyInstanceGroup { Count = 1, Values = new() { ["작업세트"] = new(value) } }).ToList()
                });
            var worksetRows = new TypePropertyReview(worksetRule.TypePropertyReview!).Inspect(worksetExamples).ToArray();
            check(worksetRows.Where(row => row.Cells[0].Value == "00_외장").Count(row => row.Cells[0].Issue == "") == 2 &&
                worksetRows.Count(row => row.Cells[0].Issue.Length > 0) == 6 &&
                worksetRows.Where(row => row.Cells[0].Value == "00_외장_임시").All(row => row.Cells[0].Issue.Length > 0) &&
                TypePropertyReviewWorkbook.Save(rulePath, [worksetExamples], worksetRule.TypePropertyReview!).IssueCount == 6,
                "00_외장은 건축·구조 모두 정확히 일치할 때만 통과하고 요약 집계에서도 제외");
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static void CheckInputStandards(Action<bool, string> check)
    {
        const string reference = """
            "Classification":[
              {"Code":"WA2314","Kbims":"E24A"},
              {"Code":"WA2300","Procurement":"ALB"},
              {"Code":"WA2400","Kbims":"E24B","Procurement":"ALC"}
            ],
            "BuildingNumberFromFileName":true,"UseParentClassification":true,
            "UseNearestClassification":true,"MissingClassificationValue":"ND"
            """;
        var editRules = RulePlanner.Parse("""
            {"Version":2,"Name":"입력 기준","Kac":{"ManufacturerInfo":"KAC-v1.0","Company":"ND",
            "MaterialPolicy":"외측-상단-천장하단-단일재료","UnresolvedPolicy":"기존값유지-확인필요",
            "SelectedFields":["KBIMS-부위코드","조달청표준공사코드"],
            """ + reference + "}}");
        var reviewRules = RulePlanner.Parse("""
            {"Version":14,"Name":"검토 기준","TypePropertyReview":{"Settings":{"Columns":[
              {"Name":"건축물번호","Scope":"프로젝트 정보","Check":"BuildingNumber"},
              {"Name":"KBIMS-부위코드","Scope":"유형","Check":"KbimsMapping"},
              {"Name":"조달청표준공사코드","Scope":"유형","Check":"ProcurementMapping"}
            ]},
            """ + reference + "}}");
        const string central = @"C:\중앙\CJU-1A002-1-구관제탑-SA.rvt";
        const string local = @"C:\로컬\구관제탑_사용자.rvt";
        ParameterRow Input(string field, string owner, string scope, string typeName = "") => new()
        {
            ModelPath = local, ProjectCentralPath = central, ModelTitle = "구관제탑", Scope = scope,
            Name = field, ParameterKey = "param:" + field, OwnerId = owner, TypeName = typeName,
            DataType = "autodesk.spec:spec.string-2.0.0", Storage = "String", Editor = "텍스트"
        };
        var parameters = new List<ParameterRow> { Input("건축물번호", "project", "프로젝트 정보") };
        var model = new ModelSnapshot { Path = local, CentralPath = central, TypePropertyReview = new() { FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion } };
        foreach (var code in new[] { "WA2314", "WA2411", "WA8000", "SI9990" })
        {
            var name = "KAC-A-" + code;
            parameters.Add(Input("KBIMS-부위코드", code, "유형", name));
            parameters.Add(Input("조달청표준공사코드", code, "유형", name));
            model.TypePropertyReview.Types.Add(new() { ElementId = code, Name = name, InstanceCount = 1 });
        }
        var applied = RulePlanner.Plan(editRules, parameters, [], false);
        model.TypePropertyReview.ProjectValues["건축물번호"] = new(applied.Edits.Single(edit => edit.Field == "건축물번호").Value);
        foreach (var type in model.TypePropertyReview.Types)
            foreach (var edit in applied.Edits.Where(edit => edit.Original.OwnerId == type.ElementId))
                type.TypeValues[edit.Field] = new(edit.Value);
        var audit = new TypePropertyReview(reviewRules.TypePropertyReview!);
        var rows = audit.Inspect(model).ToDictionary(row => row.Type.ElementId);
        check(applied.Edits.Count == 9 && rows.Values.All(row => row.Cells.All(cell => cell.Issue.Length == 0)) &&
            rows["WA2314"].Cells[1].Value == "E24A" && rows["WA2314"].Cells[2].Value == "ALB" &&
            rows["WA2411"].Cells[1].Value == "E24B" && rows["WA8000"].Cells[2].Value == "ALC" &&
            rows["SI9990"].Cells[1].Value == "ND" && rows["SI9990"].Cells[2].Value == "ND",
            "입력값과 검토 기준 일치 · 정확 코드·상위 분류·최근접·ND 및 중앙파일명");
        model.TypePropertyReview.ProjectValues["건축물번호"] = new("1A001-1");
        var mismatchedBuilding = audit.Inspect(model).First().Cells[0].Issue;
        model.TypePropertyReview.Types[0].TypeValues["조달청표준공사코드"] = new("ALC");
        check(mismatchedBuilding.Contains("1A002-1") && audit.Inspect(model).First(row => row.Type.ElementId == "WA2314").Cells[2].Issue.Contains("ALB"),
            "프로젝트 번호와 공사코드의 다른 기존 값은 입력 룰셋 기준으로 오류 표시");
    }
}
