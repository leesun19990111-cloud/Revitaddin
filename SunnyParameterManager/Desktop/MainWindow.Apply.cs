using SunnyParameterManager.Core;
using System.IO;
using System.Windows;

namespace SunnyParameterManager.Desktop;

public partial class MainWindow
{
    private async void ApplyChanges(object sender, RoutedEventArgs e)
    {
        if (_loadedRules?.ValueAudit != null) return;
        if (_loadedRules?.ProjectParameterTransfer == true) { await ApplyProjectParameterTransfer(); return; }
        if (_loadedRules?.OpeningHostAudit == true) return;
        if (_loadedRules?.RebuildCentral == true) { await ApplyCentralRebuild(); return; }
        if (_busy || _sample || _additionalRules.Count > 0 && !_batchReviewed || _loadedRules?.MaterialAudit == true || _loadedRules?.ProjectBasePointAudit == true || _loadedRules?.RoomReview == true || _loadedRules?.TypePropertyReview != null || _edits.Count == 0) return;
        if (_worker.NeedsAttention) return;
        var approvedEdits = ApplicableEdits().ToList();
        if (approvedEdits.Count == 0) return;
        var groups = approvedEdits.GroupBy(e => e.Original.ModelPath).ToList();
        var snapshots = groups.Select(g => _models.Single(m => m.Path == g.Key).Snapshot!).ToList();
        try { ValidateRemovalApproval(snapshots, approvedEdits); ValidateCleanupApproval(snapshots, approvedEdits); }
        catch (Exception ex) { StatusText.Text = ex.Message; MessageBox.Show(this, ex.Message, "적용 전 검증", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        MainTabs.SelectedIndex = 1;
        var estimateRows = groups.SelectMany(g => g).Where(e => e.RoomEstimate != null).ToList();
        var local = groups.Any(g => _models.Single(m => m.Path == g.Key).Snapshot?.Kind == "로컬");
        var summary = string.Join("\n", groups.Select(g =>
        {
            int deletions = g.Count(e => e.DeleteUnplacedRoom);
            return $"{Path.GetFileName(g.Key)}: {g.Count() - deletions:N0}건" +
                (deletions > 0 ? $" · 미배치 룸 삭제 {deletions:N0}개" : "");
        }));
        var details = summary +
            (_edits.Count > approvedEdits.Count ? $"\n\n재조회가 필요한 변경 예정 {_edits.Count - approvedEdits.Count:N0}건은 이번 작업에서 보류합니다." : "") +
            "\n\n그룹 제한 항목은 변경 목록에서 제외하며 현재 값을 유지합니다. ‘그룹 제한 항목’ 탭을 검토한 뒤 진행하세요. 그룹 해제나 매개변수 설정 변경은 하지 않습니다." +
            "\n\n작업공유 모델은 중앙 동기화 후 현재 사용자의 차용 요소·모든 작업세트 소유권을 반환합니다. 같은 모델을 다른 Revit/로컬에서 편집 중이면 먼저 그 작업을 동기화하고 닫으세요. 반환 확인 실패 시 나머지 모델은 중단합니다." +
            "\n\n모델별 순차 처리이며 여러 모델을 한 번에 되돌릴 수 없습니다. 유형 값은 그 유형을 사용하는 모든 요소에 영향을 줍니다. 작업세트/치수/재료 변경은 모델 동작에 영향을 줄 수 있습니다.\n운영 모델 적용 전 별도 테스트 중앙에서 검증해 주세요." +
            (local ? "\n\n주의: 기존 로컬에 저장된 다른 미동기화 작업도 중앙에 함께 반영됩니다." : "") +
            (estimateRows.Count > 0 ? $"\n\n추정으로 정한 용도·공간분류코드 임시값 {estimateRows.Count:N0}건이 포함되어 있습니다." : "") +
            (approvedEdits.Any(v => v.DeleteUnplacedRoom) ? "\n\n미배치 룸 삭제 항목을 적용하면 룸 요소와 그 정보가 모델 및 일람표에서 영구 삭제됩니다." : "") +
            (approvedEdits.Any(v => v.DefinitionFix?.Action == SpecRulePlanner.ActionRemove) ? "\n\n삭제 전용: " + string.Join(" · ", approvedEdits.Select(v => v.Original.Name).Distinct()) +
                "\n정확한 이름이며 프로젝트 정보에만 연결된 항목을 삭제합니다. 삭제 항목의 값은 다른 매개변수로 옮기지 않습니다. 건축물번호와 다른 카테고리에도 연결된 구조는 유지합니다. 삭제 전 복구 사본을 보관합니다." :
                approvedEdits.Any(v => v.DefinitionFix != null) ? $"\n\n매개변수 정의 정리 {approvedEdits.Count(v => v.DefinitionFix != null):N0}건(그룹·카테고리·유형/인스턴스·공유 매개변수 추가·중복 병합). 중복 병합은 값을 기준 매개변수로 옮긴 뒤 이전 매개변수 연결을 제거하며, 같은 요소에 다른 값이 있으면 그 모델 전체를 보류합니다. 확정 후 값 보존을 다시 검사합니다." : "") +
            (approvedEdits.Any(v => v.AddParameter != null) ? $"\n\n매개변수 추가: {approvedEdits.Where(v => v.AddParameter != null).Select(v => v.Original.ModelPath).Distinct().Count():N0}개 모델의 프로젝트 정보에 공유 매개변수 ‘{string.Join("·", approvedEdits.Where(v => v.AddParameter != null).Select(v => v.AddParameter!.Name).Distinct())}’를 새로 추가한 뒤 값을 입력합니다(다른 모델과 같은 GUID·그룹)." : "");
        if (new ApplyConfirmationWindow(this, groups.Count, details).ShowDialog() != true) return;
        await Run(async () =>
        {
            var reports = KacReportRules().Where(r => r.Path != null).ToDictionary(r => r.Path!, r =>
                _models.Where(m => m.Snapshot is { RequiresRequery: false })
                    .SelectMany(m => m.Snapshot!.KacBlankReviews?.GetValueOrDefault(r.Path!) ?? []).ToList(), StringComparer.OrdinalIgnoreCase);
            var outcomes = new Dictionary<string, Response?>(StringComparer.OrdinalIgnoreCase);
            MainTabs.SelectedIndex = 2;
            int completed = 0;
            var estimateStatuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                await _worker.Connect(RevitPathBox.Text.Trim());
                foreach (var group in groups)
                {
                    if (_stopRequested) { ReportBox.AppendText($"사용자 중지로 나머지 {groups.Count - groups.IndexOf(group)}개 모델은 처리하지 않았습니다. 변경 예정은 유지합니다.\n"); break; }
                    var item = _models.Single(m => m.Path == group.Key);
                    var snapshot = item.Snapshot ?? throw new InvalidOperationException("대상 모델을 다시 조회하세요.");
                    estimateStatuses[group.Key] = "반영 여부 확인 필요";
                    outcomes[group.Key] = null;
                    var result = await _worker.Send(new Request { Operation = "적용", Path = item.Path, Identity = snapshot.Identity, CanonicalPath = snapshot.CanonicalPath, Confirmed = true, LocalChangesConfirmed = local, Edits = group.ToList(), CleanupRules = group.Any(e => e.KacCleanup) ? _loadedRules : null });
                    outcomes[group.Key] = result;
                    estimateStatuses[group.Key] = result.Success ? "임시값 적용 완료" :
                        result.RequiresAttention ? "반영 여부 확인 필요" : "미반영 · 적용 실패";
                    ReportBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] {item.Title}\n{result.Stage} · {result.Message}\n작업/복구 경로: {result.RecoveryPath}\n변경 전 파일 백업: {result.BackupPath}\n");
                    if (result.Success)
                    {
                        foreach (var edit in group) _edits.Remove(edit.Original.Key);
                        item.Status = "반영 완료 · 재조회 필요"; item.Snapshot = null; completed++;
                    }
                    else
                    {
                        snapshot.RequiresRequery = true;
                        item.Status = result.RequiresAttention ? "반영 여부 확인 필요" : "적용 실패 · 원인 확인 후 재조회";
                        ReportBox.AppendText("같은 변경 재실행을 차단했습니다. 원본의 원인을 확인한 뒤 ‘다시 조회’에서 이 파일만 새로 준비하세요. 기존 변경 목록은 검토/작업 저장용으로 유지합니다.\n");
                    }
                    if (!result.Success || result.RequiresAttention)
                    {
                        var remaining = groups.Count - groups.IndexOf(group) - 1;
                        if (!_stopRequested && remaining > 0 && ApplyContinuation.CanOffer(result) && !_worker.NeedsAttention &&
                            MessageBox.Show(this, $"{item.Title}\n{result.Message}\n\n이 파일은 변경 시작 전에 중단되었고 작업 문서는 닫혔습니다. " +
                                $"실패한 파일은 재시도하지 않고, 처음 승인한 나머지 {remaining}개 모델의 변경을 계속 적용할까요?\n" +
                                "실패 파일의 변경 예정은 보관하며 원인 해결 후 다시 조회해야 합니다.", "나머지 모델 계속 적용", MessageBoxButton.YesNo,
                                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                        { ReportBox.AppendText("사용자 승인으로 실패 파일을 제외하고 나머지 모델을 계속 처리합니다.\n"); continue; }
                        ReportBox.AppendText($"나머지 {groups.Count - groups.IndexOf(group) - 1}개 모델은 처리하지 않았습니다.\n"); break;
                    }
                }
                RefreshFields(); StatusText.Text = (_stopRequested ? "중지 요청 처리 종료 · " : "") + $"완료 {completed}/{groups.Count}개 모델 · 처리 결과를 확인하세요. 성공한 모델은 다시 조회할 수 있습니다.";
            }
            finally
            {
                if (reports.Count > 0)
                {
                    var approved = approvedEdits.ToDictionary(e => e.Original.Key);
                    foreach (var (rulePath, items) in reports)
                    {
                        if (items.Count == 0) continue;
                        try
                        {
                            var path = KacBlankWorkbook.Save(rulePath, KacBlankItem.AfterApply(items, approved, outcomes));
                            ReportBox.AppendText(path == null ? "\nKAC 미입력 확인 대상이 없습니다.\n" : "\nKAC 미입력 사유 엑셀 · " + path + "\n");
                        }
                        catch (Exception ex) { ReportBox.AppendText($"\nKAC 미입력 엑셀 저장 실패 · {rulePath} · {ex.Message}\n"); }
                    }
                }
                if (estimateRows.Count > 0)
                {
                    var estimates = estimateRows.Select(e => e.RoomEstimate! with
                    {
                        Status = estimateStatuses.GetValueOrDefault(e.Original.ModelPath, "미처리")
                    }).ToList();
                    string folder = RoomEstimateFolder() ?? _worker.SessionFolder;
                    try
                    {
                        var path = RoomEstimateWorkbook.Save(folder, estimates);
                        ReportBox.AppendText("\n용도·공간분류코드 임시값 적용 결과 엑셀: " + path + "\n");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        ReportBox.AppendText("\n임시값 적용 결과 엑셀 저장 실패: " + ex.Message + "\n");
                        foreach (var estimate in estimates)
                            ReportBox.AppendText($"{estimate.Model} / 룸 {estimate.ElementId} · {estimate.Field} {estimate.Proposed} · {estimate.Status}\n");
                    }
                }
            }
        });
    }

    private async Task ApplyProjectParameterTransfer()
    {
        if (_busy || !_transferReviewed || _sample || _transferSource?.Snapshot?.Definitions == null || _worker.NeedsAttention) return;
        var source = _transferSource;
        var eligible = _transferPlans.ToList();
        if (eligible.Count == 0) return;
        if (SourceCombo.SelectedItem != source || eligible.Any(p => p.Snapshot?.Definitions == null || p.Snapshot.RequiresRequery))
        { InvalidateProjectTransfer(); MessageBox.Show(this, "기준 또는 대상 조회가 바뀌었습니다. 다시 ‘룰셋 변경 검토’를 누르세요."); return; }
        var message = $"기준 파일: {source.Title}\n전송 대상: {eligible.Count:N0}개 모델\n\n" +
            "각 대상에서 Revit 기본 '프로젝트 표준 전송'을 실행합니다. 기준 파일을 선택하고 '모두 선택 안 함' 뒤 '프로젝트 매개변수'만 체크합니다. 완료 뒤 저장·중앙 동기화합니다.";
        if (MessageBox.Show(this, message, "Revit 기본 프로젝트 표준 전송", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async () =>
        {
            await _worker.Connect(RevitPathBox.Text.Trim());
            MainTabs.SelectedIndex = 2;
            var sourceSnapshot = source.Snapshot ?? throw new InvalidOperationException("기준 파일을 다시 조회하세요.");
            int completed = 0;
            bool cleanupAttention = false;
            try
            {
                foreach (var target in eligible)
                {
                    if (_stopRequested) { ReportBox.AppendText($"작업중지: 남은 {eligible.Count - completed:N0}개 모델은 처리하지 않았습니다.\n"); break; }
                    var snapshot = target.Snapshot ?? throw new InvalidOperationException("대상 파일을 다시 조회하세요: " + target.Title);
                    var result = await _worker.Send(new Request
                    {
                        Operation = "프로젝트 매개변수 전송", Path = target.Path, CanonicalPath = snapshot.CanonicalPath,
                        Identity = snapshot.Identity, Confirmed = true, LocalChangesConfirmed = snapshot.Kind == "로컬",
                        TransferSource = sourceSnapshot, TransferTargetDefinitions = snapshot.Definitions
                    });
                    ReportBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] {target.Title}\n{result.Stage} · {result.Message}\n작업/복구 경로: {(result.RecoveryPath.Length == 0 ? "임시 사본 정리됨" : result.RecoveryPath)}\n변경 전 백업: {(result.BackupPath.Length == 0 ? "정리됨" : result.BackupPath)}\n");
                    if (result.Success && (snapshot.Kind == "일반" || result.CentralSynchronized && result.OwnershipReleased))
                    {
                        target.Status = "기본 표준 전송 완료 · 재조회 필요"; target.Snapshot = null; completed++;
                    }
                    else
                    {
                        snapshot.RequiresRequery = true;
                        target.Status = result.RequiresAttention ? "전송 반영 여부 확인 필요" : "전송 실패 · 재조회 필요";
                        var remaining = eligible.Count - eligible.IndexOf(target) - 1;
                        if (!_stopRequested && remaining > 0 && ApplyContinuation.CanOffer(result) && !_worker.NeedsAttention &&
                            MessageBox.Show(this, $"{target.Title}\n{result.Message}\n\n이 파일을 건너뛰고 나머지 {remaining:N0}개 모델의 전송을 계속할까요?",
                                "전송 실패 · 나머지 계속", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                        { ReportBox.AppendText("실패 파일을 제외하고 나머지 모델을 계속 처리합니다.\n"); continue; }
                        ReportBox.AppendText($"나머지 {remaining:N0}개 모델은 처리하지 않았습니다.\n"); break;
                    }
                    if (result.RequiresAttention) break;
                }
            }
            finally
            {
                if (_worker.Connected && !_worker.NeedsAttention)
                {
                    var cleanup = await _worker.Send(new Request { Operation = "프로젝트 표준 전송 묶음 종료" });
                    ReportBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] 기준 모델 정리 · {cleanup.Stage} · {cleanup.Message}\n");
                    cleanupAttention = !cleanup.Success || cleanup.RequiresAttention || cleanup.Message.Contains("남아 있습니다", StringComparison.Ordinal);
                }
                else cleanupAttention = true;
            }
            InvalidateProjectTransfer();
            RefreshFields();
            StatusText.Text = $"Revit 기본 프로젝트 표준 전송 완료 {completed:N0}/{eligible.Count:N0}개 모델 · " +
                (cleanupAttention ? "작업용 문서·사본 상태를 확인하세요." : "임시 사본 정리 완료");
        });
    }

    private async Task ApplyCentralRebuild()
    {
        if (_busy || _sample || !_centralRebuildReviewed || _loadedRules?.RebuildCentral != true || _edits.Count != 0 || _worker.NeedsAttention) return;
        try
        {
            if (_models.Count == 0 || _models.Any(m => m.Snapshot == null || m.Snapshot.RequiresRequery))
                throw new InvalidOperationException("모든 대상 RVT를 새로 조회·검토하세요.");
            QueryPlan.RequireCoverage(_models.Select(m => m.Snapshot!), _loadedRules);
            foreach (var model in _models) CentralRebuildPlanner.Validate(model.Snapshot!);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "중앙 재생성 검토", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var names = string.Join("\n", _models.Select(m => m.Title));
        var warning = $"아래 {_models.Count:N0}개 RVT를 순서대로 같은 경로의 새 중앙으로 만들까요?\n\n{names}\n\n" +
            "작업세트가 있는 파일만 작업세트를 유지한 채 분리합니다. 선택한 파일의 원래 경로·이름으로 덮어씁니다. 교체 직전 복구 사본을 만들고 중앙 동기화·소유권 반환·저장·닫기까지 실행합니다.\n\n" +
            "작업공유 사본은 선택한 사본만 교체하며 이전 중앙 경로의 파일은 변경하지 않습니다. 기존 중앙 파일을 교체하면 작업자들의 기존 로컬은 새 중앙과 동기화할 수 없으므로 미동기화 작업을 정리하고 새 로컬을 만들어야 합니다.\n\n" +
            "조회 이후 원본이 바뀌면 해당 파일을 건너뛰고 뒤의 파일도 중단합니다. 중앙 교체가 시작된 뒤 실패하면 자동으로 되돌리거나 재시도하지 않습니다.";
        if (MessageBox.Show(this, warning, "새 중앙으로 교체 · 최종 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async () =>
        {
            await _worker.Connect(RevitPathBox.Text.Trim());
            MainTabs.SelectedIndex = 2;
            var total = _models.Count;
            int completed = 0;
            foreach (var item in _models)
            {
                if (_stopRequested) { ReportBox.AppendText($"작업중지: 남은 {total - completed:N0}개 모델은 처리하지 않았습니다.\n"); break; }
                var snapshot = item.Snapshot ?? throw new InvalidOperationException("대상 모델을 다시 조회하세요.");
                CentralRebuildPlanner.Validate(snapshot);
                var result = await _worker.Send(new Request { Operation = "중앙 재생성", Path = item.Path,
                    CanonicalPath = snapshot.CanonicalPath, Identity = snapshot.Identity, CentralRebuild = snapshot.CentralRebuild,
                    Confirmed = true });
                ReportBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] {item.Title}\n{result.Stage} · {result.Message}\n선택한 원본: {snapshot.CanonicalPath}\n교체 전 복구 사본: {result.BackupPath}\n");
                _centralRebuildReviewed = false;
                if (result.Success)
                {
                    item.Snapshot = null; item.Status = "새 중앙 완료 · 기존 로컬 재생성 필요"; completed++;
                }
                else
                {
                    snapshot.RequiresRequery = true;
                    item.Status = result.RequiresAttention ? "중앙 교체 상태 확인 필요" : "원본 미교체 · 재조회 필요";
                    ReportBox.AppendText($"나머지 {total - completed - 1:N0}개 모델은 처리하지 않았습니다. 같은 파일을 자동 재실행하지 않습니다.\n");
                    break;
                }
            }
            StatusText.Text = $"새 중앙 완료 {completed:N0}/{total:N0}개. 처리 결과와 백업 경로를 확인하세요.";
        });
    }

    private void ValidateRemovalApproval(List<ModelSnapshot> snapshots, List<ValueEdit> edits)
    {
        if (_loadedRules?.Spec?.RemoveOnly != true && !edits.Any(e => e.DefinitionFix?.Action == SpecRulePlanner.ActionRemove)) return;
        if (_loadedRules?.Spec?.RemoveOnly != true) throw new InvalidOperationException("삭제 전용 룰셋을 불러온 뒤 변경 내용을 다시 검토하세요.");
        SpecRulePlanner.Plan(_loadedRules, snapshots, edits);
    }

    private void ValidateCleanupApproval(List<ModelSnapshot> snapshots, List<ValueEdit> edits)
    {
        if (!edits.Any(e => e.KacCleanup)) return;
        if (_loadedRules?.GetKind() is not (RuleKind.ModelCleanup or RuleKind.TypeCodeFix))
            throw new InvalidOperationException("유형 이름 룰셋을 다시 선택하고 변경 내용을 검토하세요.");
        var available = snapshots.SelectMany(m => m.Owners.Concat(m.Rows));
        var expected = RulePlanner.Plan(_loadedRules, available, [], _sample).Edits.ToDictionary(e => e.Original.Key);
        foreach (var edit in edits)
            if (!edit.KacCleanup || !expected.TryGetValue(edit.Original.Key, out var proposed) || proposed.Value != edit.Value || proposed.ReferenceKey != edit.ReferenceKey)
                throw new InvalidOperationException("유형 정리 룰셋과 변경 목록이 일치하지 않습니다. 기존 작업세트 변경을 제외하고 룰셋으로 다시 검토하세요.");
    }
}
