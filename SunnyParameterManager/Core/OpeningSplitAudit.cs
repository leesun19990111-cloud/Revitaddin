using System.Numerics;

namespace SunnyParameterManager.Core;

public sealed record OpeningSplitSettings
{
    public string ArchitectureWorkset { get; init; } = "01_건축";
    public string ExteriorWorkset { get; init; } = "00_외장";
    public string StructureWorkset { get; init; } = "02_구조";
    public double ToleranceMm { get; init; } = 50;

    public void Validate()
    {
        string[] names = [ArchitectureWorkset, ExteriorWorkset, StructureWorkset];
        if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3 ||
            !double.IsFinite(ToleranceMm) || ToleranceMm is < 5 or > 300)
            throw new InvalidOperationException("건축·외장·구조의 작업세트 이름을 구분하고 위치 비교 허용차를 5~300mm로 지정하세요.");
    }

    public static bool IsWorkset(string value, string expected) =>
        value.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith(expected + "_", StringComparison.OrdinalIgnoreCase);
}

public readonly record struct OpeningPoint(double X, double Y, double Z)
{
    public static OpeningPoint operator +(OpeningPoint a, OpeningPoint b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static OpeningPoint operator -(OpeningPoint a, OpeningPoint b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static OpeningPoint operator *(OpeningPoint a, double b) => new(a.X * b, a.Y * b, a.Z * b);
    public double Dot(OpeningPoint b) => X * b.X + Y * b.Y + Z * b.Z;
    public OpeningPoint Cross(OpeningPoint b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length() => Math.Sqrt(Dot(this));
    public OpeningPoint Flat() => new(X, Y, 0);
}

public sealed record OpeningFootprint(OpeningHostElement Element, string Kind, bool HasHost,
    OpeningPoint Center, OpeningPoint Axis, double Width, double Height, string Basis = "")
{
    public bool HasSize() => Width > 0 && Height > 0 && Math.Abs(Axis.Length() - 1) < 1e-6;
}

public sealed record OpeningWallSolid(string ElementId, string UniqueId, string Type, string Workset,
    OpeningPoint Start, OpeningPoint End, double Width, double Bottom, double Top, double[] Faces);

public sealed record OpeningSplitFinding(string Status, string EvidenceModel, OpeningHostElement Element, string Reason,
    string StructureModel = "", string StructureWallId = "", string StructureWallType = "", string WallWorkset = "",
    int? Blocked = null, int? Samples = null, double? WidthMm = null, double? HeightMm = null);

public sealed record OpeningSplitReview(OpeningHostModel Model, string SourceStatus, string StructureStatus,
    IReadOnlyList<OpeningSplitFinding> Findings, int Probed);

public static class OpeningSplitAudit
{
    private static readonly double[] SampleFractions = [0.12, 0.30, 0.50, 0.70, 0.88];
    private const double MmPerFoot = 304.8;
    private static readonly uint SampleMask = (1u << (SampleFractions.Length * SampleFractions.Length)) - 1;

    public static List<OpeningSplitReview> Review(IReadOnlyList<OpeningHostModel> models, OpeningSplitSettings settings)
    {
        var groups = models.ToLookup(m => OpeningHostAudit.ModelName(m.Name).Pair);
        var reports = new List<OpeningSplitReview>();
        foreach (var group in groups)
        {
            var byRole = group.ToLookup(m => OpeningHostAudit.ModelName(m.Name).Role);
            var source = Unique(byRole["SA"]);
            var structure = Unique(byRole["S"]);
            var halves = byRole["A"].Concat(byRole["EX"]).ToList();
            var destinations = halves.Where(m => m.Data?.HasSplitData == true).SelectMany(m =>
                m.Data!.Footprints.Select(item => (Model: m, Item: item))).ToLookup(x => x.Item.Element.UniqueId, StringComparer.Ordinal);
            var allDestinations = destinations.SelectMany(x => x).ToArray();
            var wallPaths = structure?.Data?.StructuralWalls.ToLookup(w => w.UniqueId, StringComparer.Ordinal);
            var previousWalls = source?.Data?.StructuralWalls.ToLookup(w => w.UniqueId, StringComparer.Ordinal);
            var paired = new Dictionary<(OpeningHostModel, string), OpeningFootprint>();
            var ambiguous = new HashSet<(OpeningHostModel, string)>();
            var missing = halves.ToDictionary(m => m, _ => new List<OpeningFootprint>());
            var tolerance = settings.ToleranceMm / MmPerFoot;
            foreach (var opening in source?.Data?.Footprints ?? [])
            {
                var exact = destinations[opening.Element.UniqueId].Take(2).ToList();
                var near = exact.Count == 0 && opening.HasSize() ? allDestinations
                    .Where(x => SameFootprint(opening, x.Item, tolerance)).Take(2).ToList() : [];
                var candidates = exact.Count > 0 ? exact : near;
                if (candidates.Count == 1)
                {
                    var candidate = candidates[0];
                    paired.TryAdd((candidate.Model, candidate.Item.Element.UniqueId), opening);
                }
                else if (candidates.Count > 1)
                {
                    foreach (var candidate in candidates)
                        ambiguous.Add((candidate.Model, candidate.Item.Element.UniqueId));
                }
                else
                {
                    var role = OpeningSplitSettings.IsWorkset(opening.Element.Workset, settings.ExteriorWorkset) ? "EX" : "A";
                    var expected = Unique(byRole[role]);
                    if (expected?.Data?.HasSplitData == true) missing[expected].Add(opening);
                }
            }

            foreach (var model in halves)
            {
                var data = model.Data;
                var findings = new List<OpeningSplitFinding>();
                var sourceStatus = Status(byRole["SA"], source, "SA");
                var structureStatus = Status(byRole["S"], structure, "S");
                if (byRole["A"].Count() > 1 || byRole["EX"].Count() > 1)
                    sourceStatus += " · A/EX 동명 파일 확인";
                if (data?.HasSplitData != true)
                {
                    reports.Add(new(model, sourceStatus, structureStatus, findings, 0));
                    continue;
                }
                var warnings = data.Warnings.ToLookup(w => w.Element.ElementId, StringComparer.Ordinal);
                var unhosted = data.WithoutHost.ToLookup(e => e.ElementId, StringComparer.Ordinal);
                var covered = new HashSet<string>(StringComparer.Ordinal);
                var probes = 0;
                foreach (var opening in data.Footprints)
                {
                    var element = opening.Element;
                    covered.Add(element.ElementId);
                    paired.TryGetValue((model, element.UniqueId), out var original);
                    var reasons = warnings[element.ElementId].Select(w => w.Description).ToList();
                    if (ambiguous.Contains((model, element.UniqueId)))
                        reasons.Add("SA 요소에 대응하는 A·EX 후보가 여러 개입니다.");
                    if (unhosted.Contains(element.ElementId) || !opening.HasHost && original != null)
                        reasons.Add(original != null ? "SA에서는 구조벽에 삽입되어 있었으나 분리 파일에서 유효 호스트 관계가 확인되지 않습니다." :
                            "벽 호스트 배치 유형에 유효한 호스트 참조가 없습니다.");
                    if (reasons.Count > 0)
                        findings.Add(new("호스트·절단 확인", model.Name, element, string.Join(" / ", reasons)));
                    if (original != null && original.HasSize() && opening.HasSize() &&
                        !SameFootprint(original, opening, tolerance, compareKind: false))
                        findings.Add(new("SA와 위치·크기 차이", source!.Name, element, "분리 전·후의 개구부 중심 또는 치수가 다릅니다. 현재 A·EX 형상으로 검사합니다."));
                    probes += Probe(opening, original, model.Name, data.CoordinateIssue, structure, wallPaths, previousWalls, tolerance, findings);
                }
                foreach (var warning in data.Warnings.Where(w => !covered.Contains(w.Element.ElementId)))
                    findings.Add(new("Revit 절단 경고", model.Name, warning.Element, warning.Description));
                foreach (var item in missing[model])
                {
                    findings.Add(new("SA에만 있는 후보", source!.Name, item.Element, "같은 고유 ID 또는 유일하게 일치하는 위치·치수의 A/EX 요소를 찾지 못했습니다."));
                    probes += Probe(item, item, source.Name, source.Data!.CoordinateIssue, structure, wallPaths, previousWalls, tolerance, findings);
                }
                reports.Add(new(model, sourceStatus, structureStatus, findings, probes));
            }
        }
        return reports;
    }

    private static OpeningHostModel? Unique(IEnumerable<OpeningHostModel> items) =>
        items.Take(2).ToArray() is [var only] ? only : null;

    private static string Status(IEnumerable<OpeningHostModel> items, OpeningHostModel? model, string role) =>
        model == null ? (items.Any() ? $"같은 건물의 {role} 파일이 여러 개" : $"짝 {role} 미등록")
        : model.Data?.HasSplitData != true ? model.Name + " · 조회 실패"
        : model.Data.CoordinateIssue.Length > 0 ? model.Name + " · " + model.Data.CoordinateIssue
        : role == "S" && model.Data.StructuralWalls.Count == 0 ? model.Name + " · 확인할 기본 벽 없음"
        : model.Name;

    private static bool SameFootprint(OpeningFootprint a, OpeningFootprint b, double tolerance, bool compareKind = true) =>
        b.HasSize() && (!compareKind || a.Kind == b.Kind) &&
        (a.Center - b.Center).Length() <= tolerance && Math.Abs(a.Axis.Dot(b.Axis)) > 0.985 &&
        Math.Abs(a.Width - b.Width) <= tolerance && Math.Abs(a.Height - b.Height) <= tolerance;

    private static int Probe(OpeningFootprint opening, OpeningFootprint? original, string evidence, string coordinateIssue,
        OpeningHostModel? structure, ILookup<string, OpeningWallSolid>? wallPaths,
        ILookup<string, OpeningWallSolid>? previousWalls, double tolerance, List<OpeningSplitFinding> findings)
    {
        if (structure?.Data?.HasSplitData != true || wallPaths == null) return 0;
        var hostKey = original?.Element.HostUniqueId ?? "";
        var exact = hostKey.Length > 0 ? wallPaths[hostKey].ToList() : [];
        void Add(string status, string reason, OpeningWallSolid? wall = null, int? hits = null, int? total = null) =>
            findings.Add(new(status, evidence, opening.Element, reason, structure.Name, wall?.ElementId ?? original?.Element.HostId ?? "",
                wall?.Type ?? original?.Element.HostType ?? "", wall?.Workset ?? "", hits, total,
                opening.HasSize() ? Math.Round(opening.Width * MmPerFoot) : null,
                opening.HasSize() ? Math.Round(opening.Height * MmPerFoot) : null));

        if (!opening.HasSize() || coordinateIssue.Length > 0 || structure.Data.CoordinateIssue.Length > 0)
        {
            Add("개구부 확인 필요", "개구부 크기·방향 또는 모델 좌표를 확인할 수 없습니다.", exact.FirstOrDefault());
            return 0;
        }
        var walls = exact.Count > 0 ? exact : structure.Data.StructuralWalls;
        var candidates = walls.Where(w => Matches(w, opening, tolerance)).ToList();
        if (candidates.Count == 0)
        {
            if (original != null)
                Add("대응 구조벽 확인 필요", "SA에서 사용한 위치와 일치하는 S 구조벽을 찾지 못했습니다.", exact.FirstOrDefault());
            return 0;
        }

        var baseline = original != null && original.HasSize() && SameFootprint(original, opening, tolerance, compareKind: false)
            ? previousWalls?[hostKey].FirstOrDefault(w => w.Faces.Length > 0 && Matches(w, opening, tolerance))
            : null;
        var clearBefore = baseline == null ? SampleMask : SampleMask & ~Blocked(baseline, opening);
        if (clearBefore == 0)
        {
            Add("개구부 확인 필요", "SA의 대응 벽에서도 검사 위치에 열린 구간을 확인하지 못했습니다.");
            return 0;
        }
        var probed = 0;
        foreach (var wall in candidates)
        {
            if (wall.Faces.Length == 0)
            {
                Add("개구부 확인 필요", "대응 벽의 솔리드 형상을 읽을 수 없습니다.", wall);
                continue;
            }
            var hits = BitOperations.PopCount(Blocked(wall, opening) & clearBefore);
            probed++;
            if (hits == 0) continue;
            var total = BitOperations.PopCount(clearBefore);
            var reason = (baseline != null ? "SA에서 열린 검사점이 S 벽체에 막힘" :
                exact.Count == 1 ? "SA 호스트 고유 ID 일치" : "동일 위치의 S 벽 형상과 교차") + " · " + opening.Basis;
            Add(hits == total ? "구조벽 개구부 누락 의심" : "개구부 부분 막힘 의심", reason, wall, hits, total);
        }
        return probed;
    }

    private static bool Matches(OpeningWallSolid wall, OpeningFootprint opening, double tolerance)
    {
        var along = (wall.End - wall.Start).Flat();
        var length = along.Length();
        if (length < 1e-6) return false;
        var axis = along * (1 / length);
        var offset = (opening.Center - wall.Start).Flat();
        var station = offset.Dot(axis);
        var openingHalfWidth = opening.Width / 2;
        var openingHalfHeight = opening.Height / 2;
        return Math.Abs(opening.Axis.Dot(axis)) > 0.985 &&
            (offset - axis * station).Length() <= wall.Width + tolerance &&
            station + openingHalfWidth >= 0 && station - openingHalfWidth <= length &&
            opening.Center.Z + openingHalfHeight > wall.Bottom && opening.Center.Z - openingHalfHeight < wall.Top;
    }

    private static uint Blocked(OpeningWallSolid wall, OpeningFootprint opening)
    {
        var along = (wall.End - wall.Start).Flat();
        var axis = along * (1 / along.Length());
        var normal = new OpeningPoint(-axis.Y, axis.X, 0);
        var halfRay = wall.Width + 0.15;
        var i = 0;
        var blocked = 0u;
        foreach (var x in SampleFractions)
        foreach (var z in SampleFractions)
        {
            var point = opening.Center + opening.Axis * ((x - 0.5) * opening.Width) + new OpeningPoint(0, 0, (z - 0.5) * opening.Height);
            var onWall = point - normal * ((point - wall.Start).Dot(normal));
            if (Hit(wall.Faces, onWall - normal * halfRay, normal, halfRay * 2)) blocked |= 1u << i;
            i++;
        }
        return blocked;
    }

    private static bool Hit(double[] faces, OpeningPoint start, OpeningPoint direction, double rayLength)
    {
        for (var i = 0; i + 8 < faces.Length; i += 9)
        {
            OpeningPoint At(int j) => new(faces[j], faces[j + 1], faces[j + 2]);
            var a = At(i);
            var ab = At(i + 3) - a;
            var ac = At(i + 6) - a;
            var cross = direction.Cross(ac);
            var det = ab.Dot(cross);
            if (Math.Abs(det) < 1e-10) continue;
            var vector = start - a;
            var u = vector.Dot(cross) / det;
            if (u < -1e-8 || u > 1 + 1e-8) continue;
            var q = vector.Cross(ab);
            var v = direction.Dot(q) / det;
            if (v < -1e-8 || u + v > 1 + 1e-8) continue;
            var distance = ac.Dot(q) / det;
            if (distance > 1e-7 && distance < rayLength - 1e-7) return true;
        }
        return false;
    }
}
