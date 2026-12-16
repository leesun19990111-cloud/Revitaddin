using SunnyParameterManager.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Xml;

namespace SunnyParameterManager.Desktop;

public static class ValueAuditWorkbook
{
    private const string Summary = "모델 요약";
    private const string Status = "조회 상태";
    private const int RowsPerSheet = 1_048_573;
    private static readonly StringComparer DisplayOrder = StringComparer.Create(CultureInfo.GetCultureInfo("ko-KR"), true);

    public static string PathForRule(string? rulePath)
    {
        if (string.IsNullOrWhiteSpace(rulePath) || !File.Exists(rulePath))
            throw new InvalidOperationException("값 검토 룰셋 파일을 다시 선택하세요. 엑셀은 룰셋과 같은 폴더에 저장합니다.");
        var stem = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(rulePath));
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, $"{DateTime.Now:yyMMdd}_{stem}.xlsx");
    }

    public static string Save(string path, IReadOnlyList<ValueAuditModel> models)
    {
        if (models.Count == 0) throw new InvalidOperationException("값을 검토할 모델이 없습니다.");
        var ordered = models.OrderByDescending(m => m.Selected).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var details = new List<(ValueAuditModel Model, int Offset, int Count)>();
        foreach (var model in ordered)
        {
            var count = model.HitCount ?? 0;
            if (count == 0) details.Add((model, 0, 0));
            for (int start = 0; start < count; start += RowsPerSheet)
                details.Add((model, start, Math.Min(RowsPerSheet, count - start)));
        }
        var names = RoomReviewWorkbook.SheetNames(details.Select(d => new ModelSnapshot { Title = d.Model.Name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)
            ? d.Model.Name[..^4] : d.Model.Name }).ToList(), Summary, Status);
        var firstTabs = details.Select((d, i) => (d, i)).Where(v => v.d.Offset == 0).ToDictionary(v => v.d.Model, v => names[v.i]);
        return RoomReviewWorkbook.SaveStyled(path, [Summary, .. names, Status], zip =>
        {
            using (var writer = Start(zip, 1, [57, 15, 15, 23], 1))
            {
                Row(writer, 1, ["중앙모델명", "객체 수", "발견 건수", "조회 상태"], header: true);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var m = ordered[i];
                    Row(writer, i + 2, [m.Name, m.ObjectCount, m.HitCount, m.Status], link: true, problem: m.Status == "완료" ? -1 : 3);
                }
                var complete = ordered.Where(m => m.Status == "완료").ToList();
                Row(writer, ordered.Count + 2, ["조회 완료 모델 합계", complete.Sum(m => (long?)m.ObjectCount) ?? 0L,
                    complete.Sum(m => (long?)m.HitCount) ?? 0L, $"{complete.Count:N0}개 모델"]);
                End(writer, $"A1:D{ordered.Count + 1}", ordered.Select((m, i) => ($"A{i + 2}", firstTabs[m], "A1")));
            }
            ValueAuditHit[] sortedHits = [];
            for (int i = 0; i < details.Count; i++)
            {
                var d = details[i];
                if (d.Offset == 0)
                    sortedHits = d.Model.Data?.Hits.OrderBy(h => h.Category, DisplayOrder)
                        .ThenBy(h => h.Field, DisplayOrder)
                        .ThenBy(h => h.Name, DisplayOrder)
                        .ThenBy(h => h.OwnerKey, StringComparer.Ordinal)
                        .ThenBy(h => h.FieldKey, StringComparer.Ordinal).ToArray() ?? [];
                var showCount = d.Model.Data?.NdScope == NdAuditScope.ModelTypes;
                int[] widths = [19, 22, 42, 18, 27, 61, 21, 34, 34, 68];
                using var writer = Start(zip, i + 2, showCount ? [.. widths, 12] : widths, 3);
                Row(writer, 1, ["← 모델 요약", d.Model.Name], link: true);
                Row(writer, 2, [d.Model.Status, d.Model.Issue.Length > 0 ? d.Model.Issue : d.Model.Data?.Issues.FirstOrDefault() ??
                    (d.Model.Data is { OutOfScope: true } ? "파일명의 모델 구분이 검토 범위 밖입니다." :
                        d.Count == 0 ? "조회 범위에서 일치하는 값 없음" : $"객체 {d.Model.ObjectCount:N0}개 · 발견 {d.Model.HitCount:N0}건"),
                    "조회 범위는 ‘조회 상태’ 시트에서 확인"], wrap: 1);
                object?[] headers = ["구분", "카테고리", "객체명 · 상위 대상", "요소 ID", "발견 항목", "원본 값",
                    "일치 구분", "위치 · 사용", "항목 식별자", "대상 설명"];
                Row(writer, 3, showCount ? [.. headers, "개수"] : headers, header: true);
                for (int j = 0; j < d.Count; j++)
                {
                    var h = sortedHits[d.Offset + j];
                    object?[] cells = [h.Kind, h.Category, h.Name, h.ElementId, h.Field, h.Value, h.MatchKind, h.Context, h.FieldKey, h.Description];
                    Row(writer, j + 4, showCount ? [.. cells, h.PlacementCount] : cells,
                        problem: 5, wrap: 5, secondWrap: 9);
                }
                End(writer, $"A3:{(showCount ? "K" : "J")}{d.Count + 3}", [("A1", Summary, "A1")]);
            }
            using (var writer = Start(zip, details.Count + 2, [50, 43, 17, 92], 2))
            {
                Row(writer, 1, ["← 모델 요약"], link: true);
                Row(writer, 2, ["중앙모델명", "연결", "조회 상태", "이유 · 범위"], header: true);
                int number = 2;
                foreach (var m in ordered)
                {
                    var issues = m.Data?.Issues.Count > 0 ? (IEnumerable<string>)m.Data.Issues :
                        [m.Issue.Length > 0 ? m.Issue : m.Data == null ? "작업 중지 또는 연결 확인 후 다시 조회" :
                         "프로젝트 RVT에서 읽을 수 있는 이름·값 검사"];
                    foreach (var issue in issues)
                        Row(writer, ++number, [m.Name, m.Connection, m.Status, issue], problem: m.Status == "완료" ? -1 : 2, wrap: 3);
                    if (m.Data != null)
                        foreach (var note in m.Data.CoverageNotes)
                            Row(writer, ++number, [m.Name, m.Connection, "검사 범위", note], wrap: 3);
                }
                End(writer, $"A2:D{number}", [("A1", Summary, "A1")]);
            }
        });
    }

    private static StreamWriter Start(ZipArchive zip, int sheet, int[] widths, int headerRow)
    {
        var writer = new StreamWriter(zip.CreateEntry($"xl/worksheets/sheet{sheet}.xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write($"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"{headerRow}\" topLeftCell=\"A{headerRow + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
        for (int i = 0; i < widths.Length; i++)
            writer.Write($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{widths[i]}\" customWidth=\"1\"/>");
        writer.Write("</cols><sheetData>");
        return writer;
    }

    private static void Row(StreamWriter writer, int number, object?[] values, bool header = false, bool link = false,
        int problem = -1, int wrap = -1, int secondWrap = -1)
    {
        writer.Write($"<row r=\"{number}\">");
        for (int i = 0; i < values.Length; i++)
        {
            var reference = RoomReviewWorkbook.ColumnName(i) + number;
            var style = header ? 2 : i == wrap || i == secondWrap ? (i == problem ? 7 : 8) :
                i == problem ? 1 : link && i == 0 ? 6 : number % 2 == 0 ? 3 : 0;
            if (values[i] is int or long)
                writer.Write($"<c r=\"{reference}\" s=\"{style}\" t=\"n\"><v>{Convert.ToString(values[i], CultureInfo.InvariantCulture)}</v></c>");
            else
                writer.Write($"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(values[i] as string ?? "—")}</t></is></c>");
        }
        writer.Write("</row>");
    }

    private static string Escape(string text)
    {
        const string cut = " … [셀 길이 한도 · 전체 값은 조회 기록]";
        if (text.Length > 32767)
        {
            var end = 32767 - cut.Length;
            if (char.IsHighSurrogate(text[end - 1])) end--;
            text = text[..end] + cut;
        }
        var valid = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            if (!rune.IsBmp || XmlConvert.IsXmlChar((char)rune.Value)) valid.Append(rune);
        return SecurityElement.Escape(valid.ToString())!;
    }

    private static void End(StreamWriter writer, string filter, IEnumerable<(string Cell, string Target, string Address)> links)
    {
        writer.Write($"</sheetData><autoFilter ref=\"{filter}\"/><hyperlinks>");
        foreach (var (cell, target, address) in links)
            writer.Write($"<hyperlink ref=\"{cell}\" location=\"{Escape("'" + target.Replace("'", "''") + "'!" + address)}\"/>");
        writer.Write("</hyperlinks></worksheet>");
    }
}
