using System.ComponentModel;
using System.Text;
using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.Application.Devices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdbMirrorStudio.App;

public sealed partial class PerformancePanel : UserControl
{
    internal bool IsShowingReport => ReportView.Visibility == Visibility.Visible;
    internal event Action? ViewChanged;
    internal FrameworkElement LiveViewButton => LiveTab;

    internal FrameworkElement TakeViewSwitcher()
    {
        PerformanceLayout.Children.Remove(ViewSwitcher);
        return ViewSwitcher;
    }
    private readonly List<MetricCard> _cards = [];
    private readonly List<ReportMetricCard> _reportCards = [];
    private readonly HashSet<PerformanceMetric> _reportMetrics = [.. PerformanceMetrics.All];
    private readonly Dictionary<PerformanceMetric, PerformanceSample?> _reportExtremes = [];
    private MainViewModel? _model;
    private DevicePerformanceReport? _report;
    private readonly HashSet<PerformanceMetric> _visibleMetrics = [.. PerformanceMetrics.All];
    private bool _updatingHistory;
    private bool _drawingReport;
    private bool _ready;
    private bool _recentLiveRange;
    private bool _updatingLiveSlider;
    private PerformanceSample? _liveInspection;
    private int _cardColumns;
    private int _reportColumns;
    private int _contextColumns;

