using Microsoft.Win32;
using SunnyParameterManager.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SunnyParameterManager.Desktop;

public partial class MainWindow
{
    private List<RuleSet> SelectedRules() => _loadedRules == null ? [] : [_loadedRules, .. _additionalRules.Select(r => r.File)];

    private void ClearRuleSelection()
    {
        _loadedRules = null;
        _loadedRulePath = null;
        _additionalRules.Clear();
        _selectedRuleQuery = null;
        _batchReviewed = false;
    }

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
        var query = RuleBatch.Query(selection.Select(r => r.File).ToList());
        if (!_sample && selection.Any(r => r.File.SampleOnly)) throw new InvalidOperationException("연습용 룰셋은 샘플 모드에서만 사용하세요.");
        SelectRules(selection[0].File, selection[0].Path, selection.Skip(1).ToList(), query);
        if (_additionalRules.Count > 0)
        {
            StatusText.Text = "여러 룰셋을 선택했습니다. 대상 파일을 조회한 뒤 ‘룰셋 변경 검토’를 누르세요.";
            return;
        }
        var file = selection[0].File;
        if (file.GetKind() is not (RuleKind.ValueAudit or RuleKind.ProjectParameterTransfer) && _models.Count > 0 &&
            _models.All(model => model.Snapshot is { RequiresRequery: false } snapshot && query.CanReview(snapshot)))
            PrepareRules(file);
    });
    public void SelectRules(RuleSet file, string? sourcePath = null) => SelectRules(file, sourcePath, [], null);

    private void SelectRules(RuleSet file, string? sourcePath, List<RuleSelection> additional, QueryPlan? query)
    {
        if (_busy) throw new InvalidOperationException("조회가 끝난 뒤 룰셋을 바꾸세요.");
        query ??= QueryPlan.FromRules(file);
        if (file.SampleOnly && !_sample) throw new InvalidOperationException("연습용 룰셋은 샘플 모드에서만 사용하세요.");
        if (file.ValueAudit != null && _sample) throw new InvalidOperationException("값 검토는 실제 RVT 파일을 선택해 실행하세요.");
        if (file.OpeningHostAudit && _sample) throw new InvalidOperationException("호스트 절단 점검은 실제 RVT 파일을 선택해 실행하세요.");
        if ((file.MaterialAudit || file.ProjectBasePointAudit || file.RebuildCentral || file.ProjectParameterTransfer || file.RoomReview || file.TypePropertyReview != null || file.ValueAudit != null || file.OpeningHostAudit) && _edits.Count > 0)
            throw new InvalidOperationException("이 전용 룰셋은 기존 변경 예정과 함께 진행할 수 없습니다. 변경을 먼저 적용·제외하거나 작업 파일로 보관하세요.");
        if (file.Spec?.RemoveOnly == true && _edits.Values.Any(e => e.DefinitionFix?.Action != SpecRulePlanner.ActionRemove || e.DefinitionFix.Removal == null))
            throw new InvalidOperationException("기존 변경 예정이 남아 있어 삭제 전용 룰셋으로 바꾸지 않았습니다. ‘변경 내용 확인’에서 기존 변경을 제외한 뒤 불러오세요.");
        _loadedRules = file;
        _additionalRules = additional;
        _selectedRuleQuery = query;
        _batchReviewed = false;
        _centralRebuildReviewed = false;
        InvalidateProjectTransfer();
        CentralRebuildGrid.Visibility = ProjectTransferGrid.Visibility = Visibility.Collapsed; EditsGrid.Visibility = Visibility.Visible;
        CopyExpander.IsExpanded = file.ProjectParameterTransfer;
        TransferSourceHint.Visibility = file.ProjectParameterTransfer ? Visibility.Visible : Visibility.Collapsed;
        EditActions.Visibility = file.ProjectParameterTransfer || file.ValueAudit != null || file.OpeningHostAudit ? Visibility.Collapsed : Visibility.Visible;
        ReviewExplanation.Text = file.ValueAudit != null ? "중앙모델의 이름·매개변수·문자에서 일치 항목을 찾아 모델별 엑셀을 저장합니다. 중앙모델명을 클릭하면 상세 시트로 이동합니다." : file.GuardhouseRooms ? "파일명에 초소 또는 망루가 포함된 RVT의 룸을 정리합니다. 배치된 룸의 번호는 001로 설정하고 미배치 룸은 삭제 예정으로 표시합니다." : file.TypePropertyReview != null ? "룰셋에 지정된 유형명과 매개변수를 모델별 엑셀로 검토합니다." : file.RoomReview ? "ROOM 전체를 모델별 20열 엑셀로 저장합니다. RVT 값은 변경하지 않습니다." : file.ProjectParameterTransfer
            ? "기준 파일과 대상 파일을 확인합니다. 적용할 때 각 대상에서 Revit 기본 '프로젝트 표준 전송'을 실행하고 '프로젝트 매개변수'만 선택합니다."
            : file.RoomUse?.Finish != null ? "실명으로 용도·공간분류코드를 판정하고, 건물·층·실명이 대응하는 마감표에서 바닥·걸레받이·벽·천장 값을 가져옵니다. 변경 검토에서 원본 시트와 행을 확인하세요."
            : file.RoomUse?.EstimateUncertain == true ? "애매한 실명의 임시값과 근거를 변경 목록에서 확인하세요. 최종 적용 후 룰셋 폴더에 결과 엑셀을 저장합니다."
            : file.RoomUse?.SpaceClassification == true ? "실명으로 용도와 공간분류코드를 판정합니다. 각 필드의 기존 값·제안 값·근거를 확인한 뒤 저장하세요. 공간분류코드를 확정할 수 없는 룸은 기존 값을 유지합니다."
            : "아래 변경만 저장합니다. 기존 값과 바뀔 값을 확인한 뒤 ‘RVT에 저장’을 누르세요.";
        _loadedRulePath = sourcePath;
        if (file.OpeningHostAudit)
            ReviewExplanation.Text = "A 모델의 절단 경고와 호스트 참조가 없는 문·창을 엑셀로 저장합니다. 이름이 같은 분리 전 SA 원본을 함께 추가하면 대응 요소도 확인합니다.";
        RuleSummaryPanel.Visibility = Visibility.Collapsed;
        UpdatePending();
        StatusText.Text = file.ProjectParameterTransfer ? "기준 파일을 ‘다른 파일에서 값 가져오기’에서 고르고 ‘룰셋 변경 검토’를 누르세요." : _models.Count == 0 ? "룰셋 준비 완료. 이제 RVT 파일을 선택하세요." :
            file.ValueAudit != null ? "값 검토 룰셋을 불러왔습니다. ‘값 검토 · 엑셀 저장’을 누르세요." :
            "룰셋 준비 완료. 필요한 항목이 부족하면 ‘파일 관리 → 다시 조회’를 누르세요.";
    }
    private void UseFullQuery(object sender, RoutedEventArgs e) => Guard(() =>
    {
        ClearRuleSelection();
        _centralRebuildReviewed = false;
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
        var query = _selectedRuleQuery!;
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
            var (path, _) = SaveRoomReview(review.File, review.Path, snapshots);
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
        if (file.OpeningHostAudit) { PrepareOpeningHostAudit(file); return; }
        if (file.ProjectParameterTransfer) throw new InvalidOperationException("기준 파일을 고른 뒤 상단 ‘룰셋 변경 검토’를 누르세요.");
        if (_busy) throw new InvalidOperationException("진행 중인 파일 작업이 끝난 후 불러오세요.");
        if (_models.Any(m => m.Snapshot?.RequiresRequery == true)) throw new InvalidOperationException("실패한 파일의 원인을 확인하고 다시 조회한 뒤 룰셋을 불러오세요.");
        if (_models.Count == 0 || _models.Any(m => m.Snapshot == null))
            throw new InvalidOperationException("모든 대상 파일을 먼저 읽어야 합니다. 실패하거나 중복된 파일은 ‘파일 관리’에서 제외하세요.");
        var snapshots = _models.Select(m => m.Snapshot!).ToList();
        QueryPlan.RequireCoverage(snapshots, file);
        if (file.RebuildCentral)
        {
            if (!ReferenceEquals(file, _loadedRules) || _sample || _edits.Count > 0)
                throw new InvalidOperationException("중앙 재생성 룰셋을 새로 선택하고 기존 변경 예정 없이 실제 파일을 조회하세요.");
            foreach (var snapshot in snapshots) CentralRebuildPlanner.Validate(snapshot);
            CentralRebuildGrid.ItemsSource = snapshots;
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
            var (path, issueCount) = TypePropertyReviewWorkbook.Save(_loadedRulePath, snapshots, typeReview);
            var settings = typeReview.Settings ?? new TypePropertyReviewSettings();
            var count = snapshots.Sum(m => m.TypePropertyReview!.Types.Count(t => settings.IncludeUnplaced || t.InstanceCount > 0));
            ShowRuleReport($"유형속성검토 완료 · {snapshots.Count:N0}개 모델 · 유형 {count:N0}개 · 확인할 셀 {issueCount:N0}개\n" +
                (settings.ShowSummary ? $"첫 시트 ‘{settings.SummarySheetName}’에서 모델별 문제 셀 수를 확인하세요. " : "") +
                "모델별 시트에 점검 사유가 표시됩니다.\n엑셀: " + path, "유형속성검토", path);
            return;
        }
        if (file.RoomReview)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("룸 검토 룰셋을 다시 선택하세요.");
            var (path, issueCount) = SaveRoomReview(file, _loadedRulePath, snapshots);
            var roomCount = snapshots.Sum(m => RoomReviewRules.Rooms(m).Count());
            ShowRuleReport($"읽기 전용 룸 검토 완료 · {_models.Count:N0}개 모델 · ROOM {roomCount:N0}개 · 확인할 셀 {issueCount:N0}건\n" +
                $"미배치 룸 {snapshots.Sum(m => RoomReviewRules.UnplacedRooms(m).Count):N0}개 · 엑셀 첫 시트에서 요소 ID·번호·이름과 삭제 요망 안내를 확인하세요.\n" +
                "모델별 시트에 ROOM마다 한 행씩 20열로 기록했습니다. 모델명은 첫 행에만 표시하고, 확인이 필요한 셀은 색으로 강조합니다.\n" +
                "이 룰셋은 용도 및 다른 매개변수를 수정하거나 RVT를 저장·동기화하지 않습니다. 엑셀: " + path, "룸 검토", path);
            return;
        }
        if (file.ProjectBasePointAudit)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("선택한 프로젝트 기준점 점검 룰셋을 다시 불러오세요.");
            var path = ProjectBasePointWorkbook.Save(ProjectBasePointWorkbook.PathForRule(_loadedRulePath), snapshots);
            var failed = snapshots.Count(m => m.ProjectBasePointAudit is { } audit &&
                (audit.Status != "확인" || audit.SurveyStatus != "확인"));
            ShowRuleReport($"읽기 전용 프로젝트·측량 기준점 점검 완료 · {_models.Count:N0}개 모델 · 확인 필요 {failed:N0}개\n" +
                "첫 시트에는 프로젝트 기준점 좌표·진북각도, 둘째 시트에는 측량 기준점 좌표를 기록했습니다. 좌표는 정수 mm, 각도는 소수 둘째 자리 도 단위입니다. RVT는 변경하지 않았습니다.\n엑셀 파일: " + path, "프로젝트·측량 기준점 점검", path);
            return;
        }
        if (file.MaterialAudit)
        {
            if (!ReferenceEquals(file, _loadedRules)) throw new InvalidOperationException("선택한 재료 점검 룰셋을 다시 불러오세요.");
            var findings = snapshots.SelectMany(m => m.MaterialAuditItems!).ToList();
            var path = MaterialAuditWorkbook.Save(MaterialAuditWorkbook.PathForRule(_loadedRulePath ?? ""), findings);
            ShowRuleReport($"읽기 전용 재료 점검 완료 · {_models.Count:N0}개 모델 · {findings.Count:N0}개 확인 항목\n" +
                $"인스턴스 재료 매개변수 {findings.Count(x => x.Issue == "인스턴스 재료 매개변수"):N0}건 · KAC- 이외 재료 {findings.Count(x => x.Issue == "KAC- 이외 재료"):N0}건 · 확인 필요 {findings.Count(x => x.Issue == "재료 확인 필요"):N0}건\n" +
                "실제 배치된 유형만 묶었으며 배치 요소 수와 예시 ID를 함께 기록했습니다. RVT는 변경하지 않았습니다.\n엑셀 파일: " + path, "재료 점검", path);
            return;
        }
        if (file.RoomUse != null && !ReferenceEquals(file, _loadedRules))
            throw new InvalidOperationException("선택한 용도구분 룰셋을 다시 불러오세요.");
        var available = snapshots.SelectMany(m => m.Owners.Concat(m.Rows));
        // 속성규격(버전5)은 값이 아니라 모델별 매개변수 정의 목록으로 평가한다.
        var definitionReview = file.GetKind() == RuleKind.PropertyDefinitions;
        RulePlan plan = definitionReview ? SpecRulePlanner.Plan(file, snapshots, _edits.Values) : RulePlanner.Plan(file, available, _edits.Values, _sample);
        AddRoomFinishMissingReport(plan, file, _loadedRulePath, snapshots);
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
        RuleSummary.Text = $"불러온 룰셋: {file.Name}\n대상 파일: {string.Join(", ", _models.Select(m => m.Title))}\n" + string.Join("\n", plan.Notes.Take(definitionReview ? 40 : int.MaxValue)) +
            (definitionReview && plan.Notes.Count > 40 ? $"\n… 확인 항목 전체 {plan.Notes.Count:N0}줄은 ‘처리 결과’ 탭과 검사 결과 파일(CSV)에서 확인하세요." : "") +
            (guardhouseReport == null ? "" : $"\n이름·실명 확인 대상 {plan.GuardhouseRoomFindings.Count:N0}개 · 엑셀: {guardhouseReport}") +
            (typeCodeReport == null ? "" : "\n엑셀 점검 목록: " + typeCodeReport) +
            "\n※ 불러올 당시의 결과입니다. 이후 제외/직접 입력한 내용은 아래 목록이 최종 기준입니다.";
        RuleSummaryPanel.Visibility = Visibility.Visible;
        ReportBox.AppendText("\n" + (definitionReview ? $"불러온 룰셋: {file.Name}\n" + string.Join("\n", plan.Notes) : RuleSummary.Text) + "\n");
        if (definitionReview) SaveSpecReport(file, plan);
        UpdatePending(); MainTabs.SelectedIndex = 1;
        StatusText.Text = $"룰셋으로 {plan.Edits.Count:N0}개 변경을 준비했습니다. 기존 값과 바뀔 값을 확인하세요. 아직 저장하지 않았습니다.";
    }
    // 속성규격 검사 결과를 엑셀에서 열 수 있는 CSV로 남긴다. 모델은 바꾸지 않는다.
    private void PrepareOpeningHostAudit(RuleSet file)
    {
        if (_busy || _sample || !ReferenceEquals(file, _loadedRules) || _edits.Count > 0)
            throw new InvalidOperationException("호스트 절단 점검 룰셋을 다시 선택한 뒤 분리 파일을 조회하세요.");
        var candidates = OpeningHostTargets().ToList();
        if (!candidates.Any(IsOpeningDestination))
            throw new InvalidOperationException("파일명에 A 또는 EX 공정 코드가 있는 분리 RVT를 등록하세요.");
        if (!candidates.All(OpeningHostReadFinished))
            throw new InvalidOperationException("호스트 절단 점검 룰셋을 선택한 상태에서 필요한 RVT를 다시 조회하세요.");
        var models = candidates.Select(m => new OpeningHostModel(m.Snapshot?.Title ?? m.Title,
            m.ReadFailed ? null : m.Snapshot?.OpeningHosts, m.Status)).ToList();
        if (file.OpeningSplit is { } settings)
        {
            var split = OpeningSplitAudit.Review(models, settings);
            var output = OpeningHostWorkbook.SaveSplit(_loadedRulePath, split);
            ShowRuleReport($"분리 모델 호스트 절단 점검 · A·EX 모델 {split.Count:N0}개\n" +
                $"구조벽 위치·형상 검사 {split.Sum(r => r.Probed):N0}쌍 · 확인 항목 {split.Sum(r => r.Findings.Count):N0}행\n엑셀: {output}",
                "호스트 절단 점검", output);
            return;
        }
        var reports = OpeningHostAudit.Review(models);
        var path = OpeningHostWorkbook.Save(_loadedRulePath, reports);
        ShowRuleReport($"호스트 절단 점검 · A 모델 {reports.Count:N0}개\n" +
            $"Revit 절단 경고 {reports.Sum(r => r.Warnings.Count):N0}개 · 호스트 참조 없는 문·창 {reports.Sum(r => r.Model.Data?.WithoutHost.Count ?? 0):N0}개\n" +
            $"SA 원본에만 있는 구조벽 호스트 요소 {reports.Sum(r => r.Missing.Count):N0}개 · 미조회 {reports.Count(r => r.Model.Data == null):N0}개\n엑셀: {path}",
            "호스트 절단 점검", path);
    }

    private IEnumerable<ModelItem> OpeningHostTargets() =>
        _models.Where(m => OpeningHostAudit.ModelName(m.Snapshot?.Title ?? m.Title).Role switch
        {
            "A" or "SA" => true,
            "EX" or "S" => _loadedRules?.OpeningSplit != null,
            _ => false
        });

    private static bool IsOpeningDestination(ModelItem m) => OpeningHostAudit.ModelName(m.Snapshot?.Title ?? m.Title).Role is "A" or "EX";

    private bool OpeningHostReportReady() => OpeningHostTargets().Any(IsOpeningDestination) &&
        OpeningHostTargets().All(OpeningHostReadFinished);

    private bool OpeningHostReadFinished(ModelItem item) => item.ReadFailed ||
        item.Snapshot is { RequiresRequery: false } snapshot && _selectedRuleQuery?.CanReview(snapshot) == true;

    private static (string Path, int Issues) SaveRoomReview(RuleSet file, string? source, IReadOnlyList<ModelSnapshot> snapshots)
    {
        var fields = file.RoomReviewFields;
        var findings = RoomSpaceAudit.Inspect(snapshots, fields);
        return (RoomReviewWorkbook.Save(RoomReviewWorkbook.PathForRule(source), snapshots, findings, fields), findings.Count);
    }

    private void ShowRuleReport(string summary, string report, string path)
    {
        RuleSummary.Text = summary;
        RuleSummaryPanel.Visibility = Visibility.Visible;
        ReportBox.AppendText("\n" + summary + "\n");
        StatusText.Text = report + " 엑셀을 저장했습니다: " + path;
        MainTabs.SelectedIndex = 2;
        UpdatePending();
    }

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
}
