using SunnyParameterManager.Core;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

// 읽기 전용 재료 점검 결과를 외부 라이브러리 없이 표준 XLSX로 기록한다.
public static class MaterialAuditWorkbook
{
    private static readonly string[] Headers =
    [
        "모델 파일", "카테고리", "패밀리", "유형명", "유형 요소 ID", "문제", "확인 범위",
        "재료 매개변수·층", "현재 재료명", "배치 요소 수", "예시 요소 ID", "상세"
    ];
    public const string ReportFileName = "KAC_재료_유형인스턴스_점검결과.xlsx";

    public static string PathForRule(string rulePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("재료 점검 룰셋 파일을 다시 선택하세요. 엑셀은 그 룰셋과 같은 폴더에 저장됩니다.");
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, ReportFileName);
    }

    public static string Save(string path, IEnumerable<MaterialAuditItem> items)
    {
        var rows = items.ToList();
        return WorkbookOutput.Save(path, ["재료 점검"], zip => WriteSheet(zip, rows), Styles);
    }

    private const string Styles = "<?xml version=\"1.0\" encoding=\"utf-8\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"맑은 고딕\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"맑은 고딕\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF285C85\"/><bgColor indexed=\"64\"/></patternFill></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"1\" borderId=\"0\" xfId=\"0\" applyFill=\"1\" applyFont=\"1\"/></cellXfs></styleSheet>";

    private static void WriteSheet(ZipArchive zip, List<MaterialAuditItem> rows)
    {
        using var sheetStream = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal).Open();
        using var xml = new StreamWriter(sheetStream, new UTF8Encoding(false));
        WorkbookOutput.StartSheet(xml, new[] { 35, 19, 28, 38, 16, 24, 21, 28, 30, 17, 18, 55 });
        xml.Write("<row r=\"1\">");
        for (var c = 0; c < Headers.Length; c++) Cell(xml, 1, c, Headers[c], true);
        xml.Write("</row>");
        for (var i = 0; i < rows.Count; i++)
        {
            var item = rows[i];
            var issue = item.Issue == "KAC- 이외 재료" && item.Material.Length > 0 ? $"{item.Issue}: {item.Material}" : item.Issue;
            var values = new[] { item.Model, item.Category, item.Family, item.TypeName, item.TypeId, issue,
                item.Scope, item.Slot, item.Material, item.ElementCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                item.ExampleElementId, item.Detail };
            xml.Write($"<row r=\"{i + 2}\">");
            for (var c = 0; c < values.Length; c++) Cell(xml, i + 2, c, values[c], false);
            xml.Write("</row>");
        }
        xml.Write("</sheetData>");
        if (rows.Count > 0) xml.Write($"<autoFilter ref=\"A1:L{rows.Count + 1}\"/>");
        xml.Write("</worksheet>");
    }

    private static void Cell(StreamWriter xml, int row, int column, string? value, bool header)
    {
        if (!header && column == 9 && int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var count))
        {
            xml.Write($"<c r=\"{(char)('A' + column)}{row}\"><v>{count}</v></c>");
            return;
        }
        WorkbookOutput.TextCell(xml, row, column, value, header ? 1 : null);
    }
}
