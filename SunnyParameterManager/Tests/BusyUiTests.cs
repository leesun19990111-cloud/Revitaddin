using SunnyParameterManager.Core;
using SunnyParameterManager.Desktop;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

internal static class BusyUiTests
{
 public static void Run(Action<bool, string> check, Action<Action, string> reject, Action<Window, string, int, int> render)
 {
  var w = new MainWindow();
  T Control<T>(string name) where T : FrameworkElement => (T)w.FindName(name);
  void Call(string method) => typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, [w, new RoutedEventArgs()]);
  var rules = CleanupPlanner.Rules();
  w.SelectRules(rules);
  check(Control<Border>("WelcomeRulesPanel").Visibility == Visibility.Visible && Control<TextBlock>("WelcomeRulesName").Text == rules.Name, "조회 전 중앙 안내에 선택 룰셋 이름 표시");
  check(Control<Button>("RulesButton").Content.ToString() == "룰셋 바꾸기" && Control<TextBlock>("QuerySummary").Text.Contains("선택 완료"), "버튼·고정 머리글에 선택 완료 피드백");
  render(w, "rules-selected-welcome-1080", 1080, 700);
  reject(() => w.SelectRules(new RuleSet { Version = 99 }), "잘못된 룰셋 선택 거부");
  check(Control<TextBlock>("WelcomeRulesName").Text == rules.Name, "선택 실패 시 기존 선택 표시 유지");
  Call("UseFullQuery");
  check(Control<Border>("WelcomeRulesPanel").Visibility == Visibility.Collapsed && !Control<TextBlock>("QuerySummary").Text.Contains("선택 완료"), "룰셋 해제 시 완료 표시 해제");
  w.SelectRules(rules); w.LoadSample();
  check(Control<Border>("WelcomeRulesPanel").Visibility == Visibility.Collapsed, "샘플 전환 시 이전 룰셋 표시 초기화");
  var list = Control<ListBox>("ModelsList");
  var models = (ObservableCollection<ModelItem>)list.ItemsSource;
  for (int i = 3; i <= 60; i++) models.Add(new() { Path = $"검증_모델_{i:00}.rvt", Status = i == 3 ? "조회 중…" : "조회 전" });
  w.SelectRules(rules);
  render(w, "files-before-query-1080", 1080, 700);
  var scroll = Descendants<ScrollViewer>(list).First();
  list.SelectedIndex = 0;
  var grid = Control<DataGrid>("ValuesGrid"); var beforeRows = grid.ItemsSource;
  var tabs = Control<TabControl>("MainTabs");
  var report = Control<TextBox>("ReportBox");
  var worker = (WorkerClient)typeof(MainWindow).GetField("_worker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
  void LayoutReport()
  {
   var content = (FrameworkElement)w.Content;
   content.Measure(new Size(1080, 700)); content.Arrange(new Rect(0, 0, 1080, 700)); content.UpdateLayout();
   w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(content.UpdateLayout));
  }
  bool AtReportEnd(ScrollViewer log) => log.ScrollableHeight > 0 && log.ScrollableHeight - log.VerticalOffset < 1;
  var run = typeof(MainWindow).GetMethod("Run", BindingFlags.Instance | BindingFlags.NonPublic)!;
  var task = (Task)run.Invoke(w, [new Func<Task>(() =>
  {
   check(list.IsEnabled && scroll.IsEnabled && Control<Grid>("WorkspacePanel").IsEnabled, "실제 실행 잠금 중 파일 목록·스크롤 활성");
   check(new[] { "TopActions", "FileActions", "ValuesTab", "ChangesTab", "GroupRestrictionsTab", "OpenLogsButton", "WelcomePanel", "ShowAllModelsButton", "ReviewButton", "ApplyButton" }.All(n => !Control<FrameworkElement>(n).IsEnabled), "조회 중 파일 변경·룰셋·편집·저장 잠금 유지");
   check(tabs.SelectedItem == Control<TabItem>("ResultsTab") && report.IsEnabled && report.IsReadOnly,
       "작업 시작 시 읽기 전용 처리 결과 탭을 활성 상태로 표시");
   report.AppendText("\n" + string.Join("\n", Enumerable.Range(1, 100).Select(i => $"진행 기록 {i}")) + "\n");
   LayoutReport();
   var log = Descendants<ScrollViewer>(report).First();
   check(AtReportEnd(log), "작업 중 긴 처리 기록이 추가되면 실제 처리 결과 스크롤이 하단에 도달");
   report.ScrollToHome(); LayoutReport();
   check(log.VerticalOffset < 1, "다음 진행 기록이 오기 전에는 이전 기록을 볼 수 있음");
   var stage = (Action<string>)typeof(WorkerClient).GetProperty("StageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(worker)!;
   stage("중앙 동기화 시작");
   worker.Progress?.Invoke("중앙 동기화 시작 · 00:01");
   LayoutReport();
   check(AtReportEnd(log) && report.Text.TrimEnd().EndsWith("중앙 동기화 시작") &&
       Control<TextBlock>("StatusText").Text.EndsWith("00:01"), "실시간 단계는 최신 줄에 표시하고 경과 시간은 상태줄에 갱신");
   reject(() => w.SelectRules(rules), "조회 중 룰셋 교체 방어 유지");
   scroll.ScrollToTop(); list.UpdateLayout();
   scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.MouseWheelEvent });
   list.UpdateLayout();
   check(scroll.VerticalOffset > 0, "조회 중 실제 WPF 휠 이벤트로 목록 이동");
   scroll.ScrollToEnd(); list.UpdateLayout();
   check(scroll.VerticalOffset > 20 && Descendants<ScrollBar>(list).Any(b => b.Orientation == Orientation.Vertical && b.IsEnabled), "조회 중 파일 끝까지 스크롤·스크롤바 활성");
   list.SelectedIndex = 1;
   check(ReferenceEquals(beforeRows, grid.ItemsSource), "조회 중 목록 탐색은 편집 행을 재생성하지 않음");
   render(w, "files-during-query-1080", 1080, 700);
   check(Control<Button>("StopTaskButton").IsEnabled, "작업 중 잠긴 편집 영역 밖 중지 버튼 활성");
   Call("RequestTaskStop");
   check(!Control<Button>("StopTaskButton").IsEnabled && Control<Button>("StopTaskButton").Content.ToString() == "중지 요청됨" && Control<TextBlock>("StopStatusText").Visibility == Visibility.Visible, "중지 요청 상태 즉시 표시·중복 요청 차단");
   check(Control<TextBlock>("StopStatusText").Text.Contains("소유권 반환") && list.IsEnabled &&
       report.IsEnabled && !Control<TabItem>("ValuesTab").IsEnabled, "중지 요청 중 현재 작업 보호·결과와 목록 스크롤 유지");
   render(w, "stop-requested-1080", 1080, 700);
   return Task.CompletedTask;
  })])!;
  task.GetAwaiter().GetResult();
  check(Control<TabItem>("ValuesTab").IsEnabled && Control<TabItem>("ChangesTab").IsEnabled &&
      Control<StackPanel>("FileActions").IsEnabled && Control<StackPanel>("TopActions").IsEnabled, "작업 종료 후 조작 복원");
  LayoutReport();
  check(AtReportEnd(Descendants<ScrollViewer>(report).First()), "작업이 끝나기 직전에 추가된 기록도 하단에 표시");
  report.ScrollToHome(); LayoutReport();
  check(Descendants<ScrollViewer>(report).First().VerticalOffset < 1, "작업 종료 후에는 이전 결과로 이동 가능");
  check(grid.Items.Cast<ParameterRow>().All(r => r.ModelPath == models[1].Path) && grid.Items.Count > 0, "작업 종료 후 선택 파일과 표시 행 일치");
  check(Control<TextBlock>("QuerySummary").Text.Contains(rules.Name), "조회 후에도 선택 룰셋 이름 유지");
  check(!Control<Button>("StopTaskButton").IsEnabled && Control<TextBlock>("StopStatusText").Text.Contains("미처리 파일"), "중지 처리 종료 후 미처리 항목 보존 안내");
  var nextTask = (Task)run.Invoke(w, [new Func<Task>(() => { check(Control<Button>("StopTaskButton").IsEnabled && Control<TextBlock>("StopStatusText").Visibility == Visibility.Collapsed, "새 작업 시작 시 이전 중지 요청 초기화"); return Task.CompletedTask; })])!;
  nextTask.GetAwaiter().GetResult();
  w.Close();
 }
 private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
 {
  for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
  {
   var child = VisualTreeHelper.GetChild(parent, i);
   if (child is T match) yield return match;
   foreach (var nested in Descendants<T>(child)) yield return nested;
  }
 }
}
