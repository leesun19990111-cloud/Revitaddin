using SunnyParameterManager.Core;
using SunnyParameterManager.Desktop;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

internal static class RoomFinishTests
{
    public static void Run(Action<bool, string> check)
    {
        const string model = @"C:\models\MWX-1D001-1-여객터미널-SP.rvt";
        const string other = @"C:\models\PUS-1D001-1-국제선여객터미널-SP.rvt";
        var rule = new RuleSet
        {
            Version = 11, Name = "룸공간정보_통합룰셋",
            RoomUse = new()
            {
                Source = "fixture", SourceSha256 = new('A', 64), SpaceSource = "fixture",
                SpaceSourceSha256 = new('B', 64), SpaceClassification = true, ProcedureVersion = 3,
                Terms = [new() { Name = "화장실", Code = "34101", Use = "C", NameMatches = ["화장실"] }],
                Finish = new()
                {
                    RoomAliases = [["기계실", "Mechanical Room"]],
                    Buildings =
                    [
                        new() { Airport = "MWX", Code = "1D001-1", UniqueCode = true, Sheet = "여객터미널",
                            Source = "마감표", Names = ["여객터미널"], Rows =
                            [
                                Row(4, "1층", "화장실(남, 여)", "1층 타일"),
                                Row(5, "2층", "화장실(남, 여)", "2층 타일"),
                                Row(6, "2층", "기계실", "에폭시"),
                                Row(7, "3층", "회의실", "도장1", "301"),
                                Row(8, "3층", "회의실", "도장2", "302"),
                                Row(9, "", "창고", "목재", "112"),
                                Row(10, "지붕", "창고", "옥상 코팅"),
                                Row(11, "지하1층", "창고", "지하 도장"),
                                new() { Row = 12, Floor = "5층", SourceFloor = "", Name = "회의실", Values = ["도장", "", "", ""] },
                                Row(13, "", "연회실", "마루"),
                                Row(14, "3층", "실험실", "에폭시")
                            ] }
                    ]
                }
            }
        };
        var lookups = QueryPlan.FromRules(rule);
        check(lookups.Names.Contains("실내재료마감-천장") && lookups.Keys.Contains(GuardhouseRoomRules.LevelKey) &&
            lookups.RoomIdentityVersion == 3, "통합 룰셋이 룸 레벨과 네 마감 매개변수를 선택 조회");
        foreach (var name in new[] { "화장실", "화장실(남)", "화장실(여)", "화장실-1", "화장실-2", "Toilet" })
        {
            var edits = FinishEdits(rule, Room(model, name, "GL+6300_지상2층"));
            check(edits.Count == 3 && edits.Single(e => e.Field == "실내재료마감-바닥").Value == "2층 타일" &&
                edits.All(e => e.RoomUseSource?.Name == "실명" &&
                    e.RoomFinishSources!.Any(r => r.ParameterKey == GuardhouseRoomRules.LevelKey)),
                $"통합 화장실 매칭과 실제 층 근거 유지 ({name})");
        }
        check(FinishEdits(rule, Room(model, "Mechanical Room", "2ND.FL GL+6300")).Any(e => e.Value == "에폭시") &&
            FinishEdits(rule, Room(model, "Mechanical Room", "1ST.F.L")).Count == 0,
            "명시 동의어 및 영문 레벨 매칭, 서로 다른 층 격리");
        check(FinishEdits(rule, Room(other, "화장실", "2F")).Count == 0 &&
            FinishEdits(rule, Room(model, "화장실", "B2")).Count == 0,
            "다른 공항의 같은 건물 코드와 지하·지상 혼동 방지");
        var local = Room(@"C:\models\별칭으로 저장된 로컬.rvt", "화장실", "2F");
        foreach (var row in local) row.ProjectCentralPath = model;
        check(FinishEdits(rule, local).Any(e => e.Value == "2층 타일"), "작업용 로컬 파일명 대신 기록된 중앙모델로 마감표 연결");
        check(FinishEdits(rule, Room(model, "회의실", "3FL")).All(e => e.Field != "실내재료마감-바닥") &&
            FinishEdits(rule, Room(model, "장애인화장실", "2F")).Count == 0,
            "같은 층의 충돌 값 및 전용 화장실을 일반 화장실과 구분");
        check(FinishEdits(rule, Room(model, "화장실", "2F", existing: "기존 타일")).All(e => e.Field != "실내재료마감-바닥") &&
            FinishEdits(rule, Room(model, "화장실", "2F", unplaced: true)).Count == 0,
            "기존 마감값과 미배치 룸 보존");
        check(FinishEdits(rule, Room(model, "창고", "1F", "112")).Any(e => e.Value == "목재") &&
            FinishEdits(rule, Room(model, "창고", "1F", "113")).Count == 0,
            "엑셀 층이 비어 있으면 같은 이름과 도면 실번호 확인");
        check(FinishEdits(rule, Room(model, "창고", "ROOOF.FL GL+62,050")).Any(e => e.Value == "옥상 코팅") &&
            FinishEdits(rule, Room(model, "창고", "B1층")).Any(e => e.Value == "지하 도장"),
            "실모델의 지붕층 영문 표기와 지하층 혼합 표기 인식");
        var exact = Room(model, "화장실(여)", "2F", "003")
            .Append(Field(model, false, "기존 실번호", "102")).Append(Field(model, false, "실번호", "CF01002")).ToList();
        check(FinishEdits(rule, exact).Count == 3 && FinishEdits(rule, exact).All(e =>
            e.RoomFinishSources!.Select(s => s.Name).SequenceEqual(["레벨"])),
            "같은 층·실명으로 확정된 마감은 자동 계산 실번호를 재검증하지 않음");
        var numbered = Room(model, "회의실", "3F", "302")
            .Append(Field(model, false, "기존 실번호", "301")).Append(Field(model, false, "실번호", "CF03002")).ToList();
        var selected = FinishEdits(rule, numbered);
        var floor = selected.Single(e => e.Field == "실내재료마감-바닥");
        check(floor.Value == "도장1" && floor.RoomFinishSources!.Select(s => s.Name).SequenceEqual(["레벨", "기존 실번호"]) &&
            selected.Where(e => e.Field != floor.Field).All(e => e.RoomFinishSources!.Select(s => s.Name).SequenceEqual(["레벨"])),
            "서로 다른 마감은 도면의 기존 실번호로 선택하고 동일한 마감의 검증 근거에서 번호를 제외");
        var derived = Room(model, "회의실", "3F").Append(Field(model, false, "실번호", "302"));
        check(FinishEdits(rule, derived).Any(e => e.Value == "도장2" && e.RoomFinishSources!.Any(s => s.Name == "실번호")),
            "실번호가 마감값을 결정했을 때는 변경 전후 검증을 유지");
        CheckMissing(rule.RoomUse!.Finish!, model, other, check);

        var localPath = Environment.GetEnvironmentVariable("SUNNY_ROOM_FINISH_RULE");
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            var actual = RulePlanner.Parse(File.ReadAllText(localPath));
            var buildings = actual.RoomUse!.Finish!.Buildings;
            check(buildings.Count == 42 && buildings.Sum(b => b.Rows.Count) == 2084, "업무용 룰셋 42개 시트·2084행 읽기 검증");
            foreach (var (sheet, path, fieldName, level) in new[]
            {
                ("CJU_01_신관제탑", @"C:\models\CJU-1A001-1-신관제탑-SP.rvt", "모의관제훈련실", "3RD.FL GL+9450"),
                ("MWX_15_여객터미널", @"C:\models\MWX-15여객터미널-SP.rvt", "계단실", "B1F"),
                ("PUS_21_중장비고및토건현장", @"C:\models\PUS-1D007-0-중장비고및토건현장-SP.rvt", "", "")
            })
            {
                var source = buildings.Single(b => b.Sheet == sheet);
                var sample = fieldName.Length == 0 ? source.Rows.First(r => r.Floor == "1층" && r.Number.Length > 0) :
                    source.Rows.First(r => r.Name == fieldName && (level == "B1F" ? r.Floor == "지하층" : r.Floor == "3층"));
                var edits = FinishEdits(actual, Room(path, sample.Name, level.Length == 0 ? "1F" : level, sample.Number));
                check(edits.Any(e => e.Field == "실내재료마감-바닥" && e.Value == sample.Values[0] &&
                    e.Reason.Contains(sheet)), "실제 마감표 원본 행의 입력값 비교 · " + sheet);
            }
        }
    }

    private static List<ValueEdit> FinishEdits(RuleSet rule, IEnumerable<ParameterRow> rows) =>
        RulePlanner.Plan(rule, rows, [], false).Edits.Where(e => e.RoomFinishSources != null).ToList();

    private static void CheckMissing(RoomFinishProfile profile, string model, string other, Action<bool, string> check)
    {
        var snapshot = new ModelSnapshot { Path = model, RoomIdentityVersion = 3 };
        Add("toilet1", Room(model, "화장실(여)", "1F", existing: "기존 마감 있음"));
        Add("toilet2", Room(model, "Toilet", "GL+6300_지상2층"));
        Add("mech", Room(model, "Mechanical Room", "1F"));
        Add("meeting", Room(model, "회의실", "3F"));
        Add("store", Room(model, "창고", "1F", "113"));
        Add("unplaced", Room(model, "창고", "B1층", unplaced: true));
        Add("unknown-level", Room(model, "실험실", ""));
        Add("blank", Room(model, "", "1F"));
        var models = RoomFinishMissingReview.Inspect(profile, [snapshot, new() { Path = other, RoomIdentityVersion = 3 }]);
        var report = models[0];
        check(report.Missing.All(r => r.Name is not ("화장실(남, 여)" or "회의실")) &&
            report.UnnamedRooms == 1, "마감 매칭에 사용하는 화장실 동의어와 이미 확인된 실제 룸을 미확인 목록에서 제외");
        check(report.Missing.All(r => r.Row is not (9 or 12)) && report.Missing.Single(r => r.Row == 13).Reason == "대응 실명 없음",
            "마감표 층 공란은 실번호 없이 모든 층 검색, 도면명에서 보완한 층과 원본 층 구분");
        check(report.Missing.Single(r => r.Row == 6).Reason == "다른 층에만 있음" &&
            report.Missing.Single(r => r.Row == 14).Reason == "층 확인 필요" &&
            report.Missing.Any(r => r.Row == 11) && models[1].SourceRows == 0, "다른 층과 층 근거 부족, 미배치 룸, 마감표가 없는 모델 구분");

        var folder = Path.Combine(Path.GetTempPath(), "sunny-room-finish-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var rulePath = Path.Combine(folder, "fixture.sunnyrules.json");
            File.WriteAllText(rulePath, "{}");
            var first = RoomFinishMissingWorkbook.SaveForRule(rulePath, models)!;
            var bytes = File.ReadAllBytes(first);
            var second = RoomFinishMissingWorkbook.SaveForRule(rulePath, models);
            check(second != first && bytes.SequenceEqual(File.ReadAllBytes(first)), "마감표 역검토 엑셀 재실행 시 원본 보존");
            using var zip = ZipFile.OpenRead(first);
            using var summary = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            using var details = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            var body = XDocument.Load(details);
            check(XDocument.Load(summary).Root!.Value.Contains("연결된 마감표 시트 없음") &&
                body.Root!.Value.Contains("Mechanical Room [1F]") && body.Root.Value.Contains("도면 실번호"),
                "요약과 모델 상세의 원본 행, 관련 모델 층 및 대조 범위를 XLSX에 기록");
            check(RoomFinishMissingWorkbook.SaveForRule(rulePath, []) == null, "미확인 항목이 없을 때 파일 생성 생략");
        }
        finally { Directory.Delete(folder, true); }

        void Add(string id, ParameterRow[] rows)
        {
            foreach (var row in rows) row.OwnerId = id;
            snapshot.Rows.AddRange(rows);
        }
    }

    private static RoomFinishRow Row(int row, string floor, string name, string value, string number = "") => new()
        { Row = row, Floor = floor, Number = number, Name = name, Values = [value, "", "벽 도장", "텍스"] };

    private static ParameterRow[] Room(string model, string name, string level, string number = "",
        string existing = "", bool unplaced = false)
    {
        return
        [
        Field("실명", name), Field("용도", ""), Field("공간분류코드", ""),
        Field("실내재료마감-바닥", existing), Field("실내재료마감-걸레받이", ""),
        Field("실내재료마감-벽", ""), Field("실내재료마감-천장", ""),
        Field("레벨", level, GuardhouseRoomRules.LevelKey), Field("번호", number, GuardhouseRoomRules.NumberKey)
        ];
        ParameterRow Field(string field, string value, string key = "") => RoomFinishTests.Field(model, unplaced, field, value, key);
    }

    private static ParameterRow Field(string model, bool unplaced, string field, string value, string key = "") => new()
    {
        ModelPath = model, ModelTitle = Path.GetFileNameWithoutExtension(model),
        OwnerId = "fixture", ElementId = "101", CategoryKey = RoomUsePlanner.RoomCategory, Scope = "인스턴스",
        RoomUnplaced = unplaced, Name = field, ParameterKey = key.Length > 0 ? key : "test:" + field,
        Storage = "String", DataType = "autodesk.spec:spec.string-2.0.0", Editor = "텍스트",
        HasValue = value.Length > 0, Raw = value, Display = value
    };
}
