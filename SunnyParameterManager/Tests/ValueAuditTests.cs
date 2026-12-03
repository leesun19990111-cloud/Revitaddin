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
        check(settings.Matches("Window") && settings.MatchKind("Window") == "문자열 일부" &&
              settings.MatchKind(" ND ") == "값 전체" && settings.MatchKind("KAC-ND-ND") == "구분된 값" &&
              !settings.Matches("공란"), "ND 검토는 전체·구분·단어 속 대소문자 일치를 읽기");
        check(QueryPlan.FromRules(rule).ValueAudit == settings && QueryPlan.FromRules(rule).Names.Count == 0,
            "ND 검토는 기존 매개변수 스냅샷을 만들지 않는 전용 조회");
        reject(() => RulePlanner.Parse(json.Replace("\"Version\":15", "\"Version\":14")), "다른 버전의 ND 검토 요청 거부");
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
                snapshot.Links = [new(Base("주차동"), "주차동.rvt"), new(Base("주차동"), "주차동.rvt"),
                    new(Base("별관"), "별관.rvt")];
                snapshot.Hits = [
                    new("element:1", "유형", "벽", "ND 벽", "1", "name", "유형명", "ND 벽", "구분된 값", "3개 배치"),
                    new("element:1", "유형", "벽", "ND 벽", "1", "id:2", "제작정보", "=ND", "구분된 값", "3개 배치"),
                    new("element:2", "재료", "재료", "KAC-ND", "2", "name", "재료명", "KAC-ND𐐀", "구분된 값", "")];
            }
            else snapshot.Links = [new(Base("여객 터미널'A"), "여객 터미널'A.rvt")];
            return Task.FromResult(new Response { Success = true, Snapshot = new() { CanonicalPath = path, ValueAudit = snapshot } });
        };
        var models = ValueAuditBatch.Run([Base("여객 터미널'A")], read, (_, _) => { }, () => false,
            _ => Task.FromResult(false)).GetAwaiter().GetResult();
        var first = models.Single(m => m.Selected);
        check(requests.Count == 3 && requests.Distinct().Count() == 3 && models.Count == 3,
            "여러 번 연결된 링크·순환 링크에서 각 RVT 한 번 조회");
        check(first.ObjectCount == 2 && first.HitCount == 3 && models.Single(m => m.Name == "주차동.rvt").HitCount == 0 &&
            models.Single(m => m.Name == "별관.rvt").HitCount == null, "객체의 여러 발견·실제 0건·조회 실패 구분");
        var stopped = ValueAuditBatch.Run([Base("여객 터미널'A")], _ => throw new Exception("조회하면 안 됨"),
            (_, _) => { }, () => true, _ => Task.FromResult(false)).GetAwaiter().GetResult();
        check(stopped.Single().Status == "미조회", "중지한 모델은 미조회로 집계");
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
                Cell(summary,"B2").Value == "2" && Cell(summary,"C2").Value == "3", "실제 XLSX 첫 시트의 요청된 4개 열과 숫자 집계");
            var tabs = Xml("xl/workbook.xml").Descendants(x + "sheet").Select(e => (string)e.Attribute("name")!).ToList();
            check(tabs.Count == 5 && tabs[0] == "모델 요약" && tabs[^1] == "조회 상태" &&
                summary.Descendants(x + "hyperlink").Select(e => (string?)e.Attribute("location")).SequenceEqual(
                    tabs.Skip(1).Take(3).Select(s => "'" + s.Replace("'", "''") + "'!A1")),
                "조회 실패·0건 포함 모델명 셀이 올바른 내부 시트로 이동");
            var detail = Xml("xl/worksheets/sheet2.xml");
            check((string?)detail.Descendants(x + "hyperlink").Single().Attribute("location") == "'모델 요약'!A1" &&
                (string?)Cell(detail,"F5").Attribute("t") == "inlineStr" && Cell(detail,"F5").Value == "=ND" &&
                Cell(detail,"F6").Value == "KAC-ND𐐀" && (string?)Cell(detail,"F5").Attribute("s") == "7",
                "상세의 요약 복귀 링크, 원본 문자와 강조 셀 보존");
            var export = Environment.GetEnvironmentVariable("SUNNY_VALUE_AUDIT_TEST_BOOK");
            if (!string.IsNullOrWhiteSpace(export)) File.Copy(path, export, false);
        }
        finally { Directory.Delete(tmp, true); }
    }
}
