using SunnyParameterManager.Core;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

public static class TypeCodeWorkbook
{
    public const string ReportFileName = "KAC_세자리_유형코드_점검결과.xlsx";
    private static readonly string[] Headers = ["모델 파일", "카테고리", "패밀리", "유형 요소 ID", "현재 유형명", "변경 후 유형명", "처리 상태"];

    public static string PathForRule(string? rulePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("유형 코드 보정 룰셋 파일을 다시 선택하세요. 엑셀은 같은 폴더에 저장됩니다.");
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, ReportFileName);
    }

    public static string Save(string path, IEnumerable<TypeCodeFinding> findings) =>
        SaveTable(path, "유형 코드 점검", Headers, [35, 20, 27, 18, 45, 45, 42],
            findings.Select(item => new[] { item.Model, item.Category, item.Family, item.ElementId, item.CurrentName, item.ProposedName, item.Status }));

    internal static string SaveTable(string path, string sheetName, string[] headers, int[] widths, IEnumerable<string[]> rows)
    {
        return WorkbookOutput.Save(path, [sheetName], zip =>
        {
            using var stream = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal).Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            WorkbookOutput.StartSheet(writer, widths);
            Row(writer, 1, headers);
            var rowNumber = 1;
            foreach (var row in rows)
                Row(writer, ++rowNumber, row);
            writer.Write("</sheetData>");
            if (rowNumber > 1) writer.Write($"<autoFilter ref=\"A1:{(char)('A' + headers.Length - 1)}{rowNumber}\"/>");
            writer.Write("</worksheet>");
        });
    }

    private static void Row(StreamWriter writer, int number, IReadOnlyList<string> values)
    {
        writer.Write($"<row r=\"{number}\">");
        for (var i = 0; i < values.Count; i++) WorkbookOutput.TextCell(writer, number, i, values[i]);
        writer.Write("</row>");
    }
}
