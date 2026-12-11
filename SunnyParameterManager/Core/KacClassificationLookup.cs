using System.Globalization;

namespace SunnyParameterManager.Core;

internal sealed class KacClassificationLookup(IEnumerable<KacClassification> rows, bool useParent, bool useNearest, string missingValue)
{
    private readonly Dictionary<string, KacClassification> _exact = rows.ToDictionary(row => row.Code, StringComparer.Ordinal);
    private readonly ILookup<string, KacClassification>? _byPrefix = useNearest ? rows.ToLookup(row => row.Code[..2], StringComparer.Ordinal) : null;
    private readonly Dictionary<(string Code, bool IsKbims), (string? Value, string Basis)> _resolved = [];
    private readonly Dictionary<string, KacClassification?> _legacyNearest = new(StringComparer.Ordinal);

    internal (string? Value, string Basis) Kbims(string code) => Resolve(code, isKbims: true);
    internal (string? Value, string Basis) Procurement(string code) => Resolve(code, isKbims: false);

    private (string? Value, string Basis) Resolve(string code, bool isKbims)
    {
        if (code.Length == 0) return (null, "유형 코드를 확인할 수 없습니다.");
        var key = (code, isKbims);
        if (_resolved.TryGetValue(key, out var resolved)) return resolved;
        var field = isKbims ? "KBIMS-부위코드" : "조달청표준공사코드";
        var prefix = code[..2];
        var number = CodeNumber(code);
        if (useParent)
        {
            string previous = "";
            // 끝 자리부터 하나씩 0으로 내려 각 항목의 상위 분류를 찾는다.
            for (int unit = 1; unit <= 10000; unit *= 10)
            {
                var candidate = prefix + (number / unit * unit).ToString("D4", CultureInfo.InvariantCulture);
                if (candidate == previous) continue;
                previous = candidate;
                if (_exact.TryGetValue(candidate, out var parent) && !string.IsNullOrWhiteSpace(Value(parent)))
                    return _resolved[key] = (Value(parent), Source(parent, "상위 분류"));
            }
            var nearest = _byPrefix?[prefix].Where(row => !string.IsNullOrWhiteSpace(Value(row))).MinBy(Distance);
            if (nearest != null) return _resolved[key] = (Value(nearest), Source(nearest, "같은 분류 최근접"));
            var reason = $"분류표의 {code}와 상위 분류에서 {field} 기준값을 확인할 수 없습니다.";
            return _resolved[key] = missingValue.Length > 0 ? (missingValue, reason + " ND로 입력") : (null, reason);
        }

        if (!_exact.TryGetValue(code, out var row) && _byPrefix != null && !_legacyNearest.TryGetValue(code, out row))
            _legacyNearest[code] = row = _byPrefix[prefix].Where(item => !string.IsNullOrWhiteSpace(item.Kbims) &&
                !string.IsNullOrWhiteSpace(item.Procurement)).MinBy(Distance);
        if (row == null)
            return _resolved[key] = (null, _byPrefix == null ? $"분류표에 유형 코드 {code}가 없습니다." :
                $"분류표에 유형 코드 {code} 및 두 기준값이 있는 같은 {prefix} 분류 행이 없습니다.");
        var value = Value(row);
        var cell = isKbims ? row.KbimsSource : row.ProcurementSource;
        return _resolved[key] = (value, string.IsNullOrWhiteSpace(value)
            ? $"분류표의 {code} 행에 {(isKbims ? "KBIMS" : "조달청")} 값이 없습니다. {cell}".TrimEnd()
            : row.Code == code ? Source(row, "") : $"미등록 {code} → 최근접 {row.Code} · {Cell(row, isKbims ? "KBIMS" : "조달청")}");

        string Value(KacClassification item) => isKbims ? item.Kbims : item.Procurement;
        (int, int) Distance(KacClassification item)
        {
            var candidate = CodeNumber(item.Code);
            return (Math.Abs(candidate - number), candidate);
        }
        string Cell(KacClassification item, string label)
        {
            var cell = isKbims ? item.KbimsSource : item.ProcurementSource;
            return string.IsNullOrWhiteSpace(cell) ? $"분류표 {item.Code} · {label}" : cell;
        }
        string Source(KacClassification item, string relationship)
        {
            var cell = Cell(item, useParent ? field : isKbims ? "KBIMS" : "조달청");
            return item.Code == code ? cell : $"{code} → {relationship} {item.Code} · {cell}";
        }
    }

    private static int CodeNumber(string code) => int.Parse(code.AsSpan(2), CultureInfo.InvariantCulture);
}
