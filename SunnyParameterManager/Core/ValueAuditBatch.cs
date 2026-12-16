namespace SunnyParameterManager.Core;

public static class ValueAuditBatch
{
    public static async Task<IReadOnlyList<ValueAuditModel>> Run(IEnumerable<string> roots,
        Func<string, Task<Response>> read, Action<string, ValueAuditModel> received,
        Func<bool> stopRequested, Func<Response, Task<bool>> recover)
    {
        var entries = new List<ValueAuditModel>();
        var byPath = new Dictionary<string, ValueAuditModel>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<ValueAuditModel>();
        var attempted = new HashSet<ValueAuditModel>();

        static string PathKey(string path) => Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        ValueAuditModel Track(string path, string name, string? parent, string issue = "")
        {
            var key = path.Length == 0 ? $"<확인불가>/{parent}/{name}" : PathKey(path);
            if (!byPath.TryGetValue(key, out var model))
            {
                model = new() { Name = name, Path = path, Issue = issue };
                entries.Add(model);
                byPath.Add(key, model);
                if (issue.Length == 0) pending.Enqueue(model);
            }
            if (parent == null) model.Selected = true;
            else model.Parents.Add(parent);
            return model;
        }

        foreach (var path in roots) Track(path, Path.GetFileName(path), null);
        while (!stopRequested() && pending.TryDequeue(out var candidate))
        {
            if (!attempted.Add(candidate)) continue;
            var original = candidate.Path;
            var model = candidate;
            Response response;
            try { response = await read(original); }
            catch (Exception ex)
            {
                response = new() { RequiresAttention = true, Message = "조회 응답 확인 실패: " + ex.Message };
            }
            if (response.Success && response.Snapshot?.ValueAudit is { } data &&
                response.Snapshot.CanonicalPath.Length > 0)
            {
                var canonical = PathKey(response.Snapshot.CanonicalPath);
                var key = response.Snapshot.CentralPath.Length > 0 ? PathKey(response.Snapshot.CentralPath) : canonical;
                if (byPath.TryGetValue(key, out var existing) && !ReferenceEquals(existing, model))
                {
                    existing.Selected |= model.Selected;
                    existing.Parents.UnionWith(model.Parents);
                    foreach (var alias in byPath.Where(p => ReferenceEquals(p.Value, model)).Select(p => p.Key).ToList())
                        byPath[alias] = existing;
                    entries.Remove(model);
                    model = existing;
                    attempted.Add(model);
                }
                byPath[key] = model;
                byPath[canonical] = model;
                model.Path = key;
                model.Name = Path.GetFileName(key);
                if (model.Data == null)
                {
                    model.Data = data;
                    model.Issue = "";
                    foreach (var link in data.Links) Track(link.Path, link.Name, model.Name, link.Issue);
                }
            }
            else
            {
                model.Issue = response.Message.Length > 0 ? response.Message : "결과에서 조회 자료를 확인할 수 없습니다.";
                if (response.Success) response.RequiresAttention = true;
            }
            if (response.Success && response.RequiresAttention && model.Data != null)
                model.Data.Issues.Add(response.Message.Length > 0 ? response.Message : "작업용 Revit의 문서 닫기를 확인해야 합니다.");
            received(original, model);
            if (stopRequested()) break;
            if ((response.RequiresAttention || response.ReadRestartRequired) && pending.Any(m => !attempted.Contains(m)))
                if (!response.CanRestartForRead || !await recover(response)) break;
        }
        return entries;
    }
}
