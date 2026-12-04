using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SunnyParameterManager.Core;

internal sealed record RoomFinishName(string Exact, string Stem, int[] Numbers, string Gender, string FloorText,
    string[] ListedRooms);

internal static class RoomFinishLabels
{
    private const string GenderToken = @"남자|여자|남성|여성|남|여|WOMEN'?S?|MEN'?S?|FEMALE|MALE|M|F";
    private const string GenderList = @"(?:남녀|여남|남여|(?:" + GenderToken + @")(?:\s*(?:[,/·&ㆍ、+]|및)\s*(?:" + GenderToken + @"))*)";
    private const string FloorSide = @"지상|지하|중간|중|지붕|옥탑|PH|RF|B|F|M";
    private const string FloorToken = @"(?:" + FloorSide + @")?\s*[0-9]{1,2}\s*(?:층|F\.?L?\.?)?";
    private const string ListSeparator = @"[,~/·&ㆍ、-]|및|그리고";
    private const string FloorList = FloorToken + @"(?:\s*(?:" + ListSeparator + @")\s*" + FloorToken + @")*";
    private const string NameNumber = @"[#-]?\s*(?<n>[0-9]{1,4})";
    private const string NumberList = NameNumber + @"(?:\s*(?<sep>" + ListSeparator + @")\s*" + NameNumber + @")*";
    private static readonly Regex TrailingQualifier = new(@"^(?<stem>.+?)[\(\[](?<tag>[^()\[\]]+)[\)\]]$");
    private static readonly Regex LeadingFloor = new(@"^(?<tag>" + FloorList + @")\s+(?<stem>.+)$");
    private static readonly Regex TrailingFloor = new(@"^(?<stem>.*?[\p{L})\]])[\s_,/-]*(?<tag>" + FloorList + @")$");
    private static readonly Regex FloorItem = new(@"^(?<side>" + FloorSide + @")?\s*(?<n>[0-9]{1,2})\s*(?<suffix>층|F\.?L?\.?)?$");
    private static readonly Regex Separators = new(@"\s*(" + ListSeparator + @")\s*");
    private static readonly Regex NumberSuffix = new(@"^(?<stem>.*[\p{L})\]])[\s#_\-]*(?<tag>" + NumberList + @")$");
    private static readonly Regex NumbersOnly = new(@"^" + NumberList + "$");
    private static readonly Regex GendersOnly = new(@"^" + GenderList + "$");
    private static readonly Regex LeadingGender = new(@"^(?:[(\[](?<tag>" + GenderList + @")[)\]]\s*|(?<tag>" +
        GenderList + @")[.·ㆍ:\s_-]+)(?<stem>.+)$");
    private static readonly Regex TrailingGender = new(@"^(?<stem>.+?)[.·ㆍ:\s_-]+(?<tag>" + GenderList + @")$");
    private static readonly Regex JoinedGender = new(@"^(?:(?<head>" + GenderList + @")(?<stem>.+)|(?<stem>.+?)(?<tail>" + GenderList + @"))$");
    private static readonly Regex GenderSeparator = new(@"\s*(?:[,/·&ㆍ、+]|및)\s*");
    private static readonly Regex CompoundMarks = new(@"[()\[\]/·ㆍ+&,、]|및|겸(?:용)?|\s+(?:AND|와|과)\s+|(?<=[실장소동관층홀구역간])(?:와|과)(?=\s*[\p{L}])");
    private static readonly Regex RoomEnding = new(@"(?:실|장|소|동|관|층|홀|창고|통로|복도|시설|공간|구역|주방|계단|램프|발코니|현관|캐노피|센터)$");
    private static readonly Regex SharedEnding = new(@"(?:실|장|홀)$");
    private static readonly Regex KoreanWord = new(@"^[가-힣]+$");
    private static readonly HashSet<string> GenderedRoomNames =
        ["화장실", "샤워실", "탈의실", "휴게실", "숙직실", "기숙사", "수면실", "대기실", "갱의실", "락커룸"];

