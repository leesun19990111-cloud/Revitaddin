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

    public static string Save(string? rulePath, IReadOnlyList<OpeningHostReview> reviews)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("호스트 절단 점검 룰셋 파일을 다시 선택하세요. 엑셀은 룰셋 폴더에 저장됩니다.");
        var timestamp = DateTime.Now.ToString("yyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, $"{timestamp}_호스트절단_점검결과.xlsx");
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
