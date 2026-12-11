using SunnyParameterManager.Core;
using SunnyParameterManager.Desktop;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

internal static class ValueAuditTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        const string json = """{"Version":15,"Name":"ND 값 검토","ValueAudit":{"SearchText":"ND","IgnoreCase":true,"IncludeLinks":true}}""";
        var rule = RulePlanner.Parse(json);
        var settings = rule.ValueAudit!;
        check(settings.UsesPlacedModelScope && new ValueAuditProfile { SearchText = "nd" }.UsesPlacedModelScope &&
            !new ValueAuditProfile { SearchText = "Window" }.UsesPlacedModelScope,
            "기존 ND 룰셋만 배치 요소 범위를 자동으로 사용");
        check(NdAuditFields.Scope(@"A:\모델\CJU-1A001-1-신관제탑-SP.rvt") == NdAuditScope.Rooms &&
            new[] { "모델-SA(확충).rvt", "모델_A.rvt", "모델-S.rvt", "모델-EX_P95_LTY.rvt" }
                .All(p => NdAuditFields.Scope(p) == NdAuditScope.ModelTypes) &&
            NdAuditFields.Scope("중간검토-ARC.rvt") == NdAuditScope.Unsupported,
            "실제 중앙파일명의 SP·SA·A·S·EX 구분과 미지원 파일 구분");
        check(NdAuditFields.Field(NdAuditScope.Rooms, "기존실번호") == "기존 실번호" &&
            NdAuditFields.Field(NdAuditScope.Rooms, "점유") == "점유" &&
            NdAuditFields.Field(NdAuditScope.Rooms, "조치 주체") == null &&
            NdAuditFields.Field(NdAuditScope.ModelTypes, "조치 주체") == "조치 주체" &&
            NdAuditFields.Field(NdAuditScope.ModelTypes, "조치 일자 및 내용") == "조치 일자 및 내용" &&
            NdAuditFields.Field(NdAuditScope.ModelTypes, "실명") == null &&
            new ValueAuditModel { Data = new() { NdScope = NdAuditScope.Unsupported } } is { Status: "대상 제외", HitCount: null },
            "SP와 건축·구조·외장 허용 항목, 대상 제외와 0건 구분");
        check(new[] { "standard", "foundatio", "IfcWindow", "IfcWindw", "landscape", "wind", "damand factor",
              "Demand factor", "Send", "STANDARD", "ND01", "창호ND", "ND𐐀", "ND\u0301" }.All(value => !settings.Matches(value)),
              "ND 검토는 단어와 숫자 코드 내부의 ND를 제외");
        check(new[] { " ND ", "nd", "KAC-ND-도료", "KAC_A_ND", "Standard / ND", "(ND)", "[ND], ND" }.All(settings.Matches) &&
              settings.MatchKind(" ND ") == "값 전체" && settings.MatchKind("KAC-ND-ND") == "구분된 값",
              "ND 검토는 독립 값과 하이픈·밑줄·공백·괄호로 나뉜 코드만 포함");
        check(new ValueAuditProfile { SearchText = "WIN" }.Matches("Window") &&
              !new ValueAuditProfile { SearchText = "ND", IgnoreCase = false }.Matches("nd"),
              "다른 검색어의 포함 검색과 기존 대소문자 설정 유지");
        check(QueryPlan.FromRules(rule).ValueAudit == settings && QueryPlan.FromRules(rule).Names.Count == 0,
            "ND 검토는 기존 매개변수 스냅샷을 만들지 않는 전용 조회");
        reject(() => RulePlanner.Parse(json.Replace("\"Version\":15", "\"Version\":14")), "다른 버전의 ND 검토 요청 거부");
        var custom = RulePlanner.Parse("""{"Version":15,"Name":"지정 검토","ValueAudit":{"RoomFields":["비고"],"ModelFields":[]}}""");
        check(QueryPlan.FromRules(custom).ValueAudit!.RoomFields!.SequenceEqual(["비고"]) &&
            NdAuditFields.FieldsFor(NdAuditScope.ModelTypes, custom.ValueAudit).Count == 0, "ND 검토의 조회 요청이 모델별 선택 목록을 보존");
        reject(() => RulePlanner.Parse("""{"Version":15,"Name":"중복","ValueAudit":{"ModelFields":["ABC","abc"]}}"""), "ND 검토는 대소문자만 다른 중복 항목 거부");
        reject(() => RulePlanner.Parse("""{"Version":15,"Name":"다른 검색","ValueAudit":{"SearchText":"ABC","RoomFields":["비고"]}}"""), "ND 전용 범위의 오사용 거부");
        reject(() => RulePlanner.Parse(json.Replace("\"ValueAudit\":", "\"Cleanup\":true,\"ValueAudit\":")), "ND 검토와 쓰기 룰셋 혼합 금지");
        reject(() => RulePlanner.Plan(rule, [], [], false), "ND 검토에서 편집 계획 실행 금지");
        reject(() => new QueryPlan { ValueAudit = settings, Names = ["실명"] }.Validate(), "ND 요청과 일반 매개변수 조회 혼합 금지");

        string Base(string s) => Path.Combine(Path.GetTempPath(), "value-audit-fixture", s + ".rvt");
        var requests = new List<string>();
        var read = (string path) =>
        {
            requests.Add(path);
            if (path == Base("별관")) return Task.FromResult(new Response { Message = "경로 접근 불가" });
            var snapshot = new ValueAuditSnapshot();
            if (path == Base("여객 터미널'A"))
            {
                snapshot.CoverageNotes = ["일람표 자유 입력 셀은 이 조회 범위 밖입니다."];
                snapshot.Links = [new(Base("주차동"), "주차동.rvt"), new(Base("주차동"), "주차동.rvt"),
                    new(Base("별관"), "별관.rvt")];
                snapshot.Hits = [
                    new("element:3", "작업 평면", "카테고리 미제공", "KAC-A-WA8710_ND-T30", "3", "name", "이름",
                        "KAC-A-WA8710_ND-T30", "구분된 값", "", "스케치나 모델 요소를 그리는 기준 평면입니다. · 방향 수직 · 벽 (ID 4)"),
                    new("element:2", "재료", "재료", "KAC-ND", "2", "name", "재료명", "KAC-ND-𐐀", "구분된 값", ""),
                    new("element:1", "유형", "벽", "ND 벽", "1", "id:2", "제작정보", "=ND", "구분된 값", "3개 배치"),
                    new("element:1", "유형", "벽", "ND 벽", "1", "name", "유형명", "ND 벽", "구분된 값", "3개 배치")];
            }
            else snapshot.Links = [new(Base("여객 터미널'A"), "여객 터미널'A.rvt")];
            return Task.FromResult(new Response { Success = true, Snapshot = new() { CanonicalPath = path, ValueAudit = snapshot } });
        };
        var models = ValueAuditBatch.Run([Base("여객 터미널'A")], read, (_, _) => { }, () => false,
            _ => Task.FromResult(false)).GetAwaiter().GetResult();
        var first = models.Single(m => m.Selected);
        check(requests.Count == 3 && requests.Distinct().Count() == 3 && models.Count == 3,
            "여러 번 연결된 링크·순환 링크에서 각 RVT 한 번 조회");
        check(first.ObjectCount == 3 && first.HitCount == 4 && models.Single(m => m.Name == "주차동.rvt").HitCount == 0 &&
            models.Single(m => m.Name == "별관.rvt").HitCount == null, "객체의 여러 발견·실제 0건·조회 실패 구분");
        var stopped = ValueAuditBatch.Run([Base("여객 터미널'A")], _ => throw new Exception("조회하면 안 됨"),
            (_, _) => { }, () => true, _ => Task.FromResult(false)).GetAwaiter().GetResult();
        check(stopped.Single().Status == "미조회", "중지한 모델은 미조회로 집계");
        int restarted = 0, crashed = 0;
        var afterCrash = ValueAuditBatch.Run([Base("강제종료"), Base("다음")],
            path => path == Base("강제종료")
                ? Task.FromResult(new Response { RequiresAttention = true, CanRestartForRead = true, Message = "일람표 읽기 중 종료" })
                : Task.FromResult(new Response { Success = true, Snapshot = new() { CanonicalPath = path, ValueAudit = new() } }),
            (_, model) => { if (model.Status == "조회 불가") crashed++; }, () => false,
            _ => { restarted++; return Task.FromResult(true); }).GetAwaiter().GetResult();
        check(restarted == 1 && crashed == 1 && afterCrash[0].HitCount == null && afterCrash[1].HitCount == 0,
            "강제종료 모델의 0건 오인·자동 재시도 방지, 승인 연결 후 다음 모델만 조회");
        var aliasModels = ValueAuditBatch.Run([Base("로컬"), Base("중앙")],
            path => Task.FromResult(new Response { Success = true, Snapshot = new() { CentralPath = Base("중앙"),
                CanonicalPath = Base("중앙"), ValueAudit = new() } }), (_, _) => { }, () => false,
            _ => Task.FromResult(false)).GetAwaiter().GetResult();
        check(aliasModels.Single().Name == "중앙.rvt", "선택한 로컬과 중앙은 실제 중앙 한 행으로 합침");

        var tmp = Path.Combine(Path.GetTempPath(), "sunny-value-audit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var path = ValueAuditWorkbook.Save(Path.Combine(tmp, "ND 값 검토.xlsx"), models);
            var original = File.ReadAllBytes(path);
            var second = ValueAuditWorkbook.Save(path, models);
            check(Path.GetFileNameWithoutExtension(second).EndsWith("_2") && original.SequenceEqual(File.ReadAllBytes(path)),
                "재실행 엑셀은 새 이름으로 저장하고 기존 파일 보존");
            using var zip = ZipFile.OpenRead(path);
            XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XDocument Xml(string part) { using var stream = zip.GetEntry(part)!.Open(); return XDocument.Load(stream); }
            XElement Cell(XDocument sheet, string address) => sheet.Descendants(x + "c").Single(c => (string?)c.Attribute("r") == address);
            var summary = Xml("xl/worksheets/sheet1.xml");
            check(summary.Descendants(x + "row").First().Elements().Select(e => e.Value).SequenceEqual(["중앙모델명", "객체 수", "발견 건수", "조회 상태"]) &&
                Cell(summary,"B2").Value == "3" && Cell(summary,"C2").Value == "4", "실제 XLSX 첫 시트의 요청된 4개 열과 숫자 집계");
            var tabs = Xml("xl/workbook.xml").Descendants(x + "sheet").Select(e => (string)e.Attribute("name")!).ToList();
            check(tabs.Count == 5 && tabs[0] == "모델 요약" && tabs[^1] == "조회 상태" &&
                summary.Descendants(x + "hyperlink").Select(e => (string?)e.Attribute("location")).SequenceEqual(
                    tabs.Skip(1).Take(3).Select(s => "'" + s.Replace("'", "''") + "'!A1")),
                "조회 실패·0건 포함 모델명 셀이 올바른 내부 시트로 이동");
            var detail = Xml("xl/worksheets/sheet2.xml");
            check((string?)detail.Descendants(x + "hyperlink").Single().Attribute("location") == "'모델 요약'!A1" &&
                (string?)Cell(detail,"F5").Attribute("t") == "inlineStr" && Cell(detail,"F5").Value == "=ND" &&
                Cell(detail,"F6").Value == "KAC-ND-𐐀" && (string?)Cell(detail,"F5").Attribute("s") == "7",
                "상세의 요약 복귀 링크, 원본 문자와 강조 셀 보존");
            check(Cell(detail, "B4").Value == "벽" && Cell(detail, "B5").Value == "벽" &&
                Cell(detail, "B6").Value == "재료" && Cell(detail, "B7").Value == "카테고리 미제공" &&
                Cell(detail, "E4").Value == "유형명" && Cell(detail, "E5").Value == "제작정보",
                "모델 상세에서 카테고리를 먼저 묶고 각 카테고리 안에서 발견 항목을 정렬");
            check(Cell(detail, "J3").Value == "대상 설명" && Cell(detail, "J7").Value.Contains("방향 수직") &&
                (string?)Cell(detail, "J7").Attribute("s") == "8" && (string?)detail.Root!.Element(x + "autoFilter")?.Attribute("ref") == "A3:J7",
                "작업 평면 설명 열의 줄바꿈과 필터 적용 범위");
            var status = Xml("xl/worksheets/sheet5.xml");
            check(status.Descendants(x + "row").Any(row => row.Value.Contains("검사 범위") && row.Value.Contains("일람표 자유 입력 셀")),
                "조회 완료 상태와 별도로 의도적으로 제한한 일람표 검사 범위 기록");
            var export = Environment.GetEnvironmentVariable("SUNNY_VALUE_AUDIT_TEST_BOOK");
            if (!string.IsNullOrWhiteSpace(export)) File.Copy(path, export, false);

            var building = new ValueAuditModel
            {
                Name = "테스트-SA.rvt", Data = new()
                {
                    NdScope = NdAuditScope.ModelTypes,
                    Hits = [new("element:1", "인스턴스", "벽", "벽 유형", "1", "action", "조치 주체", "ND", "값 전체", "")
                        { PlacementCount = 3 }]
                }
            };
            using var scopedZip = ZipFile.OpenRead(ValueAuditWorkbook.Save(Path.Combine(tmp, "모델별 검토.xlsx"), [building]));
            using var entry = scopedZip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            var scoped = XDocument.Load(entry);
            check(Cell(scoped, "K3").Value == "개수" && Cell(scoped, "K4").Value == "3" &&
                (string?)Cell(scoped, "K4").Attribute("t") == "n", "건축·구조·외장 ND 보고서에 유형 배치 수를 숫자로 기록");
        }
        finally { Directory.Delete(tmp, true); }
    }
}
