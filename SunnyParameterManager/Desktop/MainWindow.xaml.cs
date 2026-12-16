using Microsoft.Win32;
using SunnyParameterManager.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SunnyParameterManager.Desktop;

public sealed class ModelItem : INotifyPropertyChanged
{
    public string Path { get; set; } = "";
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    private string _status = "조회 전";
    public string Status { get => _status; set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public ModelSnapshot? Snapshot { get; set; }
    public bool ReadFailed { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class WorkspaceFile
{
    public int Version { get; set; } = 1;
    public bool Sample { get; set; }
    public List<ModelSnapshot> Models { get; set; } = [];
    public List<string> Paths { get; set; } = [];
    public List<ValueEdit> Edits { get; set; } = [];
    public RuleSet? LoadedRules { get; set; }
    public string? LoadedRulePath { get; set; }
    public List<RuleSelection> AdditionalRules { get; set; } = [];
}

public sealed record RuleSelection(RuleSet File, string? Path);

public sealed record ProjectTransferReviewRow(string Model, string Name, string Kind, string Categories, string Status, string Reason);

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ModelItem> _models = [];
    private readonly Dictionary<string, ValueEdit> _edits = [];
    private readonly WorkerClient _worker = new();
    private List<string> _fieldNames = [];
    private RuleSet? _loadedRules;
    private string? _loadedRulePath;
    private List<RuleSelection> _additionalRules = [];
    private QueryPlan? _selectedRuleQuery;
    private bool _batchReviewed;
    private bool _initialized, _filtering, _busy, _sample, _selecting;
    private bool _stopRequested;
    private DispatcherOperation? _reportScroll;
    private bool _centralRebuildReviewed;
    private bool _transferReviewed;
    private ModelItem? _transferSource;
    private readonly List<ModelItem> _transferPlans = [];

    public MainWindow()
    {
        InitializeComponent();
        Title = "Sunny · 매개변수 관리자 " + Protocol.Release;
        ModelsList.ItemsSource = _models; SourceCombo.ItemsSource = _models;
        _worker.Progress = text => StatusText.Text = text;
        _worker.StageChanged = stage =>
        {
            if (_busy) ReportBox.AppendText($"\n[{DateTime.Now:HH:mm:ss}] {stage}\n");
        };
        _initialized = true;
        UpdatePending();
    }

    private void Guard(Action action)
    {
        try { if (_busy) throw new InvalidOperationException("진행 중인 작업이 끝난 뒤 다시 시도하세요."); action(); }
        catch (Exception ex) { StatusText.Text = ex.Message; MessageBox.Show(this, ex.Message, "Sunny 매개변수 관리자", MessageBoxButton.OK, MessageBoxImage.Information); }
    }
    private async Task Run(Func<Task> action)
    {
        if (_busy) return;
        SetBusyState(true);
        try { await action(); }
        catch (Exception ex) { StatusText.Text = ex.Message; ReportBox.AppendText("\n" + DateTime.Now.ToString("HH:mm:ss") + " · " + ex.Message + "\n"); MessageBox.Show(this, ex.Message, "Sunny 매개변수 관리자", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            ProtectInterruptedModel();
            SetBusyState(false); RefreshRows(); UpdatePending();
            if (_stopRequested) StopStatusText.Text = "중지 요청 처리 종료 · 미처리 파일과 변경 예정은 유지합니다. 처리 결과를 확인하세요.";
        }
    }
    private void SetBusyState(bool busy)
    {
        _busy = busy;
        if (busy) { _stopRequested = false; StopStatusText.Text = ""; StopStatusText.Visibility = Visibility.Collapsed; }
        StopTaskButton.IsEnabled = busy; StopTaskButton.Content = "작업중지";
        // 목록과 처리 결과는 조회 중에도 읽을 수 있다. 변경을 만드는 탭과 명령만 잠근다.
        TopActions.IsEnabled = FileActions.IsEnabled = WelcomePanel.IsEnabled = ShowAllModelsButton.IsEnabled = !busy;
        ValuesTab.IsEnabled = ChangesTab.IsEnabled = GroupRestrictionsTab.IsEnabled = OpenLogsButton.IsEnabled = !busy;
        if (busy)
        {
            WelcomePanel.Visibility = Visibility.Collapsed;
            MainTabs.SelectedItem = ResultsTab;
            QueueReportScroll();
            ApplyButton.IsEnabled = false;
            ReviewButton.IsEnabled = false;
        }
    }

    private void ReportChanged(object sender, TextChangedEventArgs e)
    {
        if (_busy) QueueReportScroll();
    }

    private void QueueReportScroll()
    {
        if (_reportScroll is { Status: DispatcherOperationStatus.Pending }) return;
        _reportScroll = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ReportBox.ScrollToEnd));
    }
    private ModelItem? InterruptedModel(Request? request) =>
        request?.Operation is "적용" or "중앙 재생성" or "링크 삭제" or "프로젝트 매개변수 전송" or "프로젝트 표준 전송 완료"
            ? _models.FirstOrDefault(m => string.Equals(m.Path, request.Path, StringComparison.OrdinalIgnoreCase)) : null;

    private void ProtectInterruptedModel()
    {
        if (!_worker.NeedsAttention || InterruptedModel(_worker.InterruptedRequest) is not { } item) return;
        if (item.Snapshot != null) item.Snapshot.RequiresRequery = true;
        else item.ReadFailed = true;
        item.Status = "작업 결과 확인 필요 · 재적용 보류";
    }

    private void ShowRecoveryWorker(object sender, RoutedEventArgs e) => Guard(_worker.ShowWorkerWindow);

    private async void ConfirmRecovery(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var review = await _worker.InspectRecovery();
        var request = review.Request;
        var response = review.Result;
        bool transferDialogOnly = request?.Operation == "프로젝트 매개변수 전송" && response?.Success == true;
        var lines = new List<string>();
        if (request != null)
            lines.Add(request.Path.Length > 0 ? request.Operation + " · " + Path.GetFileName(request.Path) : request.Operation);
        if (response == null) lines.Add("최종 결과를 확인할 수 없습니다.");
        else if (transferDialogOnly) lines.Add("기본 표준 전송 창을 연 기록입니다. 저장·동기화 여부는 확인이 필요합니다.");
        else
        {
            lines.Add($"{response.Stage} · 적용 기록 {response.Applied:N0}건");
            if (response.CentralSynchronized) lines.Add(response.OwnershipReleased ? "중앙 동기화와 소유권 반환이 확인되었습니다." : "중앙 동기화는 확인되었고 소유권 반환 확인이 필요합니다.");
            if (response.Message.Length > 0) lines.Add(response.Message);
            if (response.RecoveryPath.Length > 0) lines.Add("복구 경로\n" + response.RecoveryPath);
            if (response.BackupPath.Length > 0) lines.Add("백업 경로\n" + response.BackupPath);
        }
        if (review.Detail.Length > 0 && review.Detail != response?.Message) lines.Add(review.Detail);
        lines.Add("작업 기록\n" + review.Folder);
        if (review.ProcessId is int pid) lines.Add($"작업용 Revit 프로세스 ID {pid}");
        var details = string.Join("\n\n", lines);
        MainTabs.SelectedIndex = 2;
        ReportBox.AppendText("\n[" + DateTime.Now.ToString("HH:mm:ss") + "] 이전 작업 확인\n" + details + "\n");
        var nextStep = !review.CanContinue
            ? "결과가 도착하거나 해당 Revit을 정상 종료한 뒤 다시 확인하세요."
            : "다음 작업은 새 Revit에 연결합니다. 이전 작업 대상에는 재조회 전까지 다시 적용하지 않습니다. 열린 복구 모델이 있으면 작업용 Revit에서 직접 확인하고 닫아주세요.";
        if (new ApplyConfirmationWindow(this, details + "\n\n" + nextStep, review.CanContinue).ShowDialog() != true)
            return;

        await _worker.CompleteRecovery(review);
        if (InterruptedModel(request) is { } item)
        {
            // 늦게 도착한 성공 응답은 같은 요청의 변경만 처리 완료로 반영한다.
            if (request?.Operation == "적용" && response?.Success == true && response.Applied == request.Edits.Count)
            {
                foreach (var edit in request.Edits)
                    if (_edits.TryGetValue(edit.Original.Key, out var pending) && ReferenceEquals(pending, edit))
                        _edits.Remove(edit.Original.Key);
            }
            if (item.Snapshot != null) item.Snapshot.RequiresRequery = true;
            else item.ReadFailed = true;
            item.Status = response?.CentralSynchronized == true || response?.Success == true && !transferDialogOnly
                ? "반영 확인 · 재조회 필요" : "결과 확인 처리 · 재조회 필요";
            _centralRebuildReviewed = false;
            if (_transferReviewed) InvalidateProjectTransfer();
        }
        ReportBox.AppendText("\n이전 작업 확인 처리 완료 · 다음 작업에서 새 Revit 연결을 시작합니다.\n");
        StatusText.Text = "이전 작업 확인 처리를 마쳤습니다. 다음 작업을 시작할 수 있습니다.";
        RefreshFields();
    });

