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
        if (_sample) { if (!DiscardPending()) return []; _edits.Clear(); _models.Clear(); _sample = false; _loadedRules = null; _loadedRulePath = null; _additionalRules.Clear(); RuleSummaryPanel.Visibility = Visibility.Collapsed; }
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
            var targets = _models.Where(m => (!onlyUnread || m.Snapshot == null) && (selectedPaths == null || selectedPaths.Contains(m.Path, StringComparer.OrdinalIgnoreCase))).ToList();
            if (targets.Count == 0) { StatusText.Text = "선택한 파일은 이미 읽었습니다."; return; }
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
                return await _worker.Send(new Request { Operation = "조회", Path = path, Query = _loadedRules == null ? null : RuleBatch.Query(SelectedRules()) });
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
                : _models.All(m => m.Snapshot != null)
                ? "파일을 읽었습니다. 룰셋 변경 검토 또는 직접 입력을 진행하세요."
                : $"이번 조회 실패 {batch.Failed}개 · 남은 파일 {batch.Remaining}개. 처리 결과를 확인하세요. 상단의 ‘조회’로 미조회 파일을 읽을 수 있습니다.";
            MainTabs.SelectedItem = _models.Any(m => m.Snapshot == null) ? ResultsTab : previousTab;
            completed = !batch.Blocked && !batch.Stopped && !_worker.NeedsAttention;
        });
        if (completed && _loadedRules != null && !_loadedRules.ProjectParameterTransfer && _models.Count > 0 && _models.All(m => m.Snapshot != null && !m.Snapshot.RequiresRequery))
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
    private List<RuleSet> SelectedRules() => _loadedRules == null ? [] : [_loadedRules, .. _additionalRules.Select(r => r.File)];

    private void AddRules(object sender, RoutedEventArgs e) => ChooseRules(true);
    private void LoadRules(object sender, RoutedEventArgs e) => ChooseRules(false);

    private void ChooseRules(bool append) => Guard(() =>
    {
        var dialog = new OpenFileDialog { Filter = "Sunny 룰셋 (*.sunnyrules.json)|*.sunnyrules.json|JSON 파일 (*.json)|*.json", Title = "룰셋 파일 선택", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var selection = new List<RuleSelection>();
        if (append && _loadedRules != null)
        {
            selection.Add(new RuleSelection(_loadedRules, _loadedRulePath));
            selection.AddRange(_additionalRules);
        }
        foreach (var path in dialog.FileNames)
        {
            if (selection.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidOperationException("룰셋은 2MB 이하만 지원합니다.");
            selection.Add(new RuleSelection(RulePlanner.Parse(File.ReadAllText(path)), path));
        }
        selection = selection.OrderBy(r => r.File.RoomReview).ToList();
        RuleBatch.Query(selection.Select(r => r.File).ToList());
        if (!_sample && selection.Any(r => r.File.SampleOnly)) throw new InvalidOperationException("연습용 룰셋은 샘플 모드에서만 사용하세요.");
        SelectRules(selection[0].File, selection[0].Path);
        _additionalRules = selection.Skip(1).ToList();
        if (_additionalRules.Count > 0)
        {
            UpdatePending();
            StatusText.Text = "여러 룰셋을 선택했습니다. 대상 파일을 조회한 뒤 ‘룰셋 변경 검토’를 누르세요.";
            return;
        }
        if (_loadedRules!.ValueAudit == null && !_loadedRules.ProjectParameterTransfer && _models.Count > 0 && _models.All(m => m.Snapshot != null && !m.Snapshot.RequiresRequery &&
            (!_loadedRules!.MaterialAudit || m.Snapshot.MaterialAuditItems != null) &&
            (_loadedRules.TypePropertyReview == null || m.Snapshot.Query?.TypeReview != null && m.Snapshot.TypePropertyReview?.FormatVersion == TypePropertyReviewSnapshot.CurrentFormatVersion) &&
            (!_loadedRules.ProjectBasePointAudit || m.Snapshot.ProjectBasePointAudit != null) &&
            (!_loadedRules.RebuildCentral || m.Snapshot.CentralRebuild != null) &&
            (m.Snapshot.Query == null || m.Snapshot.Query.Covers(QueryPlan.FromRules(_loadedRules!)))))
            PrepareRules(_loadedRules!);
    });
    public void SelectRules(RuleSet file, string? sourcePath = null)
    {
        if (_busy) throw new InvalidOperationException("조회가 끝난 뒤 룰셋을 바꾸세요.");
        QueryPlan.FromRules(file);
        if (file.SampleOnly && !_sample) throw new InvalidOperationException("연습용 룰셋은 샘플 모드에서만 사용하세요.");
        if (file.ValueAudit != null && _sample) throw new InvalidOperationException("값 검토는 실제 RVT 파일을 선택해 실행하세요.");
        if ((file.MaterialAudit || file.ProjectBasePointAudit || file.RebuildCentral || file.ProjectParameterTransfer || file.RoomReview || file.TypePropertyReview != null || file.ValueAudit != null) && _edits.Count > 0)
            throw new InvalidOperationException("이 전용 룰셋은 기존 변경 예정과 함께 진행할 수 없습니다. 변경을 먼저 적용·제외하거나 작업 파일로 보관하세요.");
        if (file.Spec?.RemoveOnly == true && _edits.Values.Any(e => e.DefinitionFix?.Action != SpecRulePlanner.ActionRemove || e.DefinitionFix.Removal == null))
            throw new InvalidOperationException("기존 변경 예정이 남아 있어 삭제 전용 룰셋으로 바꾸지 않았습니다. ‘변경 내용 확인’에서 기존 변경을 제외한 뒤 불러오세요.");
        _loadedRules = file;
        _additionalRules.Clear();
        _batchReviewed = false;
        _centralRebuildReviewed = false;
        InvalidateProjectTransfer();
        CentralRebuildGrid.Visibility = ProjectTransferGrid.Visibility = Visibility.Collapsed; EditsGrid.Visibility = Visibility.Visible;
        CopyExpander.IsExpanded = file.ProjectParameterTransfer;
        TransferSourceHint.Visibility = file.ProjectParameterTransfer ? Visibility.Visible : Visibility.Collapsed;
        EditActions.Visibility = file.ProjectParameterTransfer || file.ValueAudit != null ? Visibility.Collapsed : Visibility.Visible;
        ReviewExplanation.Text = file.ValueAudit != null ? "중앙모델의 이름·매개변수·문자에서 일치 항목을 찾아 모델별 엑셀을 저장합니다. 중앙모델명을 클릭하면 상세 시트로 이동합니다." : file.GuardhouseRooms ? "파일명에 초소 또는 망루가 포함된 RVT의 룸을 정리합니다. 배치된 룸의 번호는 001로 설정하고 미배치 룸은 삭제 예정으로 표시합니다." : file.TypePropertyReview != null ? "룰셋에 지정된 유형명과 매개변수를 모델별 엑셀로 검토합니다." : file.RoomReview ? "ROOM 전체를 모델별 20열 엑셀로 저장합니다. RVT 값은 변경하지 않습니다." : file.ProjectParameterTransfer
            ? "기준 파일과 대상 파일을 확인합니다. 적용할 때 각 대상에서 Revit 기본 '프로젝트 표준 전송'을 실행하고 '프로젝트 매개변수'만 선택합니다."
            : file.RoomUse?.Finish != null ? "실명으로 용도·공간분류코드를 판정하고, 건물·층·실명이 대응하는 마감표에서 바닥·걸레받이·벽·천장 값을 가져옵니다. 변경 검토에서 원본 시트와 행을 확인하세요."
            : file.RoomUse?.EstimateUncertain == true ? "애매한 실명의 임시값과 근거를 변경 목록에서 확인하세요. 최종 적용 후 룰셋 폴더에 결과 엑셀을 저장합니다."
            : file.RoomUse?.SpaceClassification == true ? "실명으로 용도와 공간분류코드를 판정합니다. 각 필드의 기존 값·제안 값·근거를 확인한 뒤 저장하세요. 공간분류코드를 확정할 수 없는 룸은 기존 값을 유지합니다."
            : "아래 변경만 저장합니다. 기존 값과 바뀔 값을 확인한 뒤 ‘RVT에 저장’을 누르세요.";
        _loadedRulePath = sourcePath;
        RuleSummaryPanel.Visibility = Visibility.Collapsed;
        UpdatePending();
        StatusText.Text = file.ProjectParameterTransfer ? "기준 파일을 ‘다른 파일에서 값 가져오기’에서 고르고 ‘룰셋 변경 검토’를 누르세요." : _models.Count == 0 ? "룰셋 준비 완료. 이제 RVT 파일을 선택하세요." :
            file.ValueAudit != null ? "값 검토 룰셋을 불러왔습니다. ‘값 검토 · 엑셀 저장’을 누르세요." :
            "룰셋 준비 완료. 필요한 항목이 부족하면 ‘파일 관리 → 다시 조회’를 누르세요.";
    }
    private void UseFullQuery(object sender, RoutedEventArgs e) => Guard(() =>
    {
        _loadedRules = null; _loadedRulePath = null; _additionalRules.Clear(); _centralRebuildReviewed = false;
        InvalidateProjectTransfer();
        TransferSourceHint.Visibility = Visibility.Collapsed; EditActions.Visibility = Visibility.Visible; CopyExpander.IsExpanded = false;
        CentralRebuildGrid.Visibility = ProjectTransferGrid.Visibility = Visibility.Collapsed; EditsGrid.Visibility = Visibility.Visible; UpdatePending();
        StatusText.Text = "다음 조회부터 전체 항목을 읽습니다. 기존 선택 조회값과 변경 예정은 유지합니다. 전체 항목이 필요하면 ‘파일 관리 → 다시 조회’를 누르세요.";
    });
    private async void ReviewLoadedRules(object sender, RoutedEventArgs e)
    {
        if (_loadedRules?.ValueAudit != null) await RunValueAudit();
        else if (_loadedRules?.ProjectParameterTransfer == true) await ReviewProjectParameterTransfer();
        else Guard(PrepareSelectedRules);
    }

    private Task RunValueAudit(IReadOnlyCollection<string>? selectedPaths = null) => Run(async () =>
    {
        var file = _loadedRules!;
        if (_sample || _edits.Count > 0 || file.ValueAudit == null)
            throw new InvalidOperationException("값 검토는 변경 예정이 없는 실제 RVT에서 실행하세요.");
        var targets = _models.Where(m => selectedPaths == null || selectedPaths.Contains(m.Path, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0) throw new InvalidOperationException("먼저 값을 검토할 RVT를 추가하세요.");
        var query = QueryPlan.FromRules(file);
        var destination = ValueAuditWorkbook.PathForRule(_loadedRulePath);
        StatusText.Text = "값 검토용 Revit 연결을 준비하고 있습니다.";
        if (_worker.NeedsAttention)
        {
            if (!_worker.CanRestartForRead)
                throw new InvalidOperationException("작업용 Revit의 이전 결과를 먼저 확인하세요.");
            if (!await RestartAuditWorker()) return;
        }
        else await _worker.Connect(RevitPathBox.Text.Trim());

        var models = await ValueAuditBatch.Run(targets.Keys, path =>
        {
            StatusText.Text = $"값 검사 중 · {Path.GetFileName(path)}";
            if (targets.TryGetValue(path, out var item)) item.Status = "값 검사 중…";
            return _worker.Send(new Request { Operation = "조회", Path = path, Query = query });
        }, (path, model) =>
        {
            var counts = model.HitCount is { } hits ? $" · 객체 {model.ObjectCount:N0}개 / 발견 {hits:N0}건" : "";
            if (targets.TryGetValue(path, out var item)) item.Status = $"값 검사 · {model.Status}{counts}";
            ReportBox.AppendText($"\n{model.Name} · {model.Status}{counts}\n{model.Issue}\n");
        }, () => _stopRequested, _ => RestartAuditWorker());

        var saved = await Task.Run(() => ValueAuditWorkbook.Save(destination, models));
        var incomplete = models.Count(m => m.Status != "완료");
        var message = $"값 검토 엑셀 저장 · 총 {models.Count:N0}개 모델 · 확인 필요 {incomplete:N0}개\n{saved}";
        ReportBox.AppendText("\n" + message + "\n");
        StatusText.Text = message;
        MainTabs.SelectedIndex = 2;
        MessageBox.Show(this, message, "값 검토 · 엑셀 저장", MessageBoxButton.OK, MessageBoxImage.Information);
    });

    private async Task<bool> RestartAuditWorker()
    {
        if (MessageBox.Show(this, "조회용 Revit을 다시 연결해 남은 모델의 값 검토를 계속할까요?",
            "조회 연결 다시 시작", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        try { await _worker.RestartForReadFailure(RevitPathBox.Text.Trim()); return true; }
        catch (Exception ex)
        {
            ReportBox.AppendText("\n새 조회 연결 실패 · " + ex.Message + "\n");
            return false;
        }
    }

    private void PrepareSelectedRules()
    {
        if (_loadedRules == null) throw new InvalidOperationException("룰셋을 먼저 불러오세요.");
        if (_additionalRules.Count == 0) { PrepareRules(_loadedRules); return; }
        _batchReviewed = false;
        UpdatePending();
        if (_busy || _models.Count == 0 || _models.Any(m => m.Snapshot == null || m.Snapshot.RequiresRequery))
            throw new InvalidOperationException("모든 대상 파일을 다시 조회한 뒤 룰셋을 검토하세요.");
        var files = SelectedRules();
        var snapshots = _models.Select(m => m.Snapshot!).ToList();
        foreach (var file in files) QueryPlan.RequireCoverage(snapshots, file);
        var rows = snapshots.SelectMany(m => m.Owners.Concat(m.Rows)).ToList();
        var plan = RuleBatch.Plan(files, rows, _edits.Values, _sample);
        foreach (var rule in _additionalRules.Prepend(new RuleSelection(_loadedRules, _loadedRulePath)))
            AddRoomFinishMissingReport(plan, rule.File, rule.Path, snapshots);
        var review = _additionalRules.SingleOrDefault(r => r.File.RoomReview);
        if (review != null)
        {
            var path = RoomReviewWorkbook.Save(RoomReviewWorkbook.PathForRule(review.Path), snapshots, RoomSpaceAudit.Inspect(snapshots));
            plan.Notes.Add($"룸 검토 미배치 룸 {snapshots.Sum(m => RoomReviewRules.UnplacedRooms(m).Count):N0}개 · 엑셀 첫 시트에서 확인\n룸 검토 엑셀 (조회 당시 값) · " + path);
        }
        PrepareKacBlankReports(plan);
        AddRoomEstimateReviewNote(plan);
        foreach (var edit in plan.Edits) _edits[edit.Original.Key] = edit;
        RuleSummary.Text = string.Join("\n", plan.Notes);
        RuleSummaryPanel.Visibility = Visibility.Visible;
        ReportBox.AppendText("\n" + RuleSummary.Text + "\n");
        _batchReviewed = true;
        UpdatePending();
        MainTabs.SelectedIndex = 1;
        StatusText.Text = $"룰셋 {files.Count:N0}개 검토 완료 · 변경 예정 {_edits.Count:N0}개";
    }
    private void TransferSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && _loadedRules?.ProjectParameterTransfer == true) InvalidateProjectTransfer();
    }

    private IEnumerable<RuleSelection> KacReportRules() => _loadedRules == null ? [] :
        _additionalRules.Prepend(new RuleSelection(_loadedRules, _loadedRulePath)).Where(r => r.File.Kac?.ReportUnfilled == true);

    private static void AddRoomFinishMissingReport(RulePlan plan, RuleSet file, string? rulePath,
        IEnumerable<ModelSnapshot> snapshots)
    {
        if (file.RoomUse?.Finish is not { } finish) return;
        var reviews = RoomFinishMissingReview.Inspect(finish, snapshots);
        var path = RoomFinishMissingWorkbook.SaveForRule(rulePath, reviews);
        var checkedModels = reviews.Count(m => m.Status is "대조 완료" or "배치 룸 없음");
        if (path != null)
            plan.Notes.Insert(0, $"마감표 실명 대조 · {checkedModels:N0}개 모델 · 확인할 행 {reviews.Sum(m => m.Missing.Count):N0}건 · 엑셀: {path}");
        else if (checkedModels > 0)
            plan.Notes.Insert(0, $"마감표 실명 대조 · {checkedModels:N0}개 모델 · 미확인 행 0건.");
    }

    private void PrepareKacBlankReports(RulePlan plan)
    {
        foreach (var rule in KacReportRules())
        {
            if (!plan.KacBlankReports.TryGetValue(rule.File.Kac!, out var items)) continue;
            if (string.IsNullOrEmpty(rule.Path)) throw new InvalidOperationException("미입력 엑셀을 저장할 룰셋 파일을 다시 선택하세요.");
            var byModel = items.ToLookup(r => r.ModelPath, StringComparer.OrdinalIgnoreCase);
            var staged = plan.Edits.Concat(_edits.Values).Select(e => e.Original.Key).ToHashSet();
            bool awaitsApply = items.Any(r => r.Planned || staged.Contains(r.Key));
            foreach (var model in _models)
            {
                var snap = model.Snapshot!;
                snap.KacBlankReviews?.Remove(rule.Path);
                if (!awaitsApply) continue;
                var entries = byModel[model.Path].ToList();
                if (entries.Count == 0) continue;
                snap.KacBlankReviews ??= new(StringComparer.OrdinalIgnoreCase);
                snap.KacBlankReviews[rule.Path] = entries;
            }
            if (awaitsApply) plan.Notes.Insert(0, "KAC 미입력 사유는 최종 적용 후 룰셋 폴더에 엑셀로 저장합니다.");
            else if (KacBlankWorkbook.Save(rule.Path, items) is { } path)
                plan.Notes.Insert(0, "KAC 미입력 사유 엑셀 · " + path);
            else plan.Notes.Insert(0, "KAC 미입력 확인 대상이 없습니다.");
        }
    }

    private string? RoomEstimateFolder()
    {
        var path = _loadedRules?.RoomUse?.EstimateUncertain == true ? _loadedRulePath :
            _additionalRules.FirstOrDefault(r => r.File.RoomUse?.EstimateUncertain == true)?.Path;
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path));
    }

    private static void AddRoomEstimateReviewNote(RulePlan plan)
    {
        if (plan.RoomEstimates.Count > 0)
            plan.Notes.Insert(0, $"용도·공간분류코드 임시값 검토 {plan.RoomEstimates.Count:N0}건 · 최종 적용 후 결과 엑셀 저장");
    }
    private void InvalidateProjectTransfer()
    {
        _transferReviewed = false; _transferSource = null; _transferPlans.Clear();
        if (!_initialized) return;
        ProjectTransferGrid.ItemsSource = null;
        ProjectTransferGrid.Visibility = Visibility.Collapsed;
        if (_loadedRules?.ProjectParameterTransfer == true) { EditsGrid.Visibility = Visibility.Visible; RuleSummaryPanel.Visibility = Visibility.Collapsed; }
        UpdatePending();
    }
    private async Task ReviewProjectParameterTransfer()
    {
        try
        {
            if (_busy || _sample || _loadedRules?.ProjectParameterTransfer != true)
                throw new InvalidOperationException("진행 중인 작업 또는 샘플에서는 전송을 검토할 수 없습니다.");
            if (_edits.Count > 0) throw new InvalidOperationException("기존 변경 예정을 먼저 정리하세요. 표준 전송과 값 변경을 섞지 않습니다.");
            if (_worker.NeedsAttention) throw new InvalidOperationException("작업용 Revit의 미확정 결과를 먼저 확인하세요.");
            if (SourceCombo.SelectedItem is not ModelItem source || _models.Count < 2)
                throw new InvalidOperationException("기준 RVT 하나와 대상 RVT를 등록하고, 왼쪽 ‘다른 파일에서 값 가져오기’에서 기준 파일을 선택하세요.");
            var missing = _models.Where(m => m.Snapshot?.Definitions == null || m.Snapshot.Query?.TransferOnly != true || m.Snapshot.RequiresRequery)
                .Select(m => m.Path).ToList();
            if (missing.Count > 0)
            {
                StatusText.Text = $"프로젝트 매개변수 정의만 {missing.Count:N0}개 파일에서 조회합니다.";
                await ReadRegisteredModels(false, missing);
            }
            if (_models.Any(m => m.Snapshot?.Definitions == null || m.Snapshot.Query?.TransferOnly != true || m.Snapshot.RequiresRequery))
                throw new InvalidOperationException("일부 파일의 정의 조회가 완료되지 않았습니다. 처리 결과를 확인한 뒤 해당 파일만 다시 조회하세요.");
            InvalidateProjectTransfer();
            _transferSource = source;
            _transferPlans.AddRange(_models.Where(m => m != source));
            var rows = _transferPlans.Select(target => new ProjectTransferReviewRow(target.Title,
                "프로젝트 매개변수", "Revit 기본 명령", "전체", "전송 대상",
                "기준 파일을 선택하고 '모두 선택 안 함' 뒤 '프로젝트 매개변수'만 체크해 전송합니다.")).ToList();
            ProjectTransferGrid.ItemsSource = rows;
            ProjectTransferGrid.Visibility = Visibility.Visible;
            EditsGrid.Visibility = CentralRebuildGrid.Visibility = Visibility.Collapsed;
            RuleSummaryPanel.Visibility = Visibility.Visible;
            RuleSummary.Text = $"기준: {source.Title} · 대상 {_transferPlans.Count:N0}개\n" +
                "각 대상 파일에서 Revit 기본 '프로젝트 표준 전송'을 실행합니다. 복사 위치는 기준 파일, 전송 항목은 '프로젝트 매개변수' 하나만 선택합니다.";
            _transferReviewed = true;
            MainTabs.SelectedIndex = 1;
            StatusText.Text = "기준 파일과 전송 대상 목록을 확인했습니다. Revit 기본 프로젝트 표준 전송을 실행할 수 있습니다.";
            UpdatePending();
        }
        catch (Exception ex)
        {
            InvalidateProjectTransfer();
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "프로젝트 매개변수 전송 검토", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    // 룰셋은 조회된 전체 파일로 평가한다. 그리드의 검색/행 선택 때문에 일부만 조용히 적용하면 안 된다.
    public void PrepareRules(RuleSet file)
    {
        if (file.ValueAudit != null) throw new InvalidOperationException("‘값 검토 · 엑셀 저장’에서 새로 조회하세요.");
        if (file.ProjectParameterTransfer) throw new InvalidOperationException("기준 파일을 고른 뒤 상단 ‘룰셋 변경 검토’를 누르세요.");
        if (_busy) throw new InvalidOperationException("진행 중인 파일 작업이 끝난 후 불러오세요.");
        if (_models.Any(m => m.Snapshot?.RequiresRequery == true)) throw new InvalidOperationException("실패한 파일의 원인을 확인하고 다시 조회한 뒤 룰셋을 불러오세요.");
        if (_models.Count == 0 || _models.Any(m => m.Snapshot == null))
            throw new InvalidOperationException("모든 대상 파일을 먼저 읽어야 합니다. 실패하거나 중복된 파일은 ‘파일 관리’에서 제외하세요.");
        QueryPlan.RequireCoverage(_models.Select(m => m.Snapshot!), file);
        if (file.RebuildCentral)
        {
            if (!ReferenceEquals(file, _loadedRules) || _sample || _edits.Count > 0)
                throw new InvalidOperationException("중앙 재생성 룰셋을 새로 선택하고 기존 변경 예정 없이 실제 파일을 조회하세요.");
            foreach (var model in _models) CentralRebuildPlanner.Validate(model.Snapshot!);
            CentralRebuildGrid.ItemsSource = _models.Select(m => m.Snapshot!).ToList();
            CentralRebuildGrid.Visibility = Visibility.Visible;
            EditsGrid.Visibility = Visibility.Collapsed;
            RuleSummary.Text = $"중앙 재생성 검토 · {_models.Count:N0}개 파일\n" +
                "선택한 작업공유 파일을 작업세트 유지 상태로 분리 → 같은 경로·이름의 새 중앙으로 덮어쓰기 → 중앙 동기화 → 차용 요소·모든 작업세트 소유권 반환 → 저장·닫기 순서로 처리합니다.\n" +
                "교체 전 원본은 작업 세션 Backups에 복사합니다. 기존 모든 작업자의 로컬은 새 중앙에 동기화할 수 없으므로, 모두 미동기화 작업을 정리한 뒤 새 로컬을 만들어야 합니다.\n" +
                "모델별로 순차 처리하며 실패 시 뒤의 모델은 중단합니다. 조회 후 원본이 바뀌면 해당 파일은 덮어쓰지 않습니다.";
            RuleSummaryPanel.Visibility = Visibility.Visible;
            _centralRebuildReviewed = true;
            UpdatePending(); MainTabs.SelectedIndex = 1;
            StatusText.Text = $"중앙 재생성 대상 {_models.Count:N0}개를 검토했습니다. 아직 원본을 바꾸지 않았습니다.";
            return;
        }
        _centralRebuildReviewed = false;
        CentralRebuildGrid.Visibility = Visibility.Collapsed; EditsGrid.Visibility = Visibility.Visible;
        if (file.TypePropertyReview is { } typeReview)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("유형속성검토 룰셋을 다시 선택하세요.");
            var snapshots = _models.Select(m => m.Snapshot!).ToList();
            var (path, issueCount) = TypePropertyReviewWorkbook.Save(_loadedRulePath, snapshots, typeReview);
            var settings = typeReview.Settings ?? new TypePropertyReviewSettings();
            var count = snapshots.Sum(m => m.TypePropertyReview!.Types.Count(t => settings.IncludeUnplaced || t.InstanceCount > 0));
            RuleSummary.Text = $"유형속성검토 완료 · {snapshots.Count:N0}개 모델 · 유형 {count:N0}개 · 확인할 셀 {issueCount:N0}개\n" +
                (settings.ShowSummary ? $"첫 시트 ‘{settings.SummarySheetName}’에서 모델별 문제 셀 수를 확인하세요. " : "") +
                "모델별 시트에 점검 사유가 표시됩니다.\n엑셀: " + path;
            RuleSummaryPanel.Visibility = Visibility.Visible;
            ReportBox.AppendText("\n" + RuleSummary.Text + "\n");
            StatusText.Text = "유형속성검토 엑셀을 저장했습니다: " + path;
            MainTabs.SelectedIndex = 2;
            UpdatePending();
            return;
        }
        if (file.RoomReview)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("룸 검토 룰셋을 다시 선택하세요.");
            var snapshots = _models.Select(m => m.Snapshot!).ToList();
            var findings = RoomSpaceAudit.Inspect(snapshots);
            var path = RoomReviewWorkbook.Save(RoomReviewWorkbook.PathForRule(_loadedRulePath), snapshots, findings);
            var roomCount = snapshots.Sum(m => m.Owners.Concat(m.Rows)
                .Where(r => r.Scope == "인스턴스" && r.CategoryKey == RoomUsePlanner.RoomCategory)
                .Select(r => r.OwnerId).Distinct().Count());
            RuleSummary.Text = $"읽기 전용 룸 검토 완료 · {_models.Count:N0}개 모델 · ROOM {roomCount:N0}개 · 확인할 셀 {findings.Count:N0}건\n" +
                $"미배치 룸 {snapshots.Sum(m => RoomReviewRules.UnplacedRooms(m).Count):N0}개 · 엑셀 첫 시트에서 요소 ID·번호·이름과 삭제 요망 안내를 확인하세요.\n" +
                "모델별 시트에 ROOM마다 한 행씩 20열로 기록했습니다. 모델명은 첫 행에만 표시하고, 확인이 필요한 셀은 색으로 강조합니다.\n" +
                "이 룰셋은 용도 및 다른 매개변수를 수정하거나 RVT를 저장·동기화하지 않습니다. 엑셀: " + path;
            RuleSummaryPanel.Visibility = Visibility.Visible;
            ReportBox.AppendText("\n" + RuleSummary.Text + "\n");
            StatusText.Text = "룸 검토 엑셀을 저장했습니다: " + path;
            MainTabs.SelectedIndex = 2;
            UpdatePending();
            return;
        }
        if (file.ProjectBasePointAudit)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("선택한 프로젝트 기준점 점검 룰셋을 다시 불러오세요.");
            var path = ProjectBasePointWorkbook.Save(ProjectBasePointWorkbook.PathForRule(_loadedRulePath), _models.Select(m => m.Snapshot!));
            var failed = _models.Count(m => m.Snapshot!.ProjectBasePointAudit is { } audit &&
                (audit.Status != "확인" || audit.SurveyStatus != "확인"));
            RuleSummary.Text = $"읽기 전용 프로젝트·측량 기준점 점검 완료 · {_models.Count:N0}개 모델 · 확인 필요 {failed:N0}개\n" +
                "첫 시트에는 프로젝트 기준점 좌표·진북각도, 둘째 시트에는 측량 기준점 좌표를 기록했습니다. 좌표는 정수 mm, 각도는 소수 둘째 자리 도 단위입니다. RVT는 변경하지 않았습니다.\n엑셀 파일: " + path;
            RuleSummaryPanel.Visibility = Visibility.Visible;
            ReportBox.AppendText("\n" + RuleSummary.Text + "\n");
            StatusText.Text = "프로젝트·측량 기준점 점검 엑셀을 저장했습니다: " + path;
            MainTabs.SelectedIndex = 2;
            UpdatePending();
            return;
        }
        if (file.MaterialAudit)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("선택한 재료 점검 룰셋을 다시 불러오세요.");
            var findings = _models.SelectMany(m => m.Snapshot!.MaterialAuditItems!).ToList();
            var path = MaterialAuditWorkbook.Save(MaterialAuditWorkbook.PathForRule(_loadedRulePath ?? ""), findings);
            RuleSummary.Text = $"읽기 전용 재료 점검 완료 · {_models.Count:N0}개 모델 · {findings.Count:N0}개 확인 항목\n" +
                $"인스턴스 재료 매개변수 {findings.Count(x => x.Issue == "인스턴스 재료 매개변수"):N0}건 · KAC- 이외 재료 {findings.Count(x => x.Issue == "KAC- 이외 재료"):N0}건 · 확인 필요 {findings.Count(x => x.Issue == "재료 확인 필요"):N0}건\n" +
                "실제 배치된 유형만 묶었으며 배치 요소 수와 예시 ID를 함께 기록했습니다. RVT는 변경하지 않았습니다.\n엑셀 파일: " + path;
            RuleSummaryPanel.Visibility = Visibility.Visible;
            ReportBox.AppendText("\n" + RuleSummary.Text + "\n");
            StatusText.Text = "재료 점검 엑셀을 저장했습니다: " + path;
            MainTabs.SelectedIndex = 2;
            UpdatePending();
            return;
        }
        if (file.RoomUse != null && !ReferenceEquals(file, _loadedRules))
            throw new InvalidOperationException("선택한 용도구분 룰셋을 다시 불러오세요.");
        var available = _models.SelectMany(m => m.Snapshot!.Owners.Concat(m.Snapshot.Rows));
        // 속성규격(버전5)은 값이 아니라 모델별 매개변수 정의 목록으로 평가한다.
        RulePlan plan = file.Version == 5 ? SpecRulePlanner.Plan(file, _models.Select(m => m.Snapshot!), _edits.Values) : RulePlanner.Plan(file, available, _edits.Values, _sample);
        AddRoomFinishMissingReport(plan, file, _loadedRulePath, _models.Select(m => m.Snapshot!));
        string? guardhouseReport = null;
        if (file.GuardhouseRooms)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("초소 룸 정리 룰셋을 다시 불러오세요.");
            guardhouseReport = GuardhouseRoomWorkbook.Save(GuardhouseRoomWorkbook.PathForRule(_loadedRulePath), plan.GuardhouseRoomFindings);
        }
        string? typeCodeReport = null;
        if (file.TypeCodeFix)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("선택한 유형 코드 보정 룰셋을 다시 불러오세요.");
            typeCodeReport = TypeCodeWorkbook.Save(TypeCodeWorkbook.PathForRule(_loadedRulePath), plan.TypeCodeFindings);
        }
        PrepareKacBlankReports(plan);
        AddRoomEstimateReviewNote(plan);
        foreach (var item in _models)
        foreach (var notice in item.Snapshot!.Notices.Where(n => n.StartsWith("다른 사용자 소유로 감지된 대상", StringComparison.Ordinal)))
            plan.Notes.Add($"조회 당시 소유권 안내 — {item.Title}\n{notice}\n실제 적용할 대상은 저장 직전에 다시 확인합니다.");
        foreach (var edit in plan.Edits) _edits[edit.Original.Key] = edit;
        RuleSummary.Text = $"불러온 룰셋: {file.Name}\n대상 파일: {string.Join(", ", _models.Select(m => m.Title))}\n" + string.Join("\n", plan.Notes.Take(file.Version == 5 ? 40 : int.MaxValue)) +
            (file.Version == 5 && plan.Notes.Count > 40 ? $"\n… 확인 항목 전체 {plan.Notes.Count:N0}줄은 ‘처리 결과’ 탭과 검사 결과 파일(CSV)에서 확인하세요." : "") +
            (guardhouseReport == null ? "" : $"\n이름·실명 확인 대상 {plan.GuardhouseRoomFindings.Count:N0}개 · 엑셀: {guardhouseReport}") +
            (typeCodeReport == null ? "" : "\n엑셀 점검 목록: " + typeCodeReport) +
            "\n※ 불러올 당시의 결과입니다. 이후 제외/직접 입력한 내용은 아래 목록이 최종 기준입니다.";
        RuleSummaryPanel.Visibility = Visibility.Visible;
        ReportBox.AppendText("\n" + (file.Version == 5 ? $"불러온 룰셋: {file.Name}\n" + string.Join("\n", plan.Notes) : RuleSummary.Text) + "\n");
        if (file.Version == 5) SaveSpecReport(file, plan);
        UpdatePending(); MainTabs.SelectedIndex = 1;
        StatusText.Text = $"룰셋으로 {plan.Edits.Count:N0}개 변경을 준비했습니다. 기존 값과 바뀔 값을 확인하세요. 아직 저장하지 않았습니다.";
    }
    // 속성규격 검사 결과를 엑셀에서 열 수 있는 CSV로 남긴다. 모델은 바꾸지 않는다.
    private void SaveSpecReport(RuleSet file, RulePlan plan)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SunnyTools", "ParameterManager", "Reports");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"속성규격검사_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            static string Csv(string v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
            var lines = new List<string> { "구분,모델,매개변수,내용,현재,변경 후,근거" };
            foreach (var e in plan.Edits)
                lines.Add(string.Join(",", Csv("정리 예정 · " + e.Original.TypeName), Csv(e.Model), Csv(e.Field), Csv(e.Original.TypeName), Csv(e.Before), Csv(e.Value), Csv(e.Reason)));
            foreach (var note in plan.Notes)
            {
                var text = note.StartsWith("[확인] ", StringComparison.Ordinal) ? note[5..] : note;
                var slash = note.StartsWith("[확인] ", StringComparison.Ordinal) ? text.IndexOf(" / ", StringComparison.Ordinal) : -1;
                lines.Add(string.Join(",", Csv(note.StartsWith("[확인] ", StringComparison.Ordinal) ? "확인 필요(보고만)" : "요약"), Csv(slash > 0 ? text[..slash] : ""), Csv(""), Csv(slash > 0 ? text[(slash + 3)..] : text), Csv(""), Csv(""), Csv(file.Name)));
            }
            File.WriteAllLines(path, lines, new System.Text.UTF8Encoding(true));
            ReportBox.AppendText($"검사 결과 파일: {path}\n");
            StatusText.Text = "속성규격 검사 결과를 저장했습니다: " + path;
        }
        catch (Exception ex) { ReportBox.AppendText("검사 결과 파일 저장 실패: " + ex.Message + "\n"); }
    }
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
        ApplyButton.IsEnabled = !_busy && !_sample && (_additionalRules.Count == 0 || _batchReviewed) && _loadedRules?.ValueAudit == null && _loadedRules?.MaterialAudit != true && _loadedRules?.ProjectBasePointAudit != true && _loadedRules?.RoomReview != true && _loadedRules?.TypePropertyReview == null &&
            (_loadedRules?.ProjectParameterTransfer == true ? transferCount > 0 : rebuildReady || applicableCount > 0) && !_worker.NeedsAttention;
        ApplyButton.Content = _loadedRules?.ProjectParameterTransfer == true ? "프로젝트 매개변수 전송 · 중앙 동기화" : _loadedRules?.RebuildCentral == true ? "새 중앙으로 교체 · 동기화" : "RVT에 저장 · 중앙 동기화";
        ReviewButton.IsEnabled = !_busy && (_loadedRules?.ProjectParameterTransfer == true ? _transferReviewed : rebuildReady || _edits.Count > 0);
        ReviewButton.Content = _loadedRules?.ProjectParameterTransfer == true ? $"③ 기본 전송 검토 ({transferCount:N0})" : rebuildReady ? $"③ 중앙 재생성 검토 ({_models.Count:N0})" : $"③ 변경 내용 확인 ({_edits.Count:N0})";
        WelcomePanel.Visibility = _models.Count == 0 && !_busy ? Visibility.Visible : Visibility.Collapsed;
        RulesButton.IsEnabled = !_busy;
        AddRulesButton.IsEnabled = !_busy && _loadedRules != null && _loadedRules.ValueAudit == null;
        var unreadCount = _models.Count(m => m.Snapshot == null && !m.ReadFailed);
        ReadButton.Visibility = _loadedRules?.ValueAudit == null ? Visibility.Visible : Visibility.Collapsed;
        ReadButton.IsEnabled = !_busy && !_sample && unreadCount > 0;
        ReviewRulesButton.Content = _loadedRules?.ValueAudit != null ? "값 검토 · 엑셀 저장" : "룰셋 변경 검토";
        ReviewRulesButton.IsEnabled = !_busy && _loadedRules != null && (_loadedRules.ProjectParameterTransfer
            ? _models.Count > 1 : _models.Count > 0 && (_loadedRules.ValueAudit != null || _models.All(m => m.Snapshot != null && !m.Snapshot.RequiresRequery)));
        RulesButton.Content = _loadedRules == null ? "룰셋 먼저 불러오기" : "룰셋 바꾸기";
        WelcomeRulesButton.Content = _loadedRules == null ? "1. 룰셋 먼저 불러오기" : "선택한 룰셋 바꾸기";
        WelcomeRulesPanel.Visibility = _loadedRules == null ? Visibility.Collapsed : Visibility.Visible;
        var selectedNames = string.Join(" + ", SelectedRules().Select(r => r.Name));
        WelcomeRulesName.Text = selectedNames;
        QuerySummary.FontWeight = _loadedRules == null ? FontWeights.Normal : FontWeights.SemiBold;
        QuerySummary.Foreground = new System.Windows.Media.SolidColorBrush(_loadedRules == null ? System.Windows.Media.Color.FromRgb(104, 119, 133) : System.Windows.Media.Color.FromRgb(40, 100, 61));
        QuerySummary.Text = _loadedRules == null ? "조회 방식: 전체 항목 · 룰셋을 먼저 불러오면 필요한 항목만 조회합니다." :
            "✓ 룰셋 선택 완료: " + _loadedRules.Name + " · 다음 조회에 사용 (모델 적용 전) · " + (_loadedRules.ProjectParameterTransfer ? "기준 RVT 1개 → 나머지 RVT · Revit 기본 표준 전송의 프로젝트 매개변수 항목" : _loadedRules.RebuildCentral ? "작업세트 유지 · 새 중앙 재생성" : _loadedRules.ProjectBasePointAudit ? "프로젝트·측량 기준점 공유대지 점검·엑셀 2개 시트" : _loadedRules.TypePropertyReview != null ? "유형명·선택 속성 · 읽기 전용 엑셀" : _loadedRules.RoomReview ? "ROOM 전체 · 읽기 전용 20열 엑셀" : _loadedRules.RoomUse?.SpaceClassification == true ? "Room 실명 기준 용도·공간분류코드 판정·변경" : _loadedRules.RoomUse != null ? "Room 실명 기준 용도 판정·변경" : _loadedRules.Version == 5 ? $"{(_loadedRules.Spec!.RemoveOnly ? "정확한 이름 삭제 전용" : "매개변수 정의 검사")} ({SpecRulePlanner.EntryCount(_loadedRules.Spec):N0}개)" : _loadedRules.TypeCodeFix ? "세 자리 유형 코드 점검·이름 보정·엑셀 목록" : _loadedRules.Cleanup ? "유형명·총 두께·작업세트·ID 데이터·룸 경계·IFC" + (_loadedRules.PreserveWorksets.Count > 0 ? " · 00_외장 유지" : "") : string.Join(", ", QueryPlan.FromRules(_loadedRules).Names));
        QuerySummary.ToolTip = QuerySummary.Text + "\n선택 조회에 없는 항목은 미조회이며 빈 값이 아닙니다. RVT 자체를 여는 시간은 별도로 필요합니다.";
        if (_additionalRules.Count > 0) QuerySummary.Text = $"룰셋 {_additionalRules.Count + 1}개 선택 · {selectedNames}";
        QuerySummary.ToolTip = selectedNames;
        FileSummary.Text = _models.Count == 0 ? "파일을 모두 추가한 뒤 조회하세요." : _loadedRules?.ProjectParameterTransfer == true ?
            $"{_models.Count}개 파일 · 정의 조회 {_models.Count(m => m.Snapshot?.Definitions != null)}개 · 기준 선택: {(SourceCombo.SelectedItem as ModelItem)?.Title ?? "없음"}" :
            $"{_models.Count}개 파일 · {_models.Count(m => m.Snapshot != null)}개 읽음" +
            (_sample ? " · 연습 중 (실제 저장 불가)" : unreadCount > 0 && _loadedRules?.ValueAudit == null ? $" · 조회 대기 {unreadCount:N0}개" : "");
    }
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
    private async void ApplyChanges(object sender, RoutedEventArgs e)
    {
        if (_loadedRules?.ValueAudit != null) return;
        if (_loadedRules?.ProjectParameterTransfer == true) { await ApplyProjectParameterTransfer(); return; }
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
        if (_loadedRules?.Version is not (4 or 7)) throw new InvalidOperationException("유형 이름 룰셋을 다시 선택하고 변경 내용을 검토하세요.");
        var available = snapshots.SelectMany(m => m.Owners.Concat(m.Rows));
        var expected = RulePlanner.Plan(_loadedRules, available, [], _sample).Edits.ToDictionary(e => e.Original.Key);
        foreach (var edit in edits)
            if (!edit.KacCleanup || !expected.TryGetValue(edit.Original.Key, out var proposed) || proposed.Value != edit.Value || proposed.ReferenceKey != edit.ReferenceKey)
                throw new InvalidOperationException("유형 정리 룰셋과 변경 목록이 일치하지 않습니다. 기존 작업세트 변경을 제외하고 룰셋으로 다시 검토하세요.");
    }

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
        if (file.LoadedRules != null) RuleBatch.Query([file.LoadedRules, .. file.AdditionalRules.Select(r => r.File)]);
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
        _models.Clear(); _edits.Clear(); _sample = file.Sample; _loadedRules = file.LoadedRules; _additionalRules = file.AdditionalRules; _batchReviewed = false; _loadedRulePath = file.LoadedRulePath; _centralRebuildReviewed = false; RuleSummaryPanel.Visibility = Visibility.Collapsed;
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
        _edits.Clear(); _models.Clear(); _sample = true; _loadedRules = null; _loadedRulePath = null; _additionalRules.Clear(); RuleSummaryPanel.Visibility = Visibility.Collapsed;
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
