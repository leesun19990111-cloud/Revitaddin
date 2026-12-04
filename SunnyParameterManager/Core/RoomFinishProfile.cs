using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

public sealed class RoomFinishProfile
{
    public List<RoomFinishBuilding> Buildings { get; set; } = [];
    public List<string[]> RoomAliases { get; set; } = [];
    public bool FillOnlyBlank { get; set; } = true;
}

public sealed class RoomFinishBuilding
{
    public string Airport { get; set; } = "";
    public string Sheet { get; set; } = "";
    public string Source { get; set; } = "";
    public string Code { get; set; } = "";
    public bool UniqueCode { get; set; }
    public bool SingleFloor { get; set; }
    public int BasementLevels { get; set; }
    public List<string> Names { get; set; } = [];
    public List<RoomFinishRow> Rows { get; set; } = [];
}

public sealed class RoomFinishRow
{
    public int Row { get; set; }
    public string Floor { get; set; } = "";
    // 입력용 층을 도면명에서 보완했을 때도 역대조는 엑셀 층 셀의 원래 값을 사용한다.
    public string? SourceFloor { get; set; }
    public string Number { get; set; } = "";
    public string Name { get; set; } = "";
    public string[] Values { get; set; } = [];
}

public sealed record RoomFinishMissing(string Source, string Sheet, int Row, string Floor, string Number,
    string Name, string Reason, string RelatedRooms);

public sealed record RoomFinishModelReview(string Model, string Sheet, int SourceRows, int PlacedRooms,
    int UnnamedRooms, IReadOnlyList<RoomFinishMissing> Missing, string Status);

public static class RoomFinishMissingReview
{
    public static List<RoomFinishModelReview> Inspect(RoomFinishProfile profile, IEnumerable<ModelSnapshot> models)
    {
        RoomFinishMatcher.Validate(profile);
        var matcher = new RoomFinishMatcher(profile);
        return models.Select(matcher.Inspect).ToList();
    }
}