    private void RequestTaskStop(object sender, RoutedEventArgs e)
    {
        if (!_busy || _stopRequested) return;
        _stopRequested = true; StopTaskButton.IsEnabled = false; StopTaskButton.Content = "중지 요청됨";
        StopStatusText.Text = "중지 요청됨 — 현재 파일의 조회·저장·동기화·소유권 반환을 마무리한 뒤 멈춥니다.";
        StopStatusText.Visibility = Visibility.Visible;
        ReportBox.AppendText("\n사용자가 작업중지를 요청했습니다. 진행 중인 파일은 안전하게 마무리하며 다음 파일은 시작하지 않습니다. Revit을 강제 종료하지 마세요.\n");
    }
    private bool DiscardPending()
    {
        return _edits.Count == 0 || MessageBox.Show(this, "아직 적용하지 않은 변경 예정 목록을 버릴까요? 작업 저장으로 따로 보관할 수 있습니다.", "변경 예정 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void AddModels(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Guard(() =>
        {
            var dialog = new OpenFileDialog { Filter = "Revit 모델 (*.rvt)|*.rvt", Multiselect = true, Title = "목록에 추가할 Revit 모델 선택" };
            if (dialog.ShowDialog(this) == true) RegisterModels(dialog.FileNames);
        });
    }
    private void AddModelsFromFolders(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Guard(() =>
        {
            var dialog = new FolderSearchWindow(_sample ? [] : _models.Select(m => m.Path)) { Owner = this, Resources = Resources };
            if (dialog.ShowDialog() == true) RegisterModels(dialog.SelectedPaths);
        });
    }
    private List<string> RegisterModels(IEnumerable<string> paths)
    {
        var selected = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (selected.Count == 0) return [];
        if (selected.Any(p => !string.Equals(Path.GetExtension(p), ".rvt", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)))
            throw new InvalidOperationException("존재하지 않거나 RVT가 아닌 파일이 있습니다. 파일을 다시 선택하세요.");
        if (_sample) { if (!DiscardPending()) return []; _edits.Clear(); _models.Clear(); _sample = false; ClearRuleSelection(); RuleSummaryPanel.Visibility = Visibility.Collapsed; }
        _centralRebuildReviewed = false;
        List<string> added = [];
        foreach (var path in selected)
            if (_models.All(m => !string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase))) { _models.Add(new() { Path = path }); added.Add(path); }
        if (added.Count > 0) InvalidateProjectTransfer();
        if (SourceCombo.SelectedIndex < 0) SourceCombo.SelectedIndex = 0;
        ModelsList.UnselectAll(); MainTabs.SelectedIndex = 0;
        RefreshFields(); UpdatePending();
        if (added.Count > 0)
        {
            var action = _loadedRules?.ValueAudit == null ? "조회" : "값 검토 · 엑셀 저장";
            StatusText.Text = $"{added.Count:N0}개 파일을 추가했습니다. 파일을 모두 추가한 뒤 상단의 ‘{action}’을 누르세요.";
        }
        return added;
    }
    private void RemoveModel(object sender, RoutedEventArgs e) => Guard(() =>
    {
        // Ctrl·Shift로 선택한 여러 파일을 한 번에 목록에서 제외한다. 실제 RVT 파일은 건드리지 않는다.
        var items = ModelsList.SelectedItems.Cast<ModelItem>().ToList();
        if (items.Count == 0) return;
        var paths = items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var count = _edits.Values.Count(v => paths.Contains(v.Original.ModelPath));
        if (items.Count > 1 || count > 0)
        {
            var text = items.Count > 1 ? $"선택한 파일 {items.Count:N0}개를 목록에서 제외할까요?" : "선택한 파일을 목록에서 제외할까요?";
            if (count > 0) text += $"\n\n이 파일들의 변경 예정 {count:N0}건도 함께 제거됩니다.";
            text += "\n\n실제 RVT 파일은 변경·삭제하지 않습니다.";
            if (MessageBox.Show(this, text, "파일 제외", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        foreach (var key in _edits.Where(p => paths.Contains(p.Value.Original.ModelPath)).Select(p => p.Key).ToList()) _edits.Remove(key);
        foreach (var item in items) _models.Remove(item);
        _centralRebuildReviewed = false;
        InvalidateProjectTransfer();
        RefreshFields(); UpdatePending();
    });
    private void ModelsListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || _busy) return;
        e.Handled = true; RemoveModel(sender, new RoutedEventArgs());
    }

    private async void ConnectWorker(object sender, RoutedEventArgs e) => await Run(async () => await _worker.Connect(RevitPathBox.Text.Trim()));
    private async void StopWorker(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var result = await _worker.Send(new Request { Operation = "종료" });
        StatusText.Text = result.Message;
        if (!result.Success) throw new InvalidOperationException(result.Message);
    });
    private async void ReadModels(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_sample) { StatusText.Text = "샘플에서는 실제 RVT를 조회하지 않습니다. RVT 추가로 실제 작업을 시작하세요."; return; }
        if (_worker.NeedsAttention && !_worker.CanRestartForRead) { MessageBox.Show(this, "작업 완료 여부 확인이 필요합니다. 작업용 Revit과 처리 결과를 먼저 확인하세요. 기존 변경 예정은 보존합니다."); return; }
        var failed = _models.Where(m => m.Snapshot?.RequiresRequery == true).ToList();
        if (failed.Count > 0)
        {
            var names = string.Join("\n", failed.Select(m => m.Title));
            if (MessageBox.Show(this, "실패 원인을 원본 모델에서 확인했나요?\n아래 파일의 미적용 변경만 비우고 다시 조회합니다. 다른 파일의 변경 예정은 유지합니다. 필요하면 먼저 ‘작업 저장’으로 보관하세요.\n\n" + names,
                "실패 파일 다시 조회", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ResetFailedModelsForRequery();
            await ReadRegisteredModels(true);
            return;
        }
        if (_edits.Count > 0) { MessageBox.Show(this, "변경 예정 목록이 있습니다. 적용하거나 초기화한 뒤 새로 조회하세요.", "미리보기 보호"); return; }
        await ReadRegisteredModels(false);
    }
    // 목록에서 Ctrl·Shift로 고른 파일만 다시 읽는다. 다른 파일의 조회값·변경 예정은 그대로 둔다.
    private async void ReadSelectedModels(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_sample) { StatusText.Text = "샘플에서는 실제 RVT를 조회하지 않습니다. RVT 추가로 실제 작업을 시작하세요."; return; }
        if (_worker.NeedsAttention && !_worker.CanRestartForRead) { MessageBox.Show(this, "작업 완료 여부 확인이 필요합니다. 작업용 Revit과 처리 결과를 먼저 확인하세요. 기존 변경 예정은 보존합니다."); return; }
        var items = ModelsList.SelectedItems.Cast<ModelItem>().ToList();
        if (items.Count == 0) { MessageBox.Show(this, "왼쪽 파일 목록에서 다시 조회할 파일을 선택하세요. Ctrl(개별)·Shift(범위)로 여러 개를 고를 수 있습니다.", "선택한 파일만 다시 조회"); return; }
        var paths = items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = _edits.Where(p => paths.Contains(p.Value.Original.ModelPath)).Select(p => p.Key).ToList();
        var failed = items.Count(i => i.Snapshot?.RequiresRequery == true);
        var text = $"선택한 파일 {items.Count:N0}개만 다시 조회할까요?\n다른 파일의 조회값과 변경 예정은 그대로 유지합니다.";
        if (pending.Count > 0) text += $"\n\n이 파일들의 변경 예정 {pending.Count:N0}건은 이전 조회값 기준이라 비우고 다시 조회합니다. 필요하면 먼저 ‘작업 저장’으로 보관하세요.";
        if (failed > 0) text += $"\n\n적용 실패로 재조회가 필요한 파일 {failed:N0}개가 포함되어 있습니다. 원본 모델에서 실패 원인을 확인했는지 점검하세요.";
        if (MessageBox.Show(this, text, "선택한 파일만 다시 조회", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var key in pending) _edits.Remove(key);
        _centralRebuildReviewed = false;
        foreach (var item in items) { item.Snapshot = null; item.ReadFailed = false; item.Status = "재조회 전"; }
        RefreshFields(); UpdatePending();
        await ReadRegisteredModels(false, paths);
    }
    private void ResetFailedModelsForRequery()
    {
        foreach (var item in _models.Where(m => m.Snapshot?.RequiresRequery == true))
        {
            foreach (var key in _edits.Where(p => string.Equals(p.Value.Original.ModelPath, item.Path, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList()) _edits.Remove(key);
            item.Snapshot = null; item.Status = "재조회 전";
        }
        RefreshFields(); UpdatePending();
    }
    private async void ReadUnreadModels(object sender, RoutedEventArgs e)
    {
        if (_busy || _sample) return;
        var paths = _models.Where(m => m.Snapshot == null && !m.ReadFailed).Select(m => m.Path).ToList();
        if (paths.Count == 0) { MessageBox.Show(this, "아직 시도하지 않은 파일이 없습니다. 실패한 파일은 원인을 확인한 뒤 ‘다시 조회’를 사용하세요."); return; }
        await ReadRegisteredModels(true, paths);
    }
    private async Task ReadRegisteredModels(bool onlyUnread, IReadOnlyCollection<string>? selectedPaths = null)
    {
        if (_loadedRules?.ValueAudit != null)
        {
            await RunValueAudit(onlyUnread ? null : selectedPaths);
            return;
        }
        _batchReviewed = false;
        if (_loadedRules?.ProjectParameterTransfer == true) InvalidateProjectTransfer();
        var previousTab = MainTabs.SelectedItem;
        bool completed = false;
        await Run(async () =>
        {
            if (_models.Count == 0) throw new InvalidOperationException("먼저 RVT 파일을 추가하세요.");
            var eligible = _loadedRules?.OpeningHostAudit == true ? OpeningHostTargets() : _models;
            var targets = eligible.Where(m => (!onlyUnread || m.Snapshot == null) && (selectedPaths == null || selectedPaths.Contains(m.Path, StringComparer.OrdinalIgnoreCase))).ToList();
            if (targets.Count == 0) { StatusText.Text = "선택한 파일은 이미 읽었습니다."; return; }
            var query = _selectedRuleQuery;
            StatusText.Text = "파일을 읽을 준비 중입니다. 처음에는 Revit 시작에 몇 분 걸릴 수 있습니다.";
            if (_worker.NeedsAttention)
            {
                if (!_worker.CanRestartForRead) throw new InvalidOperationException("작업 완료 여부를 확인할 수 없어 조회를 멈췄습니다. 작업용 Revit과 처리 결과를 확인하세요. 기존 조회 결과와 변경 예정은 유지됩니다.");
                if (MessageBox.Show(this, $"조회용 연결을 새로 시작하고 선택한 {targets.Count}개 파일을 조회할까요?\n기존 조회 결과와 변경 예정은 유지합니다. 실패 파일을 자동 재시도하지 않습니다.", "조회 연결 다시 시작", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                await _worker.RestartForReadFailure(RevitPathBox.Text.Trim());
            }
            else await _worker.Connect(RevitPathBox.Text.Trim());
            var byPath = targets.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
            var batch = await ReadBatch.Run(targets.Select(m => m.Path).ToList(), async path =>
            {
                var item = byPath[path];
                item.Snapshot = null; item.ReadFailed = false; item.Status = "조회 중…";
                return await _worker.Send(new Request { Operation = "조회", Path = path, Query = query });
            }, (path, result) =>
            {
                var item = byPath[path];
                if (result.Success && result.Snapshot != null)
                {
                    var snapshot = result.Snapshot;
                    var duplicate = _models.Where(m => m != item && m.Snapshot != null).Any(m => string.Equals(ModelIdentityPath(m.Snapshot!), ModelIdentityPath(snapshot), StringComparison.OrdinalIgnoreCase));
                    if (duplicate) { item.ReadFailed = true; item.Status = "제외 · 같은 중앙/실제 파일이 이미 등록되어 있습니다."; }
                    else { item.Snapshot = snapshot; _centralRebuildReviewed = false; item.Status = snapshot.CentralRebuild != null
                        ? $"{snapshot.Kind} · 새 중앙 생성 검토 대기"
                        : snapshot.ProjectBasePointAudit != null
                        ? $"{snapshot.Kind} · 기준점 점검 · {snapshot.ProjectBasePointAudit.Status}"
                        : snapshot.TypePropertyReview is { } typeReview
                        ? $"{snapshot.Kind} · 유형속성검토 · {typeReview.Types.Count:N0}개 유형"
                        : snapshot.MaterialAuditItems != null
                        ? $"{snapshot.Kind} · 재료 점검 · {snapshot.MaterialAuditItems.Count:N0}개 확인 항목"
                        : $"{snapshot.Kind} · {(snapshot.Query == null ? "전체" : "룰셋 선택")} 조회 · {snapshot.Rows.Count:N0}개 값" + (snapshot.Definitions == null ? "" : $" · 정의 {snapshot.Definitions.Definitions.Count:N0}개"); }
                    ReportBox.AppendText("\n" + item.Title + " · " + result.Message + "\n" + string.Join("\n", snapshot.Notices) + "\n");
                }
                else { item.ReadFailed = true; item.Status = "조회 실패 · 건너뜀"; ReportBox.AppendText("\n" + item.Title + " · " + result.Message + "\n"); }
            }, failure => MessageBox.Show(this,
                $"파일을 조회하지 못했습니다.\n\n{System.IO.Path.GetFileName(failure.Path)}\n{failure.Message}\n\n실패한 파일은 건너뛰고 나머지 {failure.Remaining}개 파일을 계속 조회할까요?" +
                (failure.RestartRequired ? "\n\n계속하면 빈 작업용 Revit을 정상 종료하고 새로 연결합니다." : "") +
                "\n‘아니요’를 눌러도 기존 결과와 변경 예정은 유지합니다. 이후 상단의 ‘조회’로 이어갈 수 있습니다.",
                "조회 실패 · 계속 진행 확인", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes,
                () => _worker.RestartForReadFailure(RevitPathBox.Text.Trim()), message =>
                {
                    ReportBox.AppendText("\n" + message + "\n");
                    MessageBox.Show(this, message, "조회 중단 · 확인 필요", MessageBoxButton.OK, MessageBoxImage.Warning);
                }, () => _stopRequested);
            RefreshFields();
            StatusText.Text = batch.Blocked ? $"조회 중단 · 작업용 Revit 확인 필요. 남은 파일 {batch.Remaining}개와 기존 결과·변경 예정은 유지됩니다." : batch.Stopped
                ? $"조회 중지 · 처리 {batch.Attempted}개 / 실패 {batch.Failed}개 / 미처리 {batch.Remaining}개. 상단의 ‘조회’로 이어갈 수 있습니다."
                : eligible.All(m => m.Snapshot != null)
                ? "파일을 읽었습니다. 룰셋 변경 검토 또는 직접 입력을 진행하세요."
                : $"이번 조회 실패 {batch.Failed}개 · 남은 파일 {batch.Remaining}개. 처리 결과를 확인하세요. 상단의 ‘조회’로 미조회 파일을 읽을 수 있습니다.";
            MainTabs.SelectedItem = eligible.Any(m => m.Snapshot == null) ? ResultsTab : previousTab;
            completed = !batch.Blocked && !batch.Stopped && !_worker.NeedsAttention;
        });
        if (completed && _loadedRules != null && !_loadedRules.ProjectParameterTransfer && _models.Count > 0 &&
            (_loadedRules.OpeningHostAudit ? OpeningHostReportReady() : _models.All(m => m.Snapshot != null && !m.Snapshot.RequiresRequery)))
            Guard(PrepareSelectedRules);
    }
    private static string ModelIdentityPath(ModelSnapshot s) => s.CentralRebuild != null ? s.CanonicalPath : s.CentralPath.Length > 0 ? s.CentralPath : s.CanonicalPath;

    private IEnumerable<ParameterRow> AllRows() => _models.Where(m => m.Snapshot != null).SelectMany(m => m.Snapshot!.Rows);
    private void RefreshFields()
    {
        if (!_initialized) return;
        var current = FieldCombo.SelectedItem as string;
        _fieldNames = AllRows().Select(r => r.Name).Distinct().OrderBy(s => s).ToList();
        ApplyFieldSearch(current != null && _fieldNames.Contains(current) ? current : _fieldNames.Contains("재료명") ? "재료명" : _fieldNames.FirstOrDefault());
        RefreshRows();
    }
    private void ApplyFieldSearch(string? current)
    {
        var search = FieldSearchBox.Text.Trim();
        static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        var matches = _fieldNames.Where(n => Compact(n).Contains(Compact(search), StringComparison.CurrentCultureIgnoreCase)).ToList();
        var count = matches.Count;
        // 검색만으로 선택/행/입력값을 바꾸지 않는다. 검색 밖의 현재 항목은 맨 위에 남긴다.
        var retained = current != null && !matches.Contains(current);
        if (retained) matches.Insert(0, current!);
        _filtering = true;
        try { FieldCombo.ItemsSource = matches; FieldCombo.SelectedItem = current; }
        finally { _filtering = false; }
        FieldSearchStatus.Text = search.Length == 0 ? $"전체 {count:N0}개" : $"검색 {count:N0}개";
        FieldSearchStatus.ToolTip = retained ? "검색 결과와 별도로 현재 선택 항목을 맨 위에 유지합니다." : "등록한 파일에서 조회한 매개변수 이름을 검색합니다.";
        ClearFieldSearchButton.IsEnabled = FieldSearchBox.Text.Length > 0;
    }
    private void FieldSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_initialized && !_filtering) Guard(() => ApplyFieldSearch(FieldCombo.SelectedItem as string));
    }
    private void ClearFieldSearch(object sender, RoutedEventArgs e) => Guard(() => { FieldSearchBox.Clear(); FieldSearchBox.Focus(); });
    private void RefreshRows()
    {
        if (!_initialized || _filtering) return;
        var scope = (ScopeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "전체 범위";
        var field = FieldCombo.SelectedItem as string;
        var search = SearchBox.Text.Trim();
        var selectedModels = ModelsList.SelectedItems.Cast<ModelItem>().Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = AllRows().Where(r => (selectedModels.Count == 0 || selectedModels.Contains(r.ModelPath)) && (scope == "전체 범위" || r.Scope == scope) && (field == null || r.Name == field));
        if (search.Length > 0) rows = rows.Where(r => new[] { r.ModelTitle, r.Category, r.Family, r.TypeName, r.TargetName, r.Display }.Any(s => s.Contains(search, StringComparison.CurrentCultureIgnoreCase)));
        var visible = rows.OrderBy(r => r.ModelTitle).ThenBy(r => r.Family).ThenBy(r => r.TargetName).ThenBy(r => r.ElementId).ToList();
        ValuesGrid.ItemsSource = visible;
        CountText.Text = $"{visible.Count:N0}행 · 편집 가능 {visible.Count(r => r.Editable):N0}행";
        UpdateEditor();
    }
    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _filtering) return;
        if (ReferenceEquals(sender, FieldCombo)) ApplyFieldSearch(FieldCombo.SelectedItem as string);
        ValueBox.Clear(); ChoiceCombo.SelectedItem = null; RefreshRows();
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (_initialized) RefreshRows(); }
    private void ModelSelectionChanged(object sender, SelectionChangedEventArgs e) { if (_initialized && !_busy) RefreshRows(); }
    private void ShowAllModels(object sender, RoutedEventArgs e) => Guard(() => { ModelsList.UnselectAll(); RefreshRows(); });
    private void SelectEditable(object sender, RoutedEventArgs e) => Guard(() =>
    {
        _selecting = true;
        try { ValuesGrid.SelectedItems.Clear(); foreach (ParameterRow r in ValuesGrid.Items) if (r.Editable) ValuesGrid.SelectedItems.Add(r); }
        finally { _selecting = false; UpdateEditor(); }
    });
    private void ClearSelection(object sender, RoutedEventArgs e) => Guard(() => ValuesGrid.SelectedItems.Clear());
    private void ValuesSorting(object sender, DataGridSortingEventArgs e) { /* WPF 기본 열 정렬과 열 너비 조절을 유지한다. */ }
    private void ValueSelectionChanged(object sender, SelectionChangedEventArgs e) { if (_initialized && !_selecting) UpdateEditor(); }
    private void UpdateEditor()
    {
        var selected = ValuesGrid.SelectedItems.Cast<ParameterRow>().ToList();
        var choice = selected.Count > 0 && selected.All(r => r.Editor is "선택" or "예/아니요");
        ChoiceCombo.Visibility = choice ? Visibility.Visible : Visibility.Collapsed;
        ValueBox.Visibility = choice ? Visibility.Collapsed : Visibility.Visible;
        if (choice)
        {
            var names = selected[0].Choices.Select(c => c.Name).ToHashSet();
            foreach (var r in selected.Skip(1)) names.IntersectWith(r.Choices.Select(c => c.Name));
            ChoiceCombo.ItemsSource = names.OrderBy(s => s).ToList();
        }
        EditorHint.Text = selected.Count == 0 ? "행을 선택하세요. Ctrl·Shift로 여러 행을 선택하고, 머리글을 눌러 정렬할 수 있습니다." :
            $"선택 {selected.Count:N0}행 · {string.Join(", ", selected.Select(r => r.Editor.Length == 0 ? "표시 전용" : r.Editor).Distinct())} · " +
            (selected.Any(r => r.Editor == "단위 숫자") ? "숫자는 단위까지 입력하세요(예: 200 mm). 단위 생략 시 각 모델 단위로 해석됩니다." : "값을 비우면 텍스트를 지웁니다. 아직 RVT에는 반영되지 않습니다.");
        UpdateInputPreview();
    }
    private void InputChanged(object sender, TextChangedEventArgs e) { if (_initialized) UpdateInputPreview(); }
    private void ChoiceChanged(object sender, SelectionChangedEventArgs e) { if (_initialized) UpdateInputPreview(); }
    private void UpdateInputPreview()
    {
        var selected = ValuesGrid.SelectedItems.Cast<ParameterRow>().ToList();
        var value = ChoiceCombo.Visibility == Visibility.Visible ? ChoiceCombo.SelectedItem as string ?? "" : ValueBox.Text;
        var sameField = selected.Select(r => r.FieldKey).Distinct().Count() == 1;
        StageButton.IsEnabled = selected.Count > 0 && sameField && selected.All(r => EditPlanner.Validate(r, value).Length == 0);
        StageButton.Content = selected.Count > 0 ? $"선택한 {selected.Count:N0}개에 입력" : "선택한 행에 입력";
        var before = selected.Select(r => r.ValueLabel).Distinct().Take(2).ToList();
        InputPreview.Text = selected.Count == 0 ? "목록에서 바꿀 행을 먼저 선택하세요." :
            !sameField ? "자료형·범위가 같은 항목끼리 선택하세요." :
            !StageButton.IsEnabled ? "입력할 수 없는 행 또는 값입니다. 상태와 선택 목록을 확인하세요." :
            $"미리보기: {(before.Count == 1 ? before[0] : "(여러 값)")}  →  {(value.Length == 0 ? "(빈 값으로 지움)" : value)} · 아직 파일에 저장하지 않습니다.";
    }
    private void ReviewChanges(object sender, RoutedEventArgs e) => Guard(() => { MainTabs.SelectedIndex = 1; });
    private void StageValues(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_edits.Values.Any(e => e.DefinitionFix != null)) throw new InvalidOperationException("매개변수 정의 정리를 먼저 적용하거나 제외한 뒤 직접 입력하세요.");
        if (_edits.Values.Any(e => e.KacCleanup)) throw new InvalidOperationException("유형 정리 변경을 먼저 적용하거나 제외한 뒤 직접 입력하세요. 두 작업은 별도로 검증합니다.");
        var selected = ValuesGrid.SelectedItems.Cast<ParameterRow>().ToList();
        if (selected.Select(r => r.FieldKey).Distinct().Count() > 1) throw new InvalidOperationException("같은 이름·자료형·범위의 매개변수만 함께 입력하세요.");
        var value = ChoiceCombo.Visibility == Visibility.Visible ? ChoiceCombo.Text : ValueBox.Text;
        var planned = EditPlanner.Stage(selected, value);
        foreach (var row in selected) _edits.Remove(row.Key);
        foreach (var edit in planned) _edits[edit.Original.Key] = edit;
        UpdatePending(); StatusText.Text = $"{planned.Count:N0}개 값을 준비했습니다. 오른쪽 아래 ‘③ 변경 내용 확인’을 눌러주세요. 아직 저장하지 않았습니다.";
    });
    private void CopyValues(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_edits.Values.Any(e => e.KacCleanup || e.DefinitionFix != null)) throw new InvalidOperationException("유형 정리·정의 정리 변경을 먼저 적용하거나 제외한 뒤 복사하세요.");
        if (SourceCombo.SelectedItem is not ModelItem source || source.Snapshot == null) throw new InvalidOperationException("조회가 완료된 기준 모델을 선택하세요.");
        var selected = ValuesGrid.SelectedItems.Cast<ParameterRow>().ToList();
        if (selected.Count == 0) throw new InvalidOperationException("값을 받을 대상 행을 선택하세요.");
        var changes = EditPlanner.CopyTypeValues(source.Snapshot, selected, ApproveNamed.IsChecked == true);
        foreach (var row in selected) _edits.Remove(row.Key);
        foreach (var edit in changes) _edits[edit.Original.Key] = edit;
        UpdatePending(); MainTabs.SelectedIndex = 1; StatusText.Text = $"기준 모델의 현재 조회값으로 {changes.Count:N0}건 준비했습니다. 아직 적용하지 않았습니다.";
    });
    private void RemoveEdits(object sender, RoutedEventArgs e) => Guard(() => { foreach (var edit in EditsGrid.SelectedItems.Cast<ValueEdit>().ToList()) _edits.Remove(edit.Original.Key); UpdatePending(); });
    private void ClearEdits(object sender, RoutedEventArgs e) => Guard(() => { if (!DiscardPending()) return; _edits.Clear(); UpdatePending(); });
    private void UpdatePending()
    {
        RefreshGroupRestrictions();
        RecoveryPanel.Visibility = _worker.NeedsAttention ? Visibility.Visible : Visibility.Collapsed;
        ShowRecoveryWorkerButton.Visibility = _worker.NeedsAttention && _worker.HasRunningWorker ? Visibility.Visible : Visibility.Collapsed;
        EditsGrid.ItemsSource = _edits.Values.OrderBy(e => e.Model).ThenBy(e => e.Type).ThenBy(e => e.Field).ToList();
        var rebuildReady = _loadedRules?.RebuildCentral == true && _centralRebuildReviewed && _edits.Count == 0 && _models.Count > 0 && _models.All(m => m.Snapshot?.CentralRebuild?.FormatVersion == 2 && !m.Snapshot.RequiresRequery);
        var transferCount = _transferReviewed ? _transferPlans.Count : 0;
        int applicableCount = ApplicableEdits().Count();
        int heldCount = _edits.Count - applicableCount;
        PendingText.Text = _loadedRules?.ProjectParameterTransfer == true
            ? _transferReviewed ? $"기준 {_transferSource?.Title} · 기본 표준 전송 대상 {transferCount:N0}개 모델 · 실제 파일 반영 전" : "기준 파일 선택 → 룰셋 변경 검토를 진행하세요."
            : rebuildReady ? $"새 중앙 재생성 대상 {_models.Count:N0}개 모델 · 아직 적용 전" : $"변경 예정 {_edits.Count:N0}건 / {_edits.Values.Select(e => e.Original.ModelPath).Distinct().Count()}개 모델" + (_sample ? " · 샘플: 실제 적용 불가" : heldCount > 0 ? $" · 재조회 전 보류 {heldCount:N0}건" : " · 최종 적용 전에는 파일을 수정하지 않습니다.");
        ApplyButton.IsEnabled = !_busy && !_sample && (_additionalRules.Count == 0 || _batchReviewed) && _loadedRules?.ValueAudit == null && _loadedRules?.MaterialAudit != true && _loadedRules?.ProjectBasePointAudit != true && _loadedRules?.RoomReview != true && _loadedRules?.TypePropertyReview == null && _loadedRules?.OpeningHostAudit != true &&
            (_loadedRules?.ProjectParameterTransfer == true ? transferCount > 0 : rebuildReady || applicableCount > 0) && !_worker.NeedsAttention;
        ApplyButton.Content = _loadedRules?.ProjectParameterTransfer == true ? "프로젝트 매개변수 전송 · 중앙 동기화" : _loadedRules?.RebuildCentral == true ? "새 중앙으로 교체 · 동기화" : "RVT에 저장 · 중앙 동기화";
        ReviewButton.IsEnabled = !_busy && (_loadedRules?.ProjectParameterTransfer == true ? _transferReviewed : rebuildReady || _edits.Count > 0);
        ReviewButton.Content = _loadedRules?.ProjectParameterTransfer == true ? $"③ 기본 전송 검토 ({transferCount:N0})" : rebuildReady ? $"③ 중앙 재생성 검토 ({_models.Count:N0})" : $"③ 변경 내용 확인 ({_edits.Count:N0})";
        WelcomePanel.Visibility = _models.Count == 0 && !_busy ? Visibility.Visible : Visibility.Collapsed;
        RulesButton.IsEnabled = !_busy;
        AddRulesButton.IsEnabled = !_busy && _loadedRules != null && _loadedRules.ValueAudit == null;
        var unreadCount = (_loadedRules?.OpeningHostAudit == true ? OpeningHostTargets() : _models)
            .Count(m => m.Snapshot == null && !m.ReadFailed);
        ReadButton.Visibility = _loadedRules?.ValueAudit == null ? Visibility.Visible : Visibility.Collapsed;
        ReadButton.IsEnabled = !_busy && !_sample && unreadCount > 0;
        ReviewRulesButton.Content = _loadedRules?.OpeningHostAudit == true ? "호스트 점검 · 엑셀 저장" :
            _loadedRules?.ValueAudit != null ? "값 검토 · 엑셀 저장" : "룰셋 변경 검토";
        ReviewRulesButton.IsEnabled = !_busy && _loadedRules != null && (_loadedRules.ProjectParameterTransfer
            ? _models.Count > 1 : _models.Count > 0 && (_loadedRules.ValueAudit != null ||
                (_loadedRules.OpeningHostAudit ? OpeningHostReportReady() :
                    _models.All(m => m.Snapshot != null && !m.Snapshot.RequiresRequery))));
        RulesButton.Content = _loadedRules == null ? "룰셋 먼저 불러오기" : "룰셋 바꾸기";
        WelcomeRulesButton.Content = _loadedRules == null ? "1. 룰셋 먼저 불러오기" : "선택한 룰셋 바꾸기";
        WelcomeRulesPanel.Visibility = _loadedRules == null ? Visibility.Collapsed : Visibility.Visible;
        var selectedNames = string.Join(" + ", SelectedRules().Select(r => r.Name));
        WelcomeRulesName.Text = selectedNames;
        QuerySummary.FontWeight = _loadedRules == null ? FontWeights.Normal : FontWeights.SemiBold;
        QuerySummary.Foreground = new System.Windows.Media.SolidColorBrush(_loadedRules == null ? System.Windows.Media.Color.FromRgb(104, 119, 133) : System.Windows.Media.Color.FromRgb(40, 100, 61));
        QuerySummary.Text = _loadedRules == null ? "조회 방식: 전체 항목 · 룰셋을 먼저 불러오면 필요한 항목만 조회합니다." :
            "✓ 룰셋 선택 완료: " + _loadedRules.Name + " · 다음 조회에 사용 (모델 적용 전) · " + RuleQueryDescription(_loadedRules);
        if (_additionalRules.Count > 0) QuerySummary.Text = $"룰셋 {_additionalRules.Count + 1}개 선택 · {selectedNames}";
        QuerySummary.ToolTip = selectedNames;
        FileSummary.Text = _models.Count == 0 ? "파일을 모두 추가한 뒤 조회하세요." : _loadedRules?.ProjectParameterTransfer == true ?
            $"{_models.Count}개 파일 · 정의 조회 {_models.Count(m => m.Snapshot?.Definitions != null)}개 · 기준 선택: {(SourceCombo.SelectedItem as ModelItem)?.Title ?? "없음"}" :
            $"{_models.Count}개 파일 · {_models.Count(m => m.Snapshot != null)}개 읽음" +
            (_sample ? " · 연습 중 (실제 저장 불가)" : unreadCount > 0 && _loadedRules?.ValueAudit == null ? $" · 조회 대기 {unreadCount:N0}개" : "");
    }
    private string RuleQueryDescription(RuleSet file) => file.GetKind() switch
    {
        RuleKind.ProjectParameterTransfer => "기준 RVT 1개 → 나머지 RVT · Revit 기본 표준 전송의 프로젝트 매개변수 항목",
        RuleKind.CentralRebuild => "작업세트 유지 · 새 중앙 재생성",
        RuleKind.BasePointAudit => "프로젝트·측량 기준점 공유대지 점검·엑셀 2개 시트",
        RuleKind.OpeningHostAudit => "건축 모델 절단 경고·호스트 참조 확인 · 모델별 엑셀",
        RuleKind.TypePropertyReview => "유형명·선택 속성 · 읽기 전용 엑셀",
        RuleKind.RoomReview => "ROOM 전체 · 읽기 전용 20열 엑셀",
        RuleKind.RoomUse when file.RoomUse!.SpaceClassification => "Room 실명 기준 용도·공간분류코드 판정·변경",
        RuleKind.RoomUse => "Room 실명 기준 용도 판정·변경",
        RuleKind.PropertyDefinitions => $"{(file.Spec!.RemoveOnly ? "정확한 이름 삭제 전용" : "매개변수 정의 검사")} ({SpecRulePlanner.EntryCount(file.Spec):N0}개)",
        RuleKind.TypeCodeFix => "세 자리 유형 코드 점검·이름 보정·엑셀 목록",
        RuleKind.ModelCleanup => "유형명·총 두께·작업세트·ID 데이터·룸 경계·IFC" +
            (file.PreserveWorksets.Count > 0 ? $" · {string.Join(", ", file.PreserveWorksets)} 유지" : ""),
        _ => string.Join(", ", _selectedRuleQuery!.Names)
    };

    private void GroupSearchChanged(object sender, TextChangedEventArgs e) { if (_initialized) RefreshGroupRestrictions(); }
    private void RefreshGroupRestrictions()
    {
        var rows = _models.Where(m => m.Snapshot != null).SelectMany(m => m.Snapshot!.Rows)
            .Where(r => r.GroupEdit?.Reason.Length > 0).ToList();
        GroupRestrictionsTab.Header = $"그룹 제한 항목 ({rows.Count:N0})";
        var search = GroupSearchBox.Text.Trim();
        GroupRestrictionsGrid.ItemsSource = rows.Where(r => search.Length == 0 ||
            string.Join(" ", r.ModelTitle, r.GroupEdit!.Name, r.GroupEdit.ElementId, r.ElementId, r.TargetName, r.Name, r.GroupEdit.Reason).Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }
    private IEnumerable<ValueEdit> ApplicableEdits()
    {
        var ready = _models.Where(m => m.Snapshot is { RequiresRequery: false }).Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _edits.Values.Where(e => ready.Contains(e.Original.ModelPath));
    }
    private void OpenLinkRemoval(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_sample || _models.Count == 0) throw new InvalidOperationException("실제 RVT 파일을 먼저 등록하세요. 샘플에서는 삭제하지 않습니다.");
        if (_worker.NeedsAttention) throw new InvalidOperationException("작업용 Revit의 미확정 결과를 먼저 확인하세요.");
        if (_edits.Count > 0) throw new InvalidOperationException("매개변수 변경 예정이 남아 있습니다. 먼저 적용하거나 작업 저장 후 변경 목록을 정리하세요. 링크 삭제와 섞어서 처리하지 않습니다.");
        var dialog = new LinkRemovalWindow(_models.Select(m => m.Path), async request =>
        {
            await _worker.Connect(RevitPathBox.Text.Trim()); return await _worker.Send(request);
        }, (path, response) =>
        {
            var item = _models.Single(m => m.Path == path);
            item.Snapshot = null; item.Status = response.Success ? "링크 삭제 완료 · 재조회 필요" : "링크 삭제 실패 · 재조회 필요";
            ReportBox.AppendText($"\n{path}\n{response.Message}\n삭제 전 백업: {response.BackupPath}\n복구: {response.RecoveryPath}\n");
            RefreshFields(); UpdatePending();
        }) { Owner = this, Resources = Resources };
        dialog.ShowDialog();
        ProtectInterruptedModel();
        UpdatePending();
    });

    private void SaveWorkspace(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var dialog = new SaveFileDialog { Filter = "Sunny 작업 파일 (*.spm.json)|*.spm.json", FileName = "매개변수_작업.spm.json" };
        if (dialog.ShowDialog(this) != true) return;
        Protocol.Write(dialog.FileName, new WorkspaceFile { Sample = _sample, LoadedRules = _loadedRules, LoadedRulePath = _loadedRulePath, AdditionalRules = _additionalRules, Paths = _models.Select(m => m.Path).ToList(), Models = _models.Where(m => m.Snapshot != null).Select(m => m.Snapshot!).ToList(), Edits = _edits.Values.ToList() });
        StatusText.Text = "조회값과 변경 예정 목록을 저장했습니다. 이 파일에는 모델 경로와 매개변수 값이 포함됩니다.";
    });
    private void LoadWorkspace(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (!DiscardPending()) return;
        var dialog = new OpenFileDialog { Filter = "Sunny 작업 파일 (*.spm.json)|*.spm.json" };
        if (dialog.ShowDialog(this) != true) return;
        if (new FileInfo(dialog.FileName).Length > 256 * 1024 * 1024) throw new InvalidDataException("작업 파일은 256MB 이하만 지원합니다.");
        var file = Protocol.Read<WorkspaceFile>(dialog.FileName);
        if (file.Version != 1) throw new InvalidDataException("지원하지 않는 작업 파일 버전입니다.");
        if (file.AdditionalRules.Count > 0 && (file.LoadedRules == null || file.LoadedRules.RoomReview))
            throw new InvalidDataException("묶음 룰셋의 기본 변경 룰셋이 없습니다.");
        var query = file.LoadedRules == null ? null : RuleBatch.Query([file.LoadedRules, .. file.AdditionalRules.Select(r => r.File)]);
        foreach (var model in file.Models) model.Query?.Validate();
        if (file.Models.Any(m => m.Owners.Any(o => o.Name.Length != 0 || o.ParameterKey.Length != 0 || o.Editable)))
            throw new InvalidDataException("대상 식별 정보에 편집 값이 섞여 있습니다. RVT를 다시 조회하세요.");
        if (file.Models.Select(m => m.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != file.Models.Count ||
            file.Models.Any(m => !file.Paths.Contains(m.Path, StringComparer.OrdinalIgnoreCase) || m.Rows.Concat(m.Owners).Any(r => r.ModelPath != m.Path)))
            throw new InvalidDataException("작업 파일의 모델 연결이 일치하지 않습니다.");
        var rows = file.Models.SelectMany(m => m.Rows).ToDictionary(r => r.Key);
        var owners = file.Models.SelectMany(m => m.Owners).ToList();
        foreach (var edit in file.Edits)
            if (edit.DefinitionFix != null ? file.Models.SingleOrDefault(m => m.Path == edit.Original.ModelPath)?.Definitions == null || edit.Original.Scope != SpecRulePlanner.DefinitionScope :
                edit.AddParameter == null ? !rows.ContainsKey(edit.Original.Key) :
                rows.ContainsKey(edit.Original.Key) || !owners.Any(o => o.ModelPath == edit.Original.ModelPath && o.OwnerId == edit.Original.OwnerId && o.Scope == "프로젝트 정보"))
                throw new InvalidDataException("변경 대상이 조회 목록에 없습니다.");
        _models.Clear(); _edits.Clear(); _sample = file.Sample; _loadedRules = file.LoadedRules; _additionalRules = file.AdditionalRules;
        _selectedRuleQuery = query; _batchReviewed = false; _loadedRulePath = file.LoadedRulePath; _centralRebuildReviewed = false;
        RuleSummaryPanel.Visibility = Visibility.Collapsed;
        CentralRebuildGrid.Visibility = Visibility.Collapsed; EditsGrid.Visibility = Visibility.Visible;
        foreach (var path in file.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var snapshot = file.Models.SingleOrDefault(m => m.Path == path); snapshot?.ConnectCatalogs();
            _models.Add(new() { Path = path, Snapshot = snapshot, Status = snapshot == null ? "조회 전" : snapshot.RequiresRequery ? "적용 실패 · 원인 확인 후 재조회" : "저장된 조회값 · 적용 전 자동 재검증" });
        }
        foreach (var edit in file.Edits) { if (edit.AddParameter == null && edit.DefinitionFix == null) edit.Original = rows[edit.Original.Key]; _edits[edit.Original.Key] = edit; }
        SourceCombo.SelectedIndex = 0; RefreshFields(); UpdatePending(); StatusText.Text = "작업 파일을 불러왔습니다. 실제 파일은 변경하지 않았습니다.";
    });
    private void OpenLogs(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_worker.SessionFolder.Length == 0) throw new InvalidOperationException("아직 작업 세션이 없습니다.");
        Process.Start(new ProcessStartInfo(_worker.SessionFolder) { UseShellExecute = true });
    });
    private void SampleClick(object sender, RoutedEventArgs e) => Guard(() => { if (DiscardPending()) LoadSample(); });
    public void LoadSample()
    {
        _edits.Clear(); _models.Clear(); _sample = true; ClearRuleSelection(); RuleSummaryPanel.Visibility = Visibility.Collapsed;
        for (int n = 1; n <= 2; n++)
        {
            var m = new ModelSnapshot { Path = $"샘플_건축_{n}.rvt", Title = $"샘플_건축_{n}", Kind = "샘플", Identity = "sample" };
            for (int i = 0; i < 18; i++)
                foreach (var name in new[] { "재료명", "업체명", "조달청표준공사코드", "다음으로 IFC로 내보내기" })
                {
                    var value = name == "재료명" ? i % 3 == 0 ? "콘크리트" : i % 3 == 1 ? "석고보드" : "금속 패널" : name == "업체명" ? "미지정" : name.StartsWith("다음") ? "IfcWall" : "A-" + (100 + i);
                    m.Rows.Add(new() { ModelPath = m.Path, ModelTitle = m.Title, OwnerId = "sample-" + i, ElementId = (10000 + i).ToString(), Category = "벽", CategoryKey = "walls", Family = "기본 벽", TypeName = $"KAC-W{i + 1:00}_벽체_{100 + i * 10}", Name = name, ParameterKey = "guid:sample-" + name, DataType = "text", Storage = "String", Editor = "텍스트", HasValue = true, Raw = value, Display = value });
                }
            m.ConnectCatalogs(); _models.Add(new() { Path = m.Path, Snapshot = m, Status = "샘플 데이터 · 파일 변경 없음" });
        }
        ModelsList.UnselectAll(); SourceCombo.SelectedIndex = 0; ScopeCombo.SelectedIndex = 0; MainTabs.SelectedIndex = 0; SearchBox.Clear(); FieldSearchBox.Clear();
        RefreshFields(); UpdatePending(); StatusText.Text = "샘플 모드 · 선택·입력·기준값 복사·작업 저장을 시험할 수 있습니다. 실제 RVT에는 적용되지 않습니다.";
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; MessageBox.Show(this, "파일 작업 중에는 창을 닫을 수 없습니다. 작업용 Revit의 안내 창이 있다면 확인하세요."); return; }
        if (!DiscardPending()) { e.Cancel = true; return; }
        if (_worker.Connected) MessageBox.Show(this, "작업용 Revit은 강제 종료하지 않습니다. 작업/복구 상태를 확인한 뒤 별도로 종료해 주세요.", "작업용 Revit 안내");
    }
}
