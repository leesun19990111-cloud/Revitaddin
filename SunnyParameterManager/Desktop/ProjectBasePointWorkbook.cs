using SunnyParameterManager.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

// 선택 모델당 한 행으로 활성 공유대지의 프로젝트·측량 기준점 값을 각각 기록한다.
public static class ProjectBasePointWorkbook
{
    public const string ReportFileName = "프로젝트기준점_공유대지_점검결과.xlsx";
    private static readonly string[] Headers =
    [
        "모델 파일", "활성 공유대지", "북/남 (mm)", "동/서 (mm)",
        "높이 (mm)", "진북각도 (°)", "상태"
    ];
    private static readonly string[] SurveyHeaders =
    [
        "모델 파일", "활성 공유대지", "북/남 (mm)", "동/서 (mm)",
        "높이 (mm)", "상태"
    ];

    public static string PathForRule(string? rulePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("프로젝트 기준점 점검 룰셋 파일을 다시 선택하세요. 엑셀은 그 룰셋과 같은 폴더에 저장됩니다.");
        var date = DateTime.Today.ToString("yyMMdd", CultureInfo.InvariantCulture);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, $"{date}_{ReportFileName}");
    }

    public static string Save(string path, IEnumerable<ModelSnapshot> models)
    {
        var rows = models.ToList();
        if (rows.Any(m => m.ProjectBasePointAudit == null))
            throw new InvalidOperationException("프로젝트 기준점을 읽지 못한 모델이 있습니다. 해당 파일을 다시 조회하세요.");
        return WorkbookOutput.Save(path, ["기준점 점검", "측량 기준점"], zip =>
        {
            WriteSheet(zip, "xl/worksheets/sheet1.xml", rows, false);
            WriteSheet(zip, "xl/worksheets/sheet2.xml", rows, true);
        }, Styles);
    }

    // 숫자는 실제 숫자 셀로 유지하고 표시 자릿수만 지정한다.
    private const string Styles = "<?xml version=\"1.0\" encoding=\"utf-8\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"1\"><font><sz val=\"11\"/><name val=\"맑은 고딕\"/></font></fonts><fills count=\"1\"><fill><patternFill patternType=\"none\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"3\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/><xf numFmtId=\"2\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>";

    private static void WriteSheet(ZipArchive zip, string entryName, List<ModelSnapshot> rows, bool survey)
    {
        var headers = survey ? SurveyHeaders : Headers;
        using var sheetStream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        using var xml = new StreamWriter(sheetStream, new UTF8Encoding(false));
        WorkbookOutput.StartSheet(xml, survey ? new[] { 38, 28, 18, 18, 18, 52 } : new[] { 38, 28, 18, 18, 18, 20, 52 });
        xml.Write("<row r=\"1\">");
        for (var c = 0; c < headers.Length; c++) WorkbookOutput.TextCell(xml, 1, c, headers[c]);
        xml.Write("</row>");
        for (var i = 0; i < rows.Count; i++)
        {
            var model = rows[i];
            var audit = model.ProjectBasePointAudit!;
            var row = i + 2;
            xml.Write($"<row r=\"{row}\">");
            WorkbookOutput.TextCell(xml, row, 0, Path.GetFileName(model.Path));
            WorkbookOutput.TextCell(xml, row, 1, audit.SiteName);
            NumberCell(xml, row, 2, survey ? audit.SurveyNorthSouthMillimeters : audit.NorthSouthMillimeters, 1);
            NumberCell(xml, row, 3, survey ? audit.SurveyEastWestMillimeters : audit.EastWestMillimeters, 1);
            NumberCell(xml, row, 4, survey ? audit.SurveyElevationMillimeters : audit.ElevationMillimeters, 1);
            if (survey) WorkbookOutput.TextCell(xml, row, 5, audit.SurveyStatus);
            else
            {
                NumberCell(xml, row, 5, audit.TrueNorthDegrees, 2);
                WorkbookOutput.TextCell(xml, row, 6, audit.Status);
            }
            xml.Write("</row>");
        }
        xml.Write("</sheetData>");
        if (rows.Count > 0) xml.Write($"<autoFilter ref=\"A1:{(char)('A' + headers.Length - 1)}{rows.Count + 1}\"/>");
        xml.Write("</worksheet>");
    }

    private static void NumberCell(StreamWriter xml, int row, int col, double? value, int style)
    {
        if (value is not { } number || !double.IsFinite(number)) return;
        xml.Write($"<c r=\"{(char)('A' + col)}{row}\" s=\"{style}\"><v>{number.ToString("0.##", CultureInfo.InvariantCulture)}</v></c>");
    }
}
