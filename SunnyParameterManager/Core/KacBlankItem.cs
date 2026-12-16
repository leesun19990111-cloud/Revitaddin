namespace SunnyParameterManager.Core;

public sealed record KacBlankItem(string ModelPath, string Model, string Category, string Family, string Type,
    string Scope, string ElementId, string Field, string ParameterKey, string Key, string Expected, string Condition,
    string Reason, bool Planned)
{
    public static bool IsBlank(ParameterRow row) => !row.HasValue ||
        string.IsNullOrWhiteSpace(row.Raw) && string.IsNullOrWhiteSpace(row.Display);

    internal static KacBlankItem From(ParameterRow row, string field, string? expected, string condition,
        string reason, string key, bool planned) =>
        new(row.ModelPath, row.ModelTitle, row.Category, row.Family, row.TypeName, row.Scope,
            row.ElementId, field, key.Length == 0 ? "" : row.ParameterKey, key, expected ?? "", condition, reason, planned);

    // 저장 전 검토에서 공란이었던 필드만 대조한다. 성공·중앙 동기화가 확정된 입력은 제외한다.
    public static IEnumerable<KacBlankItem> AfterApply(IEnumerable<KacBlankItem> reviewed,
        IReadOnlyDictionary<string, ValueEdit> approved, IReadOnlyDictionary<string, Response?> outcomes)
    {
        foreach (var item in reviewed)
        {
            if (!approved.TryGetValue(item.Key, out var edit))
            {
                yield return item.Planned ? item with { Reason = "이번 적용 목록에 포함되지 않았습니다. " + item.Reason } : item;
                continue;
            }
            if (!outcomes.TryGetValue(item.ModelPath, out var response))
                yield return item with { Reason = "이 모델의 적용을 시작하지 않았습니다. " + item.Reason };
            else if (response == null || !(response.Success || response.CentralSynchronized) && response.RequiresAttention)
                yield return item with { Condition = "반영 확인 필요 (조회 시 공란)", Reason = response?.Message is { Length: > 0 } why ? why : "저장 결과를 수신하지 못했습니다. 모델을 다시 조회하세요." };
            else if (!response.Success && !response.CentralSynchronized)
                yield return item with { Reason = "모델 적용 실패 · " + response.Message };
            else if (string.IsNullOrWhiteSpace(edit.Mode == "원시값" ? edit.RawValue : edit.Value))
                yield return item with { Reason = "최종 적용 목록에서 빈 값으로 지정했습니다." };
        }
    }
}
