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
        Split(check, reject, path);
    }

    private static void Split(Action<bool, string> check, Action<Action, string> reject, string path)
    {
        const string json = """{"Version":17,"Name":"분리 모델 점검","OpeningHostAudit":true,"OpeningSplit":{"ToleranceMm":50}}""";
        var rule = RulePlanner.Parse(json);
        var settings = rule.OpeningSplit!;
        var old = QueryPlan.FromRules(new() { Name = "이전", Version = 17, OpeningHostAudit = true });
        var now = QueryPlan.FromRules(rule);
        check(!old.Covers(now) && !now.Covers(old) && now.Covers(QueryPlan.FromRules(RulePlanner.Parse(json))),
            "기존 호스트 전용 조회를 분리 모델 형상 조회로 재사용하지 않음");
        reject(() => RulePlanner.Parse(json.Replace("50", "0")), "형상 대조 허용차 범위 확인");
        check(OpeningHostAudit.ModelName("CJU-시험동-EX").Role == "EX" && OpeningHostAudit.ModelName("CJU-시험동-S").Role == "S",
            "외장·구조 역할을 인식");

        var window = new OpeningHostElement("10", "window", "창", "시험 창", "KAC-A-WD1100_창", "W1", "1F",
            "", "", Workset: "00_외장");
        var current = new OpeningFootprint(window, "Window", false, new(10, 0, 5), new(1, 0, 0), 4, 4, "시험 개구부");
        var original = current with { HasHost = true, Element = window with { HostId = "20", HostUniqueId = "wall" } };
        var aperture = Wall(0, 8, 12, 20);
        var closed = aperture with { Faces = Surface(0, 20) };
        var partial = aperture with { Faces = Surface(0, 10) };
        var models = new List<OpeningHostModel>
        {
            new("CJU-시험동-A", new() { HasSplitData = true }),
            new("CJU-시험동-EX", new() { HasSplitData = true, Footprints = [current] }),
            new("CJU-시험동-S", new() { HasSplitData = true, StructuralWalls = [closed] }),
            new("CJU-시험동-SA", new() { HasSplitData = true, Footprints = [original], StructuralWalls = [aperture] })
        };
        var ex = OpeningSplitAudit.Review(models, settings).Single(r => r.Model.Name.EndsWith("-EX"));
        check(ex.Findings.Any(f => f.Status == "호스트·절단 확인") &&
            ex.Findings.Any(f => f.Status == "구조벽 개구부 누락 의심" && f.StructureWallId == "20" && f.Blocked == 25),
            "SA에서 삽입된 EX 창의 호스트 유실과 S 전체 막힘을 별도로 보고");
        models[2].Data!.StructuralWalls = [partial];
        ex = OpeningSplitAudit.Review(models, settings).Single(r => r.Model.Name.EndsWith("-EX"));
        check(ex.Findings.Any(f => f.Status == "개구부 부분 막힘 의심" && f.Blocked is > 0 and < 25),
            "일부만 막힌 개구부의 검사점과 구조벽을 보고");
        models[2].Data!.StructuralWalls = [aperture];
        ex = OpeningSplitAudit.Review(models, settings).Single(r => r.Model.Name.EndsWith("-EX"));
        check(ex.Probed == 1 && ex.Findings.All(f => f.Blocked == null), "이미 뚫린 구조벽은 오류로 보고하지 않음");
        var unhostedCurtain = current with { Kind = "CurtainWall" };
        models[1].Data!.Footprints = [unhostedCurtain];
        ex = OpeningSplitAudit.Review(models.Take(3).ToList(), settings).Single(r => r.Model.Name.EndsWith("-EX"));
        check(ex.Findings.Count == 0 && ex.SourceStatus.Contains("미등록"), "SA 근거 없는 독립 커튼월에 호스트 유실 오류를 부여하지 않음");
        models[1].Data!.Footprints = [];
        ex = OpeningSplitAudit.Review(models, settings).Single(r => r.Model.Name.EndsWith("-EX"));
        check(ex.Findings.Any(f => f.Status == "SA에만 있는 후보"), "분리 과정에서 사라진 SA 외장 요소를 EX에서 확인");
        var output = OpeningHostWorkbook.SaveSplit(path, [ex]);
        using var zip = ZipFile.OpenRead(output);
        check(zip.GetEntry("xl/worksheets/sheet2.xml") != null, "분리 모델 검토 엑셀에 모델별 상세 시트 작성");

        static OpeningWallSolid Wall(params double[] endpoints)
        {
            var geometry = endpoints.Chunk(2).SelectMany(ends => Surface(ends[0], ends[1])).ToArray();
            return new("20", "wall", "구조벽", "02_구조", new(0, 0, 0), new(20, 0, 0), 1, 0, 10, geometry);
        }
        static double[] Surface(double start, double end) =>
            [ start, 0.5, 0, end, 0.5, 0, end, 0.5, 10,
              start, 0.5, 0, end, 0.5, 10, start, 0.5, 10 ];
    }
}
