using SunnyParameterManager.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

public static class RoomFinishMissingWorkbook
{
    private const string Summary = "모델 요약";
    private static readonly string[] SummaryHeaders =
        ["모델명", "마감표 시트", "마감표 행 수", "배치 룸", "실명 미확인 룸", "미확인 행 수", "검토 상태"];
    private static readonly string[] DetailHeaders =
        ["마감표 원본", "시트", "원본 행", "마감표 층", "도면 실번호", "마감표 실명", "확인 결과", "모델에서 찾은 유사 실명·층"];

    public static string? SaveForRule(string? rulePath, IReadOnlyList<RoomFinishModelReview> reviews)
    {
        var withFindings = reviews.Where(m => m.Missing.Count > 0).ToList();
        if (withFindings.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("미확인 실명 엑셀을 저장할 원본 룰셋을 다시 불러오세요.");

        var destination = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!,
            $"{DateTime.Now:yyMMdd}_마감표_모델에서_못찾은_실명.xlsx");
        var names = RoomReviewWorkbook.SheetNames(withFindings.Select(m => new ModelSnapshot { Title = Path.GetFileNameWithoutExtension(m.Model) })
            .ToList(), Summary);
        return RoomReviewWorkbook.SaveStyled(destination, [Summary, .. names], zip =>
        {
            WriteSheet(zip, 1, SummaryHeaders, [53, 49, 14, 13, 19, 17, 31],
                reviews.Select(m => new[] { m.Model, m.Sheet, Number(m.SourceRows), Number(m.PlacedRooms),
                    Number(m.UnnamedRooms), Number(m.Missing.Count), m.Status }), 2, 4);
            for (int i = 0; i < withFindings.Count; i++)
                WriteSheet(zip, i + 2, DetailHeaders, [41, 46, 12, 23, 19, 37, 22, 92],
                    withFindings[i].Missing.OrderBy(x => x.Row).Select(x => new[]
                    {
                        x.Source, x.Sheet, Number(x.Row), x.Floor, x.Number, x.Name, x.Reason, x.RelatedRooms
                    }), 2, 1);
        });
    }

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static void WriteSheet(ZipArchive zip, int sheet, string[] headers, int[] widths, IEnumerable<string[]> rows,
        int numericColumn, int numericCount)
    {
        using var output = zip.CreateEntry($"xl/worksheets/sheet{sheet}.xml", CompressionLevel.Optimal).Open();
        using var writer = new StreamWriter(output, new UTF8Encoding(false));
        writer.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews>" +
            "<sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
        for (int i = 0; i < widths.Length; i++)
            writer.Write($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{widths[i]}\" customWidth=\"1\"/>");
        writer.Write("</cols><sheetData>");
        var rowNumber = 1;
        RoomReviewWorkbook.Row(writer, rowNumber, headers, header: true);
        foreach (var row in rows)
            RoomReviewWorkbook.Row(writer, ++rowNumber, row, numericColumn: numericColumn, numericColumnCount: numericCount);
        writer.Write($"</sheetData><autoFilter ref=\"A1:{RoomReviewWorkbook.ColumnName(headers.Length - 1)}{rowNumber}\"/></worksheet>");
    }
}