internal sealed class RoomFinishMatcher
{
    internal static readonly string[] Fields = ["실내재료마감-바닥", "실내재료마감-걸레받이", "실내재료마감-벽", "실내재료마감-천장"];
    internal static readonly string[] ContextFields = ["기존 실번호", "실번호", "지상지하", "층"];
    private static readonly Regex ModelCode = new(@"^(?<airport>[A-Z]{3})[-_ ]*(?:(?<code>\d[A-Z]\d{3}[-_]\d)[-_ ]*|(?<legacy>\d{1,3}(?:[-_]\d{1,2})?)[-_ ]*)(?<name>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ModelSuffix = new(@"[-_ ](?:SP|SA|EX|S|A)(?=$|[-_ (])(?:[-_ (].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Wing = new(@"(?<wing>\d+)\s*호?동", RegexOptions.CultureInvariant);
    private static readonly Regex LocalFloor = new(@"(?<!\d)(?:(?<sign>지하|지상|중간|중|지붕|옥탑|(?<![A-Z])[BFM])\s*)?(?<n>\d{1,2})\s*층", RegexOptions.CultureInvariant);
    private static readonly Regex EnglishFloor = new(@"(?<![\p{L}\p{N}+.-])(?:(?<sign>B|F|M)\s*0*(?<prefix>\d{1,2})(?:\s*(?:F\s*L?|S\s*L))?|0*(?<n>\d{1,2})(?:ST|ND|RD|TH)?[\s.]*?(?:F\s*L?|S\s*L))(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
    private static readonly Regex RoofFloor = new(@"(?<![A-Z0-9])(?:RO+F|R[.\s]*F)(?:[.\s]*F[.\s]*L)?(?![A-Z0-9])", RegexOptions.CultureInvariant);
    private static readonly Regex Toilet = new(@"^(?:(?<front>남자|여자|남녀|남여|여남|남|여|MENS|WOMENS|MEN|WOMEN|MALE|FEMALE))?(?:화장실|TOILETS?|RESTROOMS?|WCS?)(?<tail>남자|여자|남녀|남여|여남|남|여|MENS|WOMENS|MEN|WOMEN|MALE|FEMALE)?$", RegexOptions.CultureInvariant);
    private static readonly Regex NameNumber = new(@"(?<stem>.*[\p{L})])[\s#_-]*(?<n>\d+)$", RegexOptions.CultureInvariant);
    private readonly RoomFinishProfile profile;
    private readonly Dictionary<string, string> aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<RoomFinishBuilding, Candidate[]> candidates = [];
    private readonly Dictionary<string, RoomFinishBuilding?> buildings = new(StringComparer.OrdinalIgnoreCase);

    private sealed record NameKey(string Exact, string Stem, string Number, string Gender);
    private sealed record Candidate(RoomFinishRow Row, NameKey Name, string Floor, HashSet<string> Numbers);

    internal RoomFinishMatcher(RoomFinishProfile profile)
    {
        this.profile = profile;
        foreach (var group in profile.RoomAliases)
            foreach (var name in group) aliases.Add(Compact(name), Compact(group[0]));
    }

    internal static void Validate(RoomFinishProfile p)
    {
        if (p.Buildings == null || p.Buildings.Count is < 1 or > 300 || p.RoomAliases == null || p.RoomAliases.Count > 100)
            throw new InvalidOperationException("룸 마감 룰셋의 마감표 건물 목록을 확인하세요.");
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in p.RoomAliases)
            if (group == null || group.Length < 2 || group.Any(s => string.IsNullOrWhiteSpace(s) || !aliases.Add(Compact(s))))
                throw new InvalidOperationException("룸 마감의 실명 동의어가 비어 있거나 중복됩니다.");
        foreach (var building in p.Buildings)
        {
            if (building == null || building.Airport is not ("MWX" or "PUS" or "CJU") ||
                string.IsNullOrWhiteSpace(building.Sheet) || string.IsNullOrWhiteSpace(building.Source) ||
                building.Code == null || building.Code.Length > 0 && !Regex.IsMatch(building.Code, @"^\d[A-Z]\d{3}-\d$") ||
                building.Names == null || building.Names.Count == 0 || building.Names.Any(string.IsNullOrWhiteSpace) ||
                building.Rows == null || building.Rows.Count == 0)
                throw new InvalidOperationException("룸 마감표에 건물 이름, 공항 또는 원본 시트 정보가 빠져 있습니다.");
            var rowIds = new HashSet<int>();
            foreach (var row in building.Rows)
                if (row == null || row.Row < 1 || !rowIds.Add(row.Row) || row.Floor == null || row.Number == null ||
                    string.IsNullOrWhiteSpace(row.Name) || row.Values == null || row.Values.Length != Fields.Length ||
                    row.Values.Any(v => v == null) || row.Values.All(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException($"{building.Sheet}: 실명과 네 가지 마감값, 원본 행 번호를 확인하세요.");
        }
    }

    internal bool Plan(IReadOnlyList<ParameterRow> rows, ParameterRow source, string name,
        Action<string, string, string, ParameterRow[]> propose, Action<string> note)
    {
        if (source.RoomUnplaced || Compact(name) is "" or "ND") return false;
        var building = BuildingFor(string.IsNullOrWhiteSpace(source.ProjectCentralPath) ? source.ModelPath : source.ProjectCentralPath);
        if (building == null) return false;
        var (floor, level, evidence) = RoomFloor(rows, building);
        if (floor.Length == 0)
        {
            note("Revit 레벨에서 층을 확인할 수 없음");
            return false;
        }

        var numberRows = RoomNumberRows(rows);
        var key = RoomName(name);
        var indexed = CandidatesFor(building);

        var withoutNumber = Pick([]);
        var same = withoutNumber;
        var numberEvidence = new List<ParameterRow>();
        if (withoutNumber.Count != 1)
        {
            foreach (var number in numberRows)
            {
                numberEvidence.Add(number);
                var numbers = RoomNumbers(Text(number)).ToHashSet(StringComparer.Ordinal);
                if (numbers.Count == 0) continue;
                var numbered = Pick(numbers);
                if (numbered.Count == 0 || numbered.SequenceEqual(withoutNumber)) continue;
                same = numbered;
                break;
            }
        }
        if (same.Count == 0)
        {
            note($"{building.Sheet} / 레벨 '{level}' / 같은 층에서 확인되는 대응 실명·실번호 없음");
            return false;
        }
        var written = false;
        for (int i = 0; i < Fields.Length; i++)
        {
            var values = same.Select(c => c.Row.Values[i].Trim()).Distinct(StringComparer.Ordinal).ToList();
            if (values.Count > 1)
            {
                note($"{Fields[i]} 후보 값 불일치 ({building.Sheet} {string.Join(", ", same.Take(6).Select(c => c.Row.Row))}행)");
                continue;
            }
            if (values[0].Length == 0) continue;
            var cellSources = string.Join(", ", same.Take(4).Select(c => $"{c.Row.Row}행 {c.Row.Name}"));
            // 번호를 빼도 이 필드의 값이 확정되면 Revit에서 다시 계산하는 번호는 검증 근거가 아니다.
            var needsNumber = withoutNumber.Count == 0 || withoutNumber.Any(c => c.Row.Values[i].Trim() != values[0]);
            var sources = needsNumber ? evidence.Concat(numberEvidence) : evidence;
            propose(Fields[i], values[0], $"{building.Source} / {building.Sheet} / {cellSources} / 층 {floor}", sources.ToArray());
            written = true;
        }
        return written;

        List<Candidate> Pick(HashSet<string> numbers)
        {
            var matches = indexed.Select(c => (Candidate: c, Rank: Rank(c, numbers))).Where(m => m.Rank > 0).ToList();
            if (matches.Count == 0) return [];
            var rank = matches.Max(m => m.Rank);
            var selected = matches.Where(m => m.Rank == rank).Select(m => m.Candidate).ToList();
            if (key.Stem == "화장실" && key.Gender.Length == 0 &&
                selected[0].Name.Gender is "M" or "F" && selected.All(c => c.Name.Gender == selected[0].Name.Gender) &&
                selected.All(c => !c.Numbers.Overlaps(numbers))) return [];
            return selected;
        }
        int Rank(Candidate c, HashSet<string> numbers)
        {
            var hasNumber = c.Numbers.Overlaps(numbers);
            var floorRank = FloorRank(c, building, floor, hasNumber);
            if (floorRank == 0) return 0;
            var nameRank = NameRank(key, c.Name);
            return nameRank == 0 ? 0 : floorRank * 100 + nameRank * 10 + (hasNumber ? 1 : 0);
        }
    }

    internal RoomFinishModelReview Inspect(ModelSnapshot model)
    {
        var path = string.IsNullOrWhiteSpace(model.CentralPath) ? model.Path : model.CentralPath;
        var modelName = Path.GetFileName(path);
        if (modelName.Length == 0) modelName = model.Title;
        var building = BuildingFor(path);
        if (building == null) return new(modelName, "", 0, 0, 0, [], "연결된 마감표 시트 없음");
        if (model.RoomIdentityVersion < 3 || model.RequiresRequery)
            return new(modelName, building.Sheet, building.Rows.Count, 0, 0, [], "모델 재조회 필요");

        var placed = model.Owners.Concat(model.Rows)
            .Where(r => r.Scope == "인스턴스" && r.CategoryKey == RoomUsePlanner.RoomCategory)
            .GroupBy(r => r.OwnerId)
            .Where(g => !g.Any(r => r.RoomUnplaced)).Select(g => g.ToList()).ToList();
        var rooms = new List<(NameKey Key, string Floor, string Level, string Label, HashSet<string> Numbers)>();
        foreach (var room in placed)
        {
            var realName = One(room, r => r.Name == "실명");
            var label = realName is { Storage: "String", HasValue: true } ? realName.Raw.Trim() : "";
            if (Compact(label) is "" or "ND") continue;
            var (floor, level, _) = RoomFloor(room, building);
            var numbers = RoomNumberRows(room).SelectMany(r => RoomNumbers(Text(r))).ToHashSet(StringComparer.Ordinal);
            rooms.Add((RoomName(label), floor, level, label, numbers));
        }
        var missing = new List<RoomFinishMissing>();
        foreach (var candidate in CandidatesFor(building))
        {
            // 존재 여부를 대조한다. 값이 이미 채워져 있거나 마감 후보가 충돌해도 룸이 있으면 집계하지 않는다.
            var related = rooms.Where(r => NameRank(r.Key, candidate.Name) > 0).ToList();
            var sourceFloor = candidate.Row.SourceFloor ?? candidate.Row.Floor;
            if (related.Count > 0 && (string.IsNullOrWhiteSpace(sourceFloor) ||
                related.Any(r => FloorRank(candidate, building, r.Floor, candidate.Numbers.Overlaps(r.Numbers)) > 0))) continue;
            var reason = related.Count == 0 ? "대응 실명 없음" :
                candidate.Floor.Length == 0 || related.Any(r => r.Floor.Length == 0) ? "층 확인 필요" : "다른 층에만 있음";
            var relatedNames = related.Select(r => $"{r.Label} [{(r.Level.Length > 0 ? r.Level : r.Floor.Length > 0 ? r.Floor : "층 미확인")}]")
                .Distinct(StringComparer.Ordinal).ToList();
            var examples = string.Join(" · ", relatedNames.Take(5)) + (relatedNames.Count > 5 ? $" 외 {relatedNames.Count - 5}개" : "");
            missing.Add(new(building.Source, building.Sheet, candidate.Row.Row, sourceFloor, candidate.Row.Number,
                candidate.Row.Name, reason, examples));
        }
        return new(modelName, building.Sheet, building.Rows.Count, placed.Count, placed.Count - rooms.Count, missing,
            placed.Count == 0 ? "배치 룸 없음" : "대조 완료");
    }

    private RoomFinishBuilding? BuildingFor(string path)
    {
        var file = Path.GetFileNameWithoutExtension(path);
        if (!buildings.TryGetValue(file, out var building))
            buildings[file] = building = FindBuilding(file);
        return building;
    }

    private Candidate[] CandidatesFor(RoomFinishBuilding building)
    {
        if (!candidates.TryGetValue(building, out var indexed))
            candidates[building] = indexed = building.Rows.Select(row => new Candidate(row, RoomName(row.Name),
                Level(row.Floor), RoomNumbers(row.Number).ToHashSet(StringComparer.Ordinal))).ToArray();
        return indexed;
    }

    private static ParameterRow? One(IReadOnlyList<ParameterRow> rows, Func<ParameterRow, bool> find)
    {
        var found = rows.Where(find).Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    private static List<ParameterRow> RoomNumberRows(IReadOnlyList<ParameterRow> rows) =>
        new[] { One(rows, r => r.Name == "기존 실번호"), One(rows, r => r.ParameterKey == GuardhouseRoomRules.NumberKey),
            One(rows, r => r.Name == "실번호") }.OfType<ParameterRow>().ToList();

    private static (string Floor, string Display, List<ParameterRow> Evidence) RoomFloor(
        IReadOnlyList<ParameterRow> rows, RoomFinishBuilding building)
    {
        var level = One(rows, r => r.ParameterKey == GuardhouseRoomRules.LevelKey);
        var display = Text(level);
        var floor = Level(display);
        var evidence = new List<ParameterRow>();
        if (level != null) evidence.Add(level);
        if (floor.Length == 0)
        {
            var storey = One(rows, r => r.Name == "층");
            var side = One(rows, r => r.Name == "지상지하");
            var below = Compact(Text(side));
            if (below is "F" or "B" && int.TryParse(Text(storey), out int number) && number is >= 0 and <= 99)
            {
                floor = below + number.ToString(CultureInfo.InvariantCulture);
                evidence.AddRange(new[] { storey, side }.OfType<ParameterRow>());
            }
        }
        if (floor == "B?" && building.BasementLevels == 1) floor = "B1";
        return (floor, display, evidence);
    }

    private static int FloorRank(Candidate candidate, RoomFinishBuilding building, string floor, bool hasNumber)
    {
        if (floor.Length == 0) return 0;
        if (candidate.Floor == floor) return 4;
        if (candidate.Floor == "B?" && floor == "B1" && building.BasementLevels <= 1 ||
            candidate.Floor == "RF" && floor == "RF1" || candidate.Floor == "PH" && floor == "PH1") return 3;
        if (candidate.Floor == "*" || candidate.Row.Floor.Length == 0 && building.SingleFloor && floor == "F1") return 2;
        return candidate.Row.Floor.Length == 0 && hasNumber ? 1 : 0;
    }

    private RoomFinishBuilding? FindBuilding(string file)
    {
        var match = ModelCode.Match(file);
        if (!match.Success) return null;
        var airport = match.Groups["airport"].Value.ToUpperInvariant();
        var code = match.Groups["code"].Value.Replace('_', '-').ToUpperInvariant();
        var name = Compact(ModelSuffix.Replace(match.Groups["name"].Value, ""));
        var relevant = profile.Buildings.Where(b => b.Airport == airport).ToList();
        var byName = relevant.Where(b => b.Names.Any(n => Compact(n) == name)).ToList();
        if (code.Length > 0)
        {
            var exact = byName.Where(b => b.Code == code).ToList();
            if (exact.Count == 1) return exact[0];
            if (byName.Count > 0) return byName.Count == 1 && (byName[0].Code.Length == 0 ||
                code.StartsWith("9X", StringComparison.Ordinal)) ? byName[0] : null;
            var byCode = relevant.Where(b => b.Code == code && b.UniqueCode).ToList();
            return byCode.Count == 1 ? byCode[0] : null;
        }
        return byName.Count == 1 ? byName[0] : null;
    }

    private NameKey RoomName(string value)
    {
        var txt = value.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Trim();
        var exact = Compact(txt);
        var numbered = NameNumber.Match(txt);
        var n = numbered.Success ? numbered.Groups["n"].Value.TrimStart('0') : "";
        var stem = Compact(numbered.Success ? numbered.Groups["stem"].Value : txt);
        var toilet = Toilet.Match(stem);
        if (toilet.Success)
        {
            var gender = toilet.Groups["front"].Success ? toilet.Groups["front"].Value : toilet.Groups["tail"].Value;
            return new(exact, "화장실", n, gender switch
            {
                "남" or "남자" or "MEN" or "MENS" or "MALE" => "M",
                "여" or "여자" or "WOMEN" or "WOMENS" or "FEMALE" => "F",
                "남녀" or "남여" or "여남" => "*",
                _ => ""
            });
        }
        return new(exact, aliases.GetValueOrDefault(stem, stem), n, "");
    }

    private static int NameRank(NameKey requested, NameKey source)
    {
        if (requested.Exact == source.Exact) return 5;
        if (requested.Stem != source.Stem || requested.Number.Length > 0 && source.Number.Length > 0 && requested.Number != source.Number)
            return 0;
        if ((requested.Gender is "F" or "M") && (source.Gender is "F" or "M") && source.Gender != requested.Gender)
            return 0;
        if (source.Gender == requested.Gender && source.Number == requested.Number) return 4;
        if (source.Gender == "*" || source.Gender.Length == 0) return 3;
        return 2;
    }

    internal static string Level(string text)
    {
        var raw = text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        var compact = Compact(raw);
        if (compact == "공통") return "*";
        if (compact is "지하" or "지하층" or "BASEMENT") return "B?";
        if (compact.Contains("PIT", StringComparison.Ordinal) && !LocalFloor.Match(raw).Success) return "PIT";
        var wing = Wing.Match(raw);
        var prefix = wing.Success ? wing.Groups["wing"].Value.TrimStart('0') + "동:" : "";
        if (wing.Success) raw = raw.Remove(wing.Index, wing.Length);
        var local = LocalFloor.Match(raw);
        if (local.Success)
            return prefix + (local.Groups["sign"].Value switch
                { "지하" or "B" => "B", "중" or "중간" or "M" => "M", "지붕" => "RF", "옥탑" => "PH", _ => "F" }) +
                int.Parse(local.Groups["n"].Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        var english = EnglishFloor.Match(raw);
        if (english.Success)
        {
            var sign = english.Groups["sign"].Success ? english.Groups["sign"].Value : "F";
            var number = english.Groups["prefix"].Success ? english.Groups["prefix"].Value : english.Groups["n"].Value;
            return prefix + sign + int.Parse(number, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        }
        if (compact.Contains("옥탑", StringComparison.Ordinal) || compact is "PH" or "PHFL" or "PENTHOUSE") return prefix + "PH";
        if (compact.Contains("지붕", StringComparison.Ordinal) || RoofFloor.IsMatch(raw)) return prefix + "RF";
        if (compact.Contains("ASDE", StringComparison.Ordinal)) return prefix + "ASDE";
        if (compact.Contains("JUNCTION", StringComparison.Ordinal)) return prefix + "JUNCTION";
        if (compact.Contains("SHAFT", StringComparison.Ordinal)) return prefix + "SHAFT";
        if (compact.Contains("CONTROLCAB", StringComparison.Ordinal)) return prefix + "CONTROLCAB";
        return "";
    }

    private static IEnumerable<string> RoomNumbers(string value) => value.Split([',', '/', ';', '\n'], StringSplitOptions.TrimEntries)
        .Select(Compact).Where(s => s.Length >= 2 && s != "ND");
    private static string Text(ParameterRow? row) => row?.HasValue == true
        ? (string.IsNullOrWhiteSpace(row.Display) ? row.Raw : row.Display).Trim() : "";
    private static string Compact(string value) => string.Concat(value.Normalize(NormalizationForm.FormKC)
        .ToUpperInvariant().Where(char.IsLetterOrDigit));
}
