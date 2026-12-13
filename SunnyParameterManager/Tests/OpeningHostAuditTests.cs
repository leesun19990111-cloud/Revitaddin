using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using SunnyParameterManager.Core;
using SunnyParameterManager.Desktop;

internal static class OpeningHostAuditTests
{
    internal static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        const string json = """{"Version":17,"Name":"호스트 점검","OpeningHostAudit":true}""";
        var rule = RulePlanner.Parse(json);
        var query = QueryPlan.FromRules(rule);
        check(query.IncludeOpeningHostAudit && query.Scopes.Count == 0 && query.Names.Count == 0,
            "호스트 점검은 매개변수를 전량 조회하지 않는 읽기 전용 요청");
        reject(() => RulePlanner.Plan(rule, [], [], false), "호스트 점검에서 수정 계획 생성 차단");
        reject(() => QueryPlan.RequireCoverage([new ModelSnapshot()], rule), "이전 일반 조회 결과의 호스트 점검 재사용 차단");
        reject(() => new QueryPlan { IncludeOpeningHostAudit = true, IncludeDefinitions = true }.Validate(), "호스트 점검과 다른 조회 혼합 차단");
        OpeningHostElement Door(string id, string uniqueId) =>
            new(id, uniqueId, "문", "시험문", "KAC-A-DR1100_문", "D-14", "지상2층", "", "", "OneLevelBasedHosted");
        var door = Door("10", "same-element");
        var missing = Door("11", "missing-element") with { HostId = "123", HostType = "KAC-S-WA1100_벽" };
        var models = new List<OpeningHostModel>
        {
            new("시험동-A", new() { Warnings = [new(door, "절단 경고 본문")], WithoutHost = [door], InstanceIds = [door.UniqueId] }),
            new("시험동-SA", new() { OnStructuralWall = [door, missing] }),
            new("다른동-A", null, "조회 실패")
        };
        var reports = OpeningHostAudit.Review(models);
        check(reports.Count == 2 && reports[0].Compared && reports[0].Missing.Single() == missing && reports[1].Model.Data == null,
            "A와 유일한 SA를 파일명으로 연결해 고유 ID로 대조하고 조회 실패는 0건과 구분");
        var ambiguous = OpeningHostAudit.Review([.. models, models[1]])[0];
        check(!ambiguous.Compared && ambiguous.Warnings.Count == 1 && ambiguous.Missing.Count == 0, "동명 SA 복수 선택 시 원본을 추측하지 않음");

        var folder = Path.Combine(Path.GetTempPath(), "SunnyOpeningHost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "호스트.sunnyrules.json");
        File.WriteAllText(path, json);
        var first = OpeningHostWorkbook.Save(path, reports);
        var original = File.ReadAllBytes(first);
        var second = OpeningHostWorkbook.Save(path, reports);
        check(first != second && File.ReadAllBytes(first).SequenceEqual(original), "호스트 점검 보고서를 두 번 만들어도 이전 파일 보존");
        using var zip = ZipFile.OpenRead(second);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var details = XDocument.Load(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        var cells = details.Descendants(ns + "t").Select(t => t.Value).ToList();
        check(details.Descendants(ns + "row").Count() == 3 && cells.Contains("절단 경고 + 호스트 참조 없음") &&
            cells.Contains("SA에만 있는 후보") && cells.Contains("KAC-S-WA1100_벽"),
            "모델 시트에 중복 없는 현황 행과 원본 확인 후보 행을 구분");
        var summary = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        check(summary.Descendants(ns + "t").Any(t => t.Value == "조회 실패") &&
            zip.GetEntry("xl/worksheets/sheet3.xml") != null, "요약에 조회 실패를 표시하고 모델별 시트를 생성");
    }
}