    internal static RoomFinishName Name(string value, IReadOnlyDictionary<string, string> aliases)
    {
        var text = Normalize(value);
        var exact = Compact(text);
        var gender = "";
        int[] numbers = [];
        var floorText = "";
        var floor = LeadingFloor.Match(text);
        if (!floor.Success) floor = TrailingFloor.Match(text);
        if (floor.Success && Floors(floor.Groups["tag"].Value).Length > 0)
        {
            floorText = floor.Groups["tag"].Value.Trim();
            text = floor.Groups["stem"].Value.Trim();
        }
        while (text.Length > 0)
        {
            var qualifier = TrailingQualifier.Match(text);
            if (qualifier.Success)
            {
                var tag = qualifier.Groups["tag"].Value.Trim();
                if (floorText.Length == 0 && Floors(tag).Length > 0)
                    floorText = tag;
                else if (gender.Length == 0 && GendersOnly.IsMatch(tag))
                    gender = Gender(tag);
                else if (numbers.Length == 0 && NumbersOnly.IsMatch(tag))
                    numbers = ParseNumbers(tag);
                else
                    break;
                text = qualifier.Groups["stem"].Value.Trim();
                continue;
            }
            var number = NumberSuffix.Match(text);
            if (numbers.Length == 0 && number.Success)
            {
                numbers = ParseNumbers(number.Groups["tag"].Value);
                text = number.Groups["stem"].Value.Trim();
                continue;
            }
            var markedGender = TrailingGender.Match(text);
            if (!markedGender.Success) markedGender = LeadingGender.Match(text);
            if (gender.Length == 0 && markedGender.Success &&
                (markedGender.Groups["tag"].Value is not ("M" or "F") ||
                    GenderedRoomNames.Contains(Canonical(markedGender.Groups["stem"].Value, aliases))))
            {
                gender = Gender(markedGender.Groups["tag"].Value);
                text = markedGender.Groups["stem"].Value.Trim();
                continue;
            }
            break;
        }
        var stem = CompoundStem(text, aliases, out var listedRooms);
        if (gender.Length == 0 && JoinedGender.Match(stem) is { Success: true } joined)
        {
            var bare = Canonical(joined.Groups["stem"].Value, aliases);
            if (GenderedRoomNames.Contains(bare))
            {
                stem = bare;
                gender = Gender(joined.Groups["head"].Value + joined.Groups["tail"].Value);
            }
        }
        return new(exact, stem, numbers, gender, floorText, listedRooms);
    }

