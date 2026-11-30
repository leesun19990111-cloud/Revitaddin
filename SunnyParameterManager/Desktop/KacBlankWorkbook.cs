using SunnyParameterManager.Core;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SunnyParameterManager.Desktop;

public static class KacBlankWorkbook
{
    public static string? Save(string rulePath, IEnumerable<KacBlankItem> findings)
    {
        var groups = findings.Distinct().GroupBy(r => r.ModelPath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count == 0) return null;
        var models = groups.Select(g => new ModelSnapshot { Path = g.Key, Title = g.First().Model }).ToList();
        const string summary = "미입력 요약";
        var names = RoomReviewWorkbook.SheetNames(models, summary);
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(rulePath))!, $"{DateTime.Now:yyMMdd}_KAC_미입력_사유.xlsx");
        return RoomReviewWorkbook.SaveStyled(path, [summary, .. names], zip =>
        {
            void Sheet(int index, string[] headers, int[] widths, IEnumerable<string[]> rows, int numeric = -1)
            {
                using var stream = zip.CreateEntry($"xl/worksheets/sheet{index}.xml", CompressionLevel.Optimal).Open();
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                TypePropertyReviewWorkbook.StartSheet(writer, widths);
                RoomReviewWorkbook.Row(writer, 1, headers, header: true);
                int number = 1;
                foreach (var values in rows)
                    RoomReviewWorkbook.Row(writer, ++number, values, numericColumn: numeric);
                writer.Write($"</sheetData><autoFilter ref=\"A1:{RoomReviewWorkbook.ColumnName(headers.Length - 1)}{number}\"/></worksheet>");
            }
            Sheet(1, ["모델 시트", "매개변수", "상태", "건수"], [43, 30, 37, 15],
                groups.SelectMany((g, i) => g.GroupBy(r => (r.Field, r.Condition)).OrderBy(c => c.Key.Field)
                    .ThenBy(c => c.Key.Condition).Select(c => new[] { names[i], c.Key.Field, c.Key.Condition,
                        c.Count().ToString(CultureInfo.InvariantCulture) })), 3);
            for (int i = 0; i < groups.Count; i++)
                Sheet(i + 2, ["모델명", "유형명", "범위", "요소 ID", "매개변수", "상태", "룰셋 기준값", "입력하지 못한 이유", "카테고리", "패밀리", "매개변수 식별자"],
                    [42, 52, 18, 18, 28, 35, 26, 96, 22, 32, 46],
                    groups[i].OrderBy(r => r.Type).ThenBy(r => r.Scope).ThenBy(r => r.ElementId.Length).ThenBy(r => r.ElementId)
                        .ThenBy(r => r.Field).Select(r => new[] { r.Model, r.Type, r.Scope, r.ElementId, r.Field,
                            r.Condition, r.Expected, r.Reason, r.Category, r.Family, r.ParameterKey }));
        });
    }
}
