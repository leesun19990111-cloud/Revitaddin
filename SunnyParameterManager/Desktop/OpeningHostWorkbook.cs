using SunnyParameterManager.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

public static class OpeningHostWorkbook
{
    private const string Summary = "모델 요약";
    private static readonly string[] Headers = ["판정", "근거 모델", "요소 ID", "카테고리", "패밀리", "유형",
        "마크", "레벨", "호스트 ID", "호스트 유형", "패밀리 배치 방식", "상위 요소 ID", "Revit 경고·대조 근거", "요소 고유 ID"];

    public static string SaveSplit(string? rulePath, IReadOnlyList<OpeningSplitReview> reviews)
    {
        var sheets = RoomReviewWorkbook.SheetNames(reviews.Select(r => new ModelSnapshot { Title = r.Model.Name }).ToList(), Summary);
        return RoomReviewWorkbook.SaveStyled(ReportPath(rulePath), [Summary, .. sheets], zip =>
        {
            WriteSheet(zip, 1, ["A·EX 모델", "조회 상태", "SA 원본 대조", "S 벽 대조", "벽 형상 검사 쌍", "호스트·절단", "개구부 막힘 의심", "SA에만 있는 후보", "기타 확인"],
                [42, 22, 42, 42, 18, 16, 20, 20, 16], reviews.Select(r => new[]
                {
                    r.Model.Name, r.Model.Data == null ? r.Model.Status : r.Model.Data.CoordinateIssue.Length > 0 ? r.Model.Data.CoordinateIssue : "조회 완료",
                    r.SourceStatus, r.StructureStatus, Count(r.Probed),
                    Count(r.Findings.Count(f => f.Status is "호스트·절단 확인" or "Revit 절단 경고")),
                    Count(r.Findings.Count(f => f.Blocked.HasValue)),
                    Count(r.Findings.Count(f => f.Status == "SA에만 있는 후보")),
                    Count(r.Findings.Count(f => f.Status is "개구부 확인 필요" or "대응 구조벽 확인 필요" or "SA와 위치·크기 차이"))
                }));
            for (var i = 0; i < reviews.Count; i++)
                WriteSheet(zip, i + 2, ["판정", "요소 모델", "요소 ID", "카테고리", "패밀리", "유형", "마크", "레벨",
                    "작업세트", "호스트 ID", "호스트 유형", "S 모델", "S 벽 ID", "S 벽 유형", "S 벽 작업세트",
                    "폭(mm)", "높이(mm)", "막힌 검사점", "판정 근거", "요소 고유 ID"],
                    [30, 38, 14, 16, 30, 44, 14, 20, 21, 14, 35, 38, 14, 36, 21, 12, 12, 15, 72, 40],
                    reviews[i].Findings.OrderBy(f => f.Status).ThenBy(f => f.Element.Category).ThenBy(f => f.Element.Level)
                    .ThenBy(f => f.Element.ElementId).Select(f => new[]
                    {
                        f.Status, f.EvidenceModel, f.Element.ElementId, f.Element.Category, f.Element.Family, f.Element.Type,
                        f.Element.Mark, f.Element.Level, f.Element.Workset, f.Element.HostId, f.Element.HostType,
                        f.StructureModel, f.StructureWallId, f.StructureWallType, f.WallWorkset,
                        f.WidthMm?.ToString(CultureInfo.InvariantCulture) ?? "", f.HeightMm?.ToString(CultureInfo.InvariantCulture) ?? "",
                        f.Blocked.HasValue ? $"{f.Blocked}/{f.Samples}" : "", f.Reason, f.Element.UniqueId
                    }));
        });
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    public static string Save(string? rulePath, IReadOnlyList<OpeningHostReview> reviews)
    {
        var path = ReportPath(rulePath);
        var sheets = RoomReviewWorkbook.SheetNames(reviews.Select(r => new ModelSnapshot { Title = r.Model.Name }).ToList(), Summary);
        // SaveStyled는 WorkbookOutput.Publish의 File.Move(overwrite: false)를 사용한다. 같은 초의 재실행도 새 번호를 붙인다.
        return RoomReviewWorkbook.SaveStyled(path, [Summary, .. sheets], zip =>
        {
            WriteSheet(zip, 1, ["A 모델", "조회 상태", "Revit 절단 경고", "호스트 없는 문·창", "SA에만 있는 후보", "SA 원본", "SA 대조 상태"],
                [42, 24, 18, 20, 21, 42, 38], reviews.Select(r => new[]
                {
                    r.Model.Name, r.Model.Data == null ? r.Model.Status : "조회 완료",
                    r.Model.Data == null ? "" : r.Warnings.Count.ToString(CultureInfo.InvariantCulture),
                    r.Model.Data?.WithoutHost.Count.ToString(CultureInfo.InvariantCulture) ?? "",
                    r.Compared ? r.Missing.Count.ToString(CultureInfo.InvariantCulture) : "", r.Source, r.Comparison
                }));
            for (var i = 0; i < reviews.Count; i++)
                WriteSheet(zip, i + 2, Headers, [34, 38, 15, 17, 35, 44, 18, 22, 15, 35, 24, 15, 72, 40], Rows(reviews[i]));
        });
    }

    private static string ReportPath(string? rulePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("호스트 절단 점검 룰셋 파일을 다시 선택하세요. 엑셀은 룰셋 폴더에 저장됩니다.");
        var timestamp = DateTime.Now.ToString("yyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, $"{timestamp}_호스트절단_점검결과.xlsx");
    }

    private static IEnumerable<string[]> Rows(OpeningHostReview review)
    {
        if (review.Model.Data == null) yield break;
        var warnings = review.Warnings.ToLookup(w => w.Element.ElementId, StringComparer.Ordinal);
        var unhosted = review.Model.Data.WithoutHost.Select(e => e.ElementId).ToHashSet(StringComparer.Ordinal);
        var current = review.Warnings.Select(w => w.Element).Concat(review.Model.Data.WithoutHost)
            .DistinctBy(e => e.ElementId).OrderBy(e => e.Category).ThenBy(e => e.Level).ThenBy(e => e.Type).ThenBy(e => e.ElementId);
        foreach (var element in current)
        {
            var warning = warnings[element.ElementId].FirstOrDefault();
            var noHost = unhosted.Contains(element.ElementId);
            var status = warning == null ? "호스트 참조 없음" : noHost ? "절단 경고 + 호스트 참조 없음" : "Revit 절단 경고";
            yield return Row(status, review.Model.Name, element, warning?.Description ?? "호스트 요소 및 호스트 면 참조 없음");
        }
        foreach (var element in review.Missing.OrderBy(e => e.Category).ThenBy(e => e.Level).ThenBy(e => e.Type))
            yield return Row("SA에만 있는 후보", review.Source, element, "A에 같은 고유 ID가 없습니다. 요소를 복사했다면 ID가 달라질 수 있습니다.");
    }

    private static string[] Row(string status, string model, OpeningHostElement e, string reason) =>
        [status, model, e.ElementId, e.Category, e.Family, e.Type, e.Mark, e.Level,
         e.HostId, e.HostType, e.Placement, e.ParentId, reason, e.UniqueId];

    private static void WriteSheet(ZipArchive zip, int index, string[] headers, int[] widths, IEnumerable<string[]> rows)
    {
        using var stream = zip.CreateEntry($"xl/worksheets/sheet{index}.xml", CompressionLevel.Optimal).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        WorkbookOutput.StartSheet(writer, widths);
        RoomReviewWorkbook.Row(writer, 1, headers, header: true);
        var row = 1;
        foreach (var values in rows) RoomReviewWorkbook.Row(writer, ++row, values);
        writer.Write($"</sheetData><autoFilter ref=\"A1:{RoomReviewWorkbook.ColumnName(headers.Length - 1)}{row}\"/></worksheet>");
    }
}