    internal static string[] Floors(string value)
    {
        var parts = Separators.Split(Normalize(value));
        var tokens = parts.Where((_, i) => i % 2 == 0).Select(part => FloorItem.Match(part)).ToArray();
        if (tokens.Any(t => !t.Success) || tokens.All(t => !t.Groups["side"].Success && !t.Groups["suffix"].Success))
            return [];
        var band = tokens.Select(FloorBand).FirstOrDefault(b => b.Length > 0) ?? "F";
        var result = new HashSet<string>(StringComparer.Ordinal);
        int prior = 0;
        string priorBand = "";
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var explicitBand = FloorBand(token);
            if (explicitBand.Length > 0) band = explicitBand;
            var n = int.Parse(token.Groups["n"].Value, CultureInfo.InvariantCulture);
            result.Add(Key(band, n));
            if (i > 0 && parts[i * 2 - 1] is "~" or "-")
            {
                if (priorBand == band)
                    for (int j = Math.Min(prior, n) + 1; j < Math.Max(prior, n); j++)
                        result.Add(Key(band, j));
                else if (priorBand is "B" or "F" && band is "B" or "F")
                {
                    for (int j = -((band == "B") ? n : prior); j <= ((band == "F") ? n : prior); j++)
                        if (j != 0) result.Add(Key(j < 0 ? "B" : "F", Math.Abs(j)));
                }
                else
                    return [];
            }
            prior = n;
            priorBand = band;
        }
        return result.ToArray();
    }

    private static string FloorBand(Match token) => token.Groups["side"].Value switch
    {
        "지하" or "B" => "B",
        "지상" or "F" => "F",
        "중" or "중간" or "M" => "M",
        "지붕" or "RF" => "RF",
        "옥탑" or "PH" => "PH",
        _ => token.Groups["suffix"].Value.StartsWith('F') ? "F" : ""
    };

    private static string Key(string band, int number) => band + number.ToString(CultureInfo.InvariantCulture);

    private static int[] ParseNumbers(string value)
    {
        var match = NumbersOnly.Match(value);
        var numbers = match.Groups["n"].Captures;
        var separators = match.Groups["sep"].Captures;
        var result = new SortedSet<int>();
        int prior = 0;
        for (int i = 0; i < numbers.Count; i++)
        {
            var number = int.Parse(numbers[i].Value, CultureInfo.InvariantCulture);
            result.Add(number);
            if (i > 0 && separators[i - 1].Value is "~" or "-")
                for (int j = Math.Min(prior, number) + 1; j < Math.Max(prior, number); j++)
                    result.Add(j);
            prior = number;
        }
        return result.ToArray();
    }

    private static string Gender(string value)
    {
        var male = false;
        var female = false;
        foreach (var token in GenderSeparator.Split(value))
        {
            var key = Compact(token);
            male |= key is "남" or "남자" or "남성" or "남녀" or "남여" or "여남" or "MAN" or "MEN" or "MENS" or "MALE" or "M";
            female |= key is "여" or "여자" or "여성" or "남녀" or "남여" or "여남" or "WOMEN" or "WOMENS" or "FEMALE" or "F";
        }
        return male ? female ? "*" : "M" : female ? "F" : "";
    }

    private static string Canonical(string value, IReadOnlyDictionary<string, string> aliases)
    {
        var key = Compact(value);
        if (aliases.TryGetValue(key, out var alias)) return alias;
        return key switch
        {
            "TOILET" or "TOILETS" or "RESTROOM" or "RESTROOMS" or "WC" or "WCS" => "화장실",
            "탈의" or "샤워" or "휴게" or "숙직" or "대기" => key + "실",
            _ => key
        };
    }

    private static string CompoundStem(string text, IReadOnlyDictionary<string, string> aliases, out string[] listedRooms)
    {
        listedRooms = [];
        var whole = Canonical(text, aliases);
        var parts = new List<string>();
        var separators = new List<string>();
        var start = 0;
        var depth = 0;
        foreach (Match mark in CompoundMarks.Matches(text))
        {
            if (mark.Value is "(" or "[") { depth++; continue; }
            if (mark.Value is ")" or "]")
            {
                if (depth == 0) return whole;
                depth--;
                continue;
            }
            if (depth != 0) continue;
            parts.Add(text[start..mark.Index]);
            separators.Add(mark.Value);
            start = mark.Index + mark.Length;
        }
        if (parts.Count == 0 || depth != 0) return whole;
        parts.Add(text[start..]);
        if (parts.Any(p => !p.Any(char.IsLetter))) return whole;
        var names = parts.Select(p => Canonical(p, aliases)).ToArray();
        var enumeration = separators.All(s => s is "," or "、" or "/" or "·" or "ㆍ");
        var abbreviated = false;
        if (enumeration && SharedEnding.Match(names[^1]) is { Success: true } ending)
        {
            for (int i = 0; i < names.Length - 1; i++)
            {
                var raw = Compact(parts[i]);
                if (!KoreanWord.IsMatch(raw) || RoomEnding.IsMatch(raw)) continue;
                abbreviated = true;
                if (!RoomEnding.IsMatch(names[i])) names[i] = Canonical(names[i] + ending.Value, aliases);
            }
        }
        Array.Sort(names, StringComparer.Ordinal);
        // 병기된 개별 실명은 쓸 수 있지만, '및·겸'으로 연결한 복합 용도는 구성 전체가 같아야 한다.
        if (enumeration && (abbreviated || separators.Any(s => s is "," or "、"))) listedRooms = names;
        return string.Join('|', names);
    }

    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant()
        .Replace('∼', '~').Replace('〜', '~').Replace('–', '-').Replace('—', '-').Replace('−', '-').Replace('’', '\'').Trim();

    internal static string Compact(string value) => string.Concat(value.Normalize(NormalizationForm.FormKC)
        .ToUpperInvariant().Where(char.IsLetterOrDigit));
}