    public PerformancePanel()
    {
        InitializeComponent();
        foreach (var metric in PerformanceMetrics.All)
        {
            var title = MetricTitle(metric, out var key);
            var value = Text("—", "MaterialSectionTitleStyle");
            value.FontSize = 23;
            value.TextWrapping = TextWrapping.NoWrap;
            value.Inlines.Clear();
            var number = new Run();
            var unit = new Run { FontSize = 11 };
            value.Inlines.Add(number);
            value.Inlines.Add(unit);
            var reading = new Viewbox
            {
                Child = value, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var average = Text(string.Empty, "MaterialCaptionStyle");
            var detail = Text(string.Empty, "MaterialCaptionStyle");
            var content = new StackPanel { Spacing = 3 };
            foreach (var item in new UIElement[] { title, reading, average, detail }) content.Children.Add(item);
            var button = new Button
            {
                Content = content, Padding = new Thickness(9), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
            };
            button.Click += (_, _) =>
            {
                if (!_visibleMetrics.Remove(metric)) _visibleMetrics.Add(metric);
                UpdateMetricSelection();
                RenderLive();
            };
            MetricCards.Children.Add(button);
            _cards.Add(new(metric, button, key, value, number, unit, average, detail));
            AddReportMetricCard(metric);
        }
        DataContextChanged += (_, _) => BindModel(DataContext as MainViewModel);
        Loaded += (_, _) => BindModel(DataContext as MainViewModel);
        Unloaded += (_, _) => BindModel(null);
        SizeChanged += (_, _) => ArrangePanels();
        ActualThemeChanged += (_, _) => UpdateMetricSelection();
        DurationBox.SelectionChanged += (_, _) => RequestLiveRender();
        UpdateMetricSelection();
        _ready = true;
        RenderLive();
    }

    private static Grid MetricTitle(PerformanceMetric metric, out Border key)
    {
        var title = new Grid { ColumnSpacing = 6 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition());
        key = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5) };
        var label = Text(metric.Label(), "MaterialCaptionStyle");
        Grid.SetColumn(label, 1);
        title.Children.Add(key);
        title.Children.Add(label);
        return title;
    }

    private void AddReportMetricCard(PerformanceMetric metric)
    {
        var title = MetricTitle(metric, out var key);
        var button = new Button { Content = title, Padding = new Thickness(5, 4, 5, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) =>
        {
            if (!_reportMetrics.Remove(metric)) _reportMetrics.Add(metric);
            UpdateMetricSelection();
            RenderReportTrend();
        };
        var extreme = new Button
        {
            Style = ApplicationStyle("MaterialTextButtonStyle"), Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12
        };
        extreme.Click += (_, _) =>
        {
            if (extreme.Tag is int index) InspectReportSample(index, metric);
        };
        var column = new StackPanel { Spacing = 2 };
        column.Children.Add(button);
        column.Children.Add(extreme);
        ReportMetricCards.Children.Add(column);
        _reportCards.Add(new(metric, button, key, extreme));
    }

    internal void SetGlassSurface(Brush? brush)
    {
        Border[] panels = [PerformanceSessionCard, PerformanceTrendCard, EmptyReport, ReportHeaderCard, ReportTrendCard];
        foreach (var panel in panels)
        {
            if (brush is null) panel.ClearValue(Border.BackgroundProperty);
            else panel.Background = brush;
        }
    }

    private void BindModel(MainViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        if (_model is not null)
        {
            _model.PropertyChanged -= Model_PropertyChanged;
        }
        _model = model;
        if (_model is not null)
        {
            _model.PropertyChanged += Model_PropertyChanged;
            RenderHistory();
        }
        RenderLive();
    }

    private bool _workspaceActive;
    private bool _liveRenderQueued;

    internal void SetWorkspaceActive(bool active)
    {
        if (_workspaceActive == active) return;
        _workspaceActive = active;
        if (!active) return;
        if (IsShowingReport)
        {
            RenderHistory();
            UpdateReportVisibility();
        }
        else RequestLiveRender();
    }

    // A capture updates several properties together. Draw once after the batch,
    // and leave the sampler independent of which page happens to be visible.
    private void RequestLiveRender()
    {
        if (!_workspaceActive || IsShowingReport || _liveRenderQueued) return;
        _liveRenderQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _liveRenderQueued = false;
            if (_workspaceActive && IsLoaded && !IsShowingReport) RenderLive();
        });
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.PerformanceReports):
                if (_workspaceActive && IsShowingReport) RenderHistory();
                break;
            case nameof(MainViewModel.IsPerformanceHistoryLoading):
                UpdateReportVisibility();
                break;
            case nameof(MainViewModel.PerformanceTestSamples):
            case nameof(MainViewModel.IsPerformanceTestRunning):
            case nameof(MainViewModel.IsPerformanceTestStopping):
            case nameof(MainViewModel.CanStartPerformanceTest):
            case nameof(MainViewModel.PerformanceTestStatus):
            case nameof(MainViewModel.SelectedDeviceLabel):
                RequestLiveRender();
                break;
        }
    }

    private void ArrangePanels()
    {
        if (!_ready || ActualWidth <= 0) return;
        var studioWidth = XamlRoot?.Size.Width ?? ActualWidth;
        var columns = studioWidth > 535 ? 5 : studioWidth > 365 ? 3 : 2;
        foreach (var card in _cards)
            card.Value.FontSize = Math.Clamp(studioWidth * 0.029, 18, 28);
        if (columns != _cardColumns)
        {
            _cardColumns = columns;
            ArrangeGrid(MetricCards, columns);
        }
        var reportColumns = ActualWidth >= 540 ? 5 : ActualWidth >= 350 ? 3 : 2;
        if (_reportColumns != reportColumns)
        {
            _reportColumns = reportColumns;
            ArrangeGrid(ReportMetricCards, reportColumns);
        }
        var contextColumns = ActualWidth >= 735 ? 4 : ActualWidth >= 390 ? 2 : 1;
        if (contextColumns != _contextColumns)
        {
            _contextColumns = contextColumns;
            ArrangeGrid(ReportContext, contextColumns);
        }

        var compactControls = studioWidth <= 845;
        var columnsForSession = TestControls.ColumnDefinitions;
        columnsForSession[1].Width = new GridLength(compactControls ? 1 : 0.85, GridUnitType.Star);
        columnsForSession[2].Width = new GridLength(compactControls ? 1 : 0.5, GridUnitType.Star);
        columnsForSession[3].Width = compactControls ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetColumn(StartStopButton, compactControls ? 2 : 3);
        Grid.SetColumnSpan(StartStopButton, compactControls ? 2 : 1);
        StartStopButton.HorizontalAlignment = compactControls ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        Grid.SetColumnSpan(SessionStatusLabel, compactControls ? 2 : 1);
        Grid.SetColumnSpan(SessionStatus, compactControls ? 2 : 1);
        Grid.SetColumn(ScenarioLabel, compactControls ? 2 : 1);
        Grid.SetColumnSpan(ScenarioLabel, compactControls ? 2 : 1);
        Grid.SetColumn(DurationLabel, compactControls ? 0 : 2);
        Grid.SetColumnSpan(DurationLabel, compactControls ? 2 : 1);
        Grid.SetRow(DurationLabel, compactControls ? 2 : 0);
        DurationLabel.Margin = new Thickness(0, compactControls ? 10 : 0, 0, 6);
        Grid.SetColumn(ScenarioBox, compactControls ? 2 : 1);
        Grid.SetColumnSpan(ScenarioBox, compactControls ? 2 : 1);
        Grid.SetColumn(DurationBox, compactControls ? 0 : 2);
        Grid.SetColumnSpan(DurationBox, compactControls ? 2 : 1);
        Grid.SetRow(DurationBox, compactControls ? 3 : 1);
        Grid.SetRow(StartStopButton, compactControls ? 3 : 1);
        var compactExport = ActualWidth < 540;
        Grid.SetColumn(ReportRecordActions, compactExport ? 0 : 1);
        Grid.SetRow(ReportRecordActions, compactExport ? 1 : 0);
        Grid.SetColumnSpan(ReportRecordActions, compactExport ? 2 : 1);
    }

    private static void ArrangeGrid(Grid grid, int count)
    {
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var column = 0; column < count; column++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (element, index) in grid.Children.OfType<FrameworkElement>().Select((element, index) => (element, index)))
        {
            if (index % count == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(element, index % count);
            Grid.SetRow(element, index / count);
        }
    }

    private void UpdateMetricSelection()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        foreach (var card in _cards) ApplySelection(card, _visibleMetrics.Contains(card.Metric));
        foreach (var card in _reportCards) ApplySelection(card, _reportMetrics.Contains(card.Metric));

        void ApplySelection(MetricToggle card, bool selected)
        {
            var color = new SolidColorBrush(PerformanceChart.SignalColor(card.Metric, dark));
            card.Key.BorderBrush = color;
            card.Key.Background = selected ? color : null;
            var action = $"{(selected ? "隐藏" : "显示")}{card.Metric.Label()}曲线";
            AutomationProperties.SetName(card.Button, action);
            ToolTipService.SetToolTip(card.Button, action);
            card.Button.Style = ApplicationStyle(selected ? "MaterialTonalButtonStyle" : "MaterialOutlinedButtonStyle");
            if (selected)
            {
                card.Button.BorderThickness = new Thickness(1);
                card.Button.BorderBrush = color;
                card.Button.Background = new SolidColorBrush(PerformanceChart.SignalColor(card.Metric, dark, 20));
            }
            else
            {
                card.Button.ClearValue(Control.BorderThicknessProperty);
                card.Button.ClearValue(Control.BorderBrushProperty);
                card.Button.ClearValue(Control.BackgroundProperty);
            }
        }
    }

    private void RenderLive()
    {
        if (!_ready) return;
        var running = _model?.IsPerformanceTestRunning == true;
        var stopping = _model?.IsPerformanceTestStopping == true;
        var canStart = _model?.CanStartPerformanceTest == true;
        var samples = _model?.PerformanceTestSamples ?? [];
        var latest = samples.LastOrDefault();
        var elapsed = latest?.Elapsed ?? TimeSpan.Zero;
        var recent = samples.Where(sample => elapsed - sample.Elapsed <= TimeSpan.FromSeconds(30)).ToList();
        StartStopButton.Content = running ? "停止检测" : "开始检测";
        StartStopButton.IsEnabled = !stopping && (running || canStart);
        ScenarioBox.IsEnabled = DurationBox.IsEnabled = !running;
        var status = running && _model is { } model
            ? model.PerformanceTestStatus
            : canStart ? _model!.PerformanceTestStatus : "选择在线设备后开始检测";
        if (LiveStatus.Text != status)
        {
            LiveStatus.Text = status;
            if (IsLoaded && Visibility == Visibility.Visible && LiveView.Visibility == Visibility.Visible
                && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                FrameworkElementAutomationPeer.CreatePeerForElement(LiveStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
        var duration = running ? _model!.PerformanceTestDuration : SelectedDuration;
        LiveElapsedValue.Text = PerformanceMetrics.TimeLabel(elapsed);
        LiveDurationValue.Text = $" / {PerformanceMetrics.DurationLabel(duration)}";
        CaptureProgress.IsIndeterminate = running && duration == Timeout.InfiniteTimeSpan;
        CaptureProgress.Value = running && duration > TimeSpan.Zero ? Math.Clamp(100 * elapsed / duration, 0, 100) : 0;

        foreach (var card in _cards)
        {
            var metric = card.Metric;
            var reading = latest?.Value(metric);
            card.Number.Text = reading?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? "—";
            card.Unit.Text = reading is null ? "" : metric == PerformanceMetric.Fps ? " FPS" : " %";
            card.Average.Text = $"30 秒均值 {metric.Format(PerformanceStatistics.Calculate(recent, metric).Average).Replace(' ', '\u00A0')}";
            card.Detail.Text = MetricDetail(metric, latest);
        }

        LiveFrameContext.Text = $"前台窗口 {latest?.Package ?? "—"}";
        var coverage = PerformanceMetrics.All.Count(metric => samples.Any(sample => sample.Value(metric).HasValue));
        LiveCoverage.Text = $"每 2 秒采样 · {samples.Count} 轮 · 有效指标 {coverage} / {PerformanceMetrics.All.Count}";
        var shown = _recentLiveRange ? recent : samples;
        var inspectedIndex = _liveInspection is null ? -1 : shown.IndexOf(_liveInspection);
        if (inspectedIndex < 0) _liveInspection = null;
        _updatingLiveSlider = true;
        LiveSampleSlider.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        LiveSampleSlider.Maximum = Math.Max(0, shown.Count - 1);
        LiveSampleSlider.IsEnabled = shown.Count > 1;
        LiveSampleSlider.Value = inspectedIndex < 0 ? LiveSampleSlider.Maximum : inspectedIndex;
        _updatingLiveSlider = false;
        var start = _recentLiveRange && elapsed > TimeSpan.FromSeconds(30) ? elapsed - TimeSpan.FromSeconds(30) : TimeSpan.Zero;
        LiveSampleDetail.Text = _liveInspection is { } sample ? PerformanceChart.SampleDetail(sample) : string.Empty;
        var span = shown.Count == 0 && elapsed == TimeSpan.Zero
            ? TimeSpan.FromSeconds(_recentLiveRange ? 30 : duration > TimeSpan.Zero ? duration.TotalSeconds : 60)
            : elapsed - start;
        LiveTrend.Show(shown, PerformanceMetrics.All.Where(_visibleMetrics.Contains).ToArray(), span, _liveInspection, start);
    }

    private void LiveRange_Click(object sender, RoutedEventArgs e)
    {
        _recentLiveRange = ReferenceEquals(sender, RecentRangeButton);
        FullRangeButton.Style = ApplicationStyle(_recentLiveRange ? "StudioSegmentStyle" : "StudioSelectedSegmentStyle");
        RecentRangeButton.Style = ApplicationStyle(_recentLiveRange ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle");
        RenderLive();
    }

    private void LiveSample_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingLiveSlider) return;
        _liveInspection = LiveTrend.InspectSample((int)e.NewValue);
        LiveSampleDetail.Text = _liveInspection is { } sample ? PerformanceChart.SampleDetail(sample) : string.Empty;
    }

    private static string MetricDetail(PerformanceMetric metric, PerformanceSample? sample)
    {
        if (sample is null) return "等待采样";
        if (sample.Value(metric) is null) return sample.MissingReason(metric);
        return metric switch
        {
            PerformanceMetric.Cpu => $"最高热区 {PerformanceMetrics.Temperature(sample.Counters?.CpuTemperatureCelsius)}",
            PerformanceMetric.Gpu => $"温度 {PerformanceMetrics.Temperature(sample.Counters?.GpuTemperatureCelsius)}",
            PerformanceMetric.Ddr when sample.Counters?.DdrFrequencyHertz is { } frequency => $"频率 {frequency / 1e9:F3} GHz",
            PerformanceMetric.Memory when sample.Counters is { MemoryTotalKilobytes: { } total, MemoryAvailableKilobytes: { } available }
                => $"{(total - available) / 1048576d:F1} / {total / 1048576d:F1} GiB",
            PerformanceMetric.Fps => "主屏画面更新率",
            _ => "有效样本"
        };
    }

    private async void StartStop_Click(object sender, RoutedEventArgs e)
    {
        if (_model is not { } model) return;
        if (model.IsPerformanceTestRunning)
        {
            await model.StopPerformanceTestAsync();
            return;
        }
        await model.StartPerformanceTestAsync(SelectedDuration, ScenarioBox.Text);
    }

    private void ShowLive_Click(object sender, RoutedEventArgs e) => ShowLive();

    internal void ShowLive()
    {
        LiveView.Visibility = Visibility.Visible;
        ReportView.Visibility = Visibility.Collapsed;
        LiveTab.Style = ApplicationStyle("StudioSelectedSegmentStyle");
        ReportTab.Style = ApplicationStyle("StudioSegmentStyle");
        ViewChanged?.Invoke();
        RenderLive();
    }

    private TimeSpan SelectedDuration => DurationBox.SelectedItem is ComboBoxItem { Tag: string tag }
        ? tag == "unlimited" ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture))
        : Timeout.InfiniteTimeSpan;

    private void ShowReport_Click(object sender, RoutedEventArgs e)
    {
        RenderHistory();
        ShowReport();
    }

    internal void ShowTaskReport(Guid reportId)
    {
        RenderHistory(reportId);
        ShowReport();
    }

    private void ShowReport()
    {
        LiveView.Visibility = Visibility.Collapsed;
        ReportView.Visibility = Visibility.Visible;
        LiveTab.Style = ApplicationStyle("StudioSegmentStyle");
        ReportTab.Style = ApplicationStyle("StudioSelectedSegmentStyle");
        ViewChanged?.Invoke();
        if (_model is { } model) _ = model.LoadPerformanceReportsAsync();
        RenderReport();
    }

    private void RenderHistory(Guid? preferred = null)
    {
        if (_model is null) return;
        var id = preferred ?? _report?.Id;
        var reports = _model.PerformanceReports.Select(report => new ReportOption(report)).ToArray();
        var selected = reports.FirstOrDefault(option => option.Report.Id == id) ?? reports.FirstOrDefault();
        _updatingHistory = true;
        ReportHistory.ItemsSource = reports;
        ReportHistory.SelectedItem = selected;
        _updatingHistory = false;
        if (_report?.Id != selected?.Report.Id) SelectReport(selected?.Report);
    }

    private void ReportHistory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingHistory && _ready) SelectReport((ReportHistory.SelectedItem as ReportOption)?.Report);
    }

    private void SelectReport(DevicePerformanceReport? report)
    {
        _report = report;
        _reportMetrics.UnionWith(PerformanceMetrics.All);
        UpdateMetricSelection();
        _reportExtremes.Clear();
        foreach (var card in _reportCards)
        {
            var metric = card.Metric;
            var stats = report is null ? null : PerformanceStatistics.Calculate(report.Samples, metric);
            var fps = metric == PerformanceMetric.Fps;
            var sample = fps ? stats?.Minimum : stats?.Maximum;
            _reportExtremes[metric] = sample;
            card.Extreme.IsEnabled = sample is not null;
            card.Extreme.Tag = sample is null ? null : FindSample(report!, sample);
            var label = fps ? "最低" : "峰值";
            var value = metric.Format(sample?.Value(metric));
            var time = sample is null ? "—" : PerformanceMetrics.TimeLabel(sample.Elapsed);
            card.Extreme.Content = new TextBlock
            {
                Text = $"{label} {value}\n{time}", FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetName(card.Extreme, $"{metric.Label()}{label} {value}，{time}");
        }
        _drawingReport = true;
        SampleSlider.Maximum = Math.Max(0, (report?.Samples.Count ?? 0) - 1);
        SampleSlider.IsEnabled = SampleSlider.Maximum > 0;
        var lowest = _reportExtremes[PerformanceMetric.Fps];
        SampleSlider.Value = lowest is null || report is null ? 0 : FindSample(report, lowest);
        _drawingReport = false;
        RenderReport();
    }

    private void RenderReport()
    {
        if (!_ready) return;
        UpdateReportVisibility();
        if (_report is not { } report) return;

        var fps = PerformanceStatistics.Calculate(report.Samples, PerformanceMetric.Fps);
        AverageFpsLabel.Text = report.UsesDisplayFps ? "主屏平均 FPS" : "前台窗口平均 FPS";
        AverageFps.Text = PerformanceMetric.Fps.Format(fps.Average);
        MinimumFps.Text = PerformanceMetric.Fps.Format(fps.Minimum?.Fps);
        ValidFps.Text = $"{fps.Count} / {report.Samples.Count}";
        ReportSummaryLine.Text = report.Target.Scenario;
        ReportTiming.Text = $"采样 {PerformanceMetrics.TimeLabel(report.Elapsed)} / 目标 {PerformanceMetrics.DurationLabel(report.PlannedDuration)} · {report.Samples.Count} 轮 · {report.EndReason}";
        var apps = report.Samples.Where(sample => sample.Package is not null)
            .Select(sample => $"{sample.Package}{(sample.AppVersion is { } version ? " " + version : string.Empty)}").Distinct().ToArray();
        RenderContext([
            ("设备与系统", $"{report.Target.Model} · {report.Target.Serial}\nAndroid {report.Platform?.AndroidVersion ?? "—"} · API {report.Platform?.ApiLevel ?? "—"}"),
            ("前台应用", apps.Length == 0 ? "未识别" : string.Join("\n", apps)),
            ("复测场景", $"{report.Target.Scenario}\n{report.Target.Connection} · 开始时镜像{(report.Target.Mirroring ? "开启" : "关闭")}"),
            ("开始与结束", $"{report.StartedAt:yyyy-MM-dd HH:mm:ss zzz}\n{report.EndedAt:yyyy-MM-dd HH:mm:ss zzz}")
        ]);
        ReportSummary.Text = report.Summary();
        ReportTemperatures.Text = report.TemperatureSummary();
        FpsDescription.Text = report.UsesDisplayFps
            ? "主屏新增帧数除以实际采样间隔。无新增帧时为 0 FPS，计数不可读时显示 —。"
            : "前台窗口 UI 渲染帧，按相邻采样新增帧数与实际间隔计算。";
        FpsSourceText.Text = report.FpsSource();
        var scope = report.UsesDisplayFps ? "按主屏全程汇总" : "按前台窗口分段汇总";
        FpsCoverage.Text = $"有效 {fps.Count} / {report.Samples.Count} 轮 · {scope}";
        RenderGaps(report);
        RenderStatistics(report);
        RenderReportTrend();
    }

    private void UpdateReportVisibility()
    {
        EmptyReport.Visibility = _report is null && _model?.IsPerformanceHistoryLoading != true ? Visibility.Visible : Visibility.Collapsed;
        ReportContent.Visibility = _report is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderContext(IEnumerable<(string Label, string Value)> fields)
    {
        ReportContext.Children.Clear();
        foreach (var (label, value) in fields)
        {
            var cell = new StackPanel { Spacing = 2 };
            cell.Children.Add(Text(label, "MaterialCaptionStyle"));
            cell.Children.Add(Text(value, "MaterialBodyStyle"));
            ReportContext.Children.Add(cell);
        }
        ArrangeGrid(ReportContext, Math.Max(1, _contextColumns));
    }

    private void RenderGaps(DevicePerformanceReport report)
    {
        MissingReasons.Children.Clear();
        var missing = report.Samples.Count(sample => sample.Gaps.Count > 0);
        MissingCoverage.Text = missing == 0 ? "所有轮次均有完整数据" : $"{missing} / {report.Samples.Count} 轮有缺项";
        foreach (var group in report.Samples.SelectMany((sample, index) => sample.Gaps.Select(gap => (Index: index, Gap: gap)))
            .GroupBy(item => item.Gap))
        {
            var indices = group.Select(item => item.Index).ToArray();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var index in indices.Take(indices.Length == report.Samples.Count ? 1 : 3))
            {
                var button = new Button
                {
                    Content = indices.Length == report.Samples.Count ? "查看全程" : PerformanceMetrics.TimeLabel(report.Samples[index].Elapsed),
                    Style = ApplicationStyle("MaterialTextButtonStyle")
                };
                button.Click += (_, _) => InspectReportSample(index, group.Key.Metric);
                buttons.Children.Add(button);
            }
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(Text($"{group.Key.Scope} · {group.Key.Reason}", "MaterialBodyStyle"));
            row.Children.Add(Text(indices.Length == report.Samples.Count ? "全程" : $"{indices.Length} 轮", "MaterialCaptionStyle"));
            row.Children.Add(buttons);
            MissingReasons.Children.Add(row);
        }
    }

    private void RenderStatistics(DevicePerformanceReport report)
    {
        ReportStatistics.Children.Clear();
        AddRow(["指标", "平均", "最低采样", "峰值", "有效 / 总轮次"], true);
        foreach (var metric in PerformanceMetrics.All.Where(metric => metric != PerformanceMetric.Fps))
            AddMetric(metric.Label(), metric, report.Samples);
        var segments = report.ForegroundFrameSegments().ToArray();
        if (segments.Length == 0) AddMetric(report.UsesDisplayFps ? "FPS · 主屏" : "FPS", PerformanceMetric.Fps, report.Samples);
        foreach (var segment in segments)
        {
            var first = segment.First();
            AddMetric($"FPS · {first.Package}\n{PerformanceMetrics.TimeLabel(first.Elapsed)}–{PerformanceMetrics.TimeLabel(segment.Last().Elapsed)}",
                PerformanceMetric.Fps, segment);
        }

        void AddMetric(string label, PerformanceMetric metric, IEnumerable<PerformanceSample> samples)
        {
            var stats = PerformanceStatistics.Calculate(samples, metric);
            AddRow([label, metric.Format(stats.Average), metric.Format(stats.Minimum?.Value(metric)),
                metric.Format(stats.Maximum?.Value(metric)), $"{stats.Count} / {samples.Count()}"]);
        }

        void AddRow(string[] values, bool header = false)
        {
            var row = new Grid { ColumnSpacing = 6 };
            for (var index = 0; index < values.Length; index++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(index == 0 ? 2 : 1, GridUnitType.Star) });
                var cell = Text(values[index], header ? "MaterialCaptionStyle" : "MaterialBodyStyle");
                cell.TextAlignment = index == 0 ? TextAlignment.Left : TextAlignment.Right;
                Grid.SetColumn(cell, index);
                row.Children.Add(cell);
            }
            ReportStatistics.Children.Add(row);
        }
    }

    private void InspectReportSample(int index, PerformanceMetric? metric)
    {
        if (metric is { } target && _reportMetrics.Add(target))
        {
            UpdateMetricSelection();
            RenderReportTrend();
        }
        SampleSlider.Value = index;
    }

    private void SampleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || _drawingReport || _report is null) return;
        ShowReportSample(ReportTrend.InspectSample((int)e.NewValue));
    }

    private void RenderReportTrend()
    {
        if (!_ready || _report is not { } report) return;
        var selected = report.Samples.ElementAtOrDefault((int)SampleSlider.Value);
        ReportTrend.Show(report.Samples, PerformanceMetrics.All.Where(_reportMetrics.Contains).ToArray(),
            report.Elapsed, selected, extremes: _reportExtremes);
        ShowReportSample(selected);
    }

    private void ShowReportSample(PerformanceSample? sample)
    {
        SampleInspection.Text = sample is null ? string.Empty : PerformanceChart.SampleDetail(sample)
            + (sample.Package is null ? string.Empty : $"\n{sample.Package} {sample.AppVersion}".TrimEnd())
            + string.Concat(sample.Gaps.Select(gap => $"\n{gap.Scope} · {gap.Reason}"));
    }

    private async void ClearReportHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_model is not { CanClearPerformanceReports: true } model) return;
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "清除全部历史检测报告？",
            Content = "将永久删除本机保存的所有性能检测报告，包括早于最近 50 份的记录。",
            PrimaryButtonText = "清除全部",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await model.ClearPerformanceReportsAsync();
    }

    private async void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (_report is not { } report || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
        ExportButton.IsEnabled = false;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = $"android-performance-{report.StartedAt:yyyyMMdd-HHmmss}",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add("Markdown 报告", [".md"]);
            picker.FileTypeChoices.Add("CSV 采样明细", [".csv"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            var csv = string.Equals(file.FileType, ".csv", StringComparison.OrdinalIgnoreCase);
            var contents = csv ? PerformanceReportExport.Csv(report) : PerformanceReportExport.Markdown(report);
            await File.WriteAllTextAsync(file.Path, contents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: csv));
            _model?.SetStatus("已导出性能检测报告", InfoBarSeverity.Success);
        }
        catch (Exception exception)
        {
            _model?.SetStatus($"报告导出失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally { ExportButton.IsEnabled = true; }
    }

    private static int FindSample(DevicePerformanceReport report, PerformanceSample sample)
    {
        for (var index = 0; index < report.Samples.Count; index++)
            if (ReferenceEquals(report.Samples[index], sample)) return index;
        return 0;
    }

    private static Style? ApplicationStyle(string name) => Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(name, out var value) ? value as Style : null;
    private static TextBlock Text(string text, string style) => new() { Text = text, Style = ApplicationStyle(style), TextWrapping = TextWrapping.Wrap };

    private record MetricToggle(PerformanceMetric Metric, Button Button, Border Key);
    private sealed record MetricCard(PerformanceMetric Metric, Button Button, Border Key, TextBlock Value, Run Number, Run Unit, TextBlock Average, TextBlock Detail)
        : MetricToggle(Metric, Button, Key);
    private sealed record ReportMetricCard(PerformanceMetric Metric, Button Button, Border Key, Button Extreme)
        : MetricToggle(Metric, Button, Key);
    public sealed record ReportOption(DevicePerformanceReport Report)
    {
        public string Label => $"{Report.StartedAt:MM-dd HH:mm:ss} · {Report.Target.Model} · {Report.Target.Scenario}";
    }
}
