using System.Text.Json;
using AdbMirrorStudio.Application.Devices;
using AdbMirrorStudio.Domain.Devices;
using Microsoft.UI.Xaml.Controls;

namespace AdbMirrorStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly IPerformanceReportStore? _performanceReports;
    private CancellationTokenSource? _performanceTestCancellation;
    private Task? _performanceTestTask;
    private string? _performanceStopReason;
    private readonly SemaphoreSlim _reportMutation = new(1, 1);
    private bool _clearingReports;
    private Task? _performanceHistoryLoad;
    private bool _performanceHistoryLoaded;
    private string? _performanceHistoryWarning;

    public IReadOnlyList<DevicePerformanceReport> PerformanceReports { get; private set; } = [];
    public List<PerformanceSample> PerformanceTestSamples { get; } = [];
    public bool IsPerformanceTestRunning => _performanceTestCancellation is not null;
    public bool IsPerformanceTestStopping => _performanceTestCancellation?.IsCancellationRequested == true;
    public bool CanStartPerformanceTest => !_disposed && !IsPerformanceTestRunning && SelectedMirrorTargetReady;
    public DevicePerformanceReport? LastPerformanceReport { get; private set; }
    public TimeSpan PerformanceTestDuration { get; private set; }
    public string PerformanceTestStatus { get; private set; } = "待开始";
    public string? PerformanceTestDeviceSerial { get; private set; }
    public string CurrentCaptureNotice
    {
        get
        {
            if (!IsPerformanceTestRunning) return string.Empty;
            var elapsed = PerformanceTestSamples.LastOrDefault()?.Elapsed ?? TimeSpan.Zero;
            return $"本次检测 · {PerformanceTestStatus} · {PerformanceMetrics.TimeLabel(elapsed)} · 已采样 {PerformanceTestSamples.Count} 轮";
        }
    }
    public bool IsPerformanceHistoryLoading { get; private set; }
    public bool CanClearPerformanceReports => _performanceHistoryLoaded && !_clearingReports && !IsPerformanceHistoryLoading
        && (PerformanceReports.Count > 0 || _performanceReports?.SkippedReportCount > 0);
    public string PerformanceHistoryNotice => IsPerformanceHistoryLoading
        ? "正在读取本机检测报告…"
        : _performanceHistoryWarning ?? (PerformanceReports.Count == 0 ? string.Empty : $"当前显示 {PerformanceReports.Count} 份本机报告");

    public Task StartPerformanceTestAsync(TimeSpan duration, string scenario)
    {
        if (!CanStartPerformanceTest || Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial) is not { } device)
            return Task.CompletedTask;

        var target = new PerformanceTarget(device.Serial, device.Model == "—" ? "未知设备" : device.Model,
            device.ConnectionLabel, device.IsMirroring, string.IsNullOrWhiteSpace(scenario) ? "未填写" : scenario.Trim());
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _performanceTestCancellation = cancellation;
        PerformanceTestDeviceSerial = target.Serial;
        _performanceStopReason = null;
        PerformanceTestDuration = duration;
        PerformanceTestSamples.Clear();
        PerformanceTestStatus = "采集中";
        ResetPerformance();
        NotifyPerformanceTestState();
        _performanceTestTask = CapturePerformanceTestAsync(target, duration, cancellation);
        return _performanceTestTask;
    }

    public Task StopPerformanceTestAsync(string reason = "手动结束")
    {
        if (_performanceTestCancellation is { IsCancellationRequested: false } cancellation)
        {
            _performanceStopReason = reason;
            PerformanceTestStatus = "正在结束…";
            cancellation.Cancel();
            NotifyPerformanceTestState();
        }
        return _performanceTestTask ?? Task.CompletedTask;
    }

    private async Task CapturePerformanceTestAsync(PerformanceTarget target, TimeSpan duration, CancellationTokenSource cancellation)
    {
        try
        {
            var detector = new DevicePerformanceDetector(_adb, _timeProvider);
            var report = await detector.RunAsync(target, duration, sample => _uiContext.Post(_ =>
            {
                if (_disposed || !ReferenceEquals(_performanceTestCancellation, cancellation) || SelectedDeviceSerial != target.Serial) return;
                PerformanceTestSamples.Add(sample);
                if (PerformanceMonitoringEnabled)
                {
                    if (sample.Counters is { } counters) PublishPerformanceCounters(counters);
                    else PublishFailedPerformanceSample();
                }
                OnPropertyChanged(nameof(PerformanceTestSamples));
                OnPropertyChanged(nameof(CurrentCaptureNotice));
            }, null), cancellation.Token);
            if (_disposed) return;

            if (_performanceStopReason is { } reason) report = report with { EndReason = reason };
            PerformanceTestStatus = report.EndReason;
            if (report.Samples.Count == 0)
            {
                SetStatus($"{report.EndReason}。未取得采样轮次。", InfoBarSeverity.Warning);
                return;
            }

            await _reportMutation.WaitAsync(_lifetimeToken);
            try
            {
                LastPerformanceReport = report;
                SetPerformanceReports(PerformanceReports.Prepend(report));
                OnPropertyChanged(nameof(LastPerformanceReport));
                if (_performanceReports is not null)
                    await _performanceReports.SaveAsync(report, _lifetimeToken);
                if (report.EndReason == DevicePerformanceDetector.AdbUnavailableEndReason)
                    SetStatus($"{report.EndReason}。已保存检测报告。", InfoBarSeverity.Warning);
                else
                    SetStatus("已生成性能检测报告", InfoBarSeverity.Success);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                SetStatus("性能报告保存失败，可从当前报告手动导出", InfoBarSeverity.Warning);
            }
            finally { _reportMutation.Release(); }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            PerformanceTestStatus = "检测失败";
            SetStatus($"性能检测失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _performanceTestCancellation = null;
            cancellation.Dispose();
            NotifyPerformanceTestState();
        }
    }

    public Task LoadPerformanceReportsAsync()
    {
        if (_disposed || _performanceReports is null || _performanceHistoryLoaded) return Task.CompletedTask;
        if (_performanceHistoryLoad is { IsCompleted: false }) return _performanceHistoryLoad;
        return _performanceHistoryLoad = LoadRecentPerformanceReportsAsync(_performanceReports);
    }

    private async Task LoadRecentPerformanceReportsAsync(IPerformanceReportStore store)
    {
        SetPerformanceHistoryLoading(true);
        try
        {
            var reports = await store.LoadAsync(_lifetimeToken);
            if (_disposed) return;
            _performanceHistoryLoaded = true;
            _performanceHistoryWarning = store.SkippedReportCount > 0
                ? $"已跳过 {store.SkippedReportCount} 份损坏或无法读取的记录"
                : null;
            SetPerformanceReports(PerformanceReports.Concat(reports));
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _performanceHistoryWarning = "无法读取历史性能报告，重新打开检测报告可重试";
        }
        finally { SetPerformanceHistoryLoading(false); }
    }

    public async Task ClearPerformanceReportsAsync()
    {
        if (_disposed || !CanClearPerformanceReports || _performanceReports is not { } store) return;
        _clearingReports = true;
        OnPropertyChanged(nameof(CanClearPerformanceReports));
        try
        {
            await _reportMutation.WaitAsync(_lifetimeToken);
            try
            {
                await store.ClearAsync(_lifetimeToken);
                LastPerformanceReport = null;
                SetPerformanceReports([]);
                OnPropertyChanged(nameof(LastPerformanceReport));
                _performanceHistoryWarning = null;
                SetStatus("已清除历史检测报告", InfoBarSeverity.Success);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A deletion can fail after earlier records have already been removed.
                _performanceHistoryLoaded = false;
                LastPerformanceReport = null;
                SetPerformanceReports([]);
                OnPropertyChanged(nameof(LastPerformanceReport));
                await LoadPerformanceReportsAsync();
                SetStatus($"历史报告清除未完成：{error.Message}", InfoBarSeverity.Warning);
            }
            finally { _reportMutation.Release(); }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        finally
        {
            _clearingReports = false;
            OnPropertyChanged(nameof(CanClearPerformanceReports));
            OnPropertyChanged(nameof(PerformanceHistoryNotice));
        }
    }

    private void SetPerformanceReports(IEnumerable<DevicePerformanceReport> reports)
    {
        PerformanceReports = reports.DistinctBy(report => report.Id).OrderByDescending(report => report.StartedAt)
            .Take(IPerformanceReportStore.RecentReportLimit).ToArray();
        OnPropertyChanged(nameof(PerformanceReports));
        OnPropertyChanged(nameof(PerformanceHistoryNotice));
        OnPropertyChanged(nameof(CanClearPerformanceReports));
    }

    private void SetPerformanceHistoryLoading(bool loading)
    {
        IsPerformanceHistoryLoading = loading;
        OnPropertyChanged(nameof(IsPerformanceHistoryLoading));
        OnPropertyChanged(nameof(CanClearPerformanceReports));
        OnPropertyChanged(nameof(PerformanceHistoryNotice));
    }

    private void NotifyPerformanceTestState()
    {
        NotifyTasksState();
        OnPropertyChanged(nameof(IsPerformanceTestRunning));
        OnPropertyChanged(nameof(IsPerformanceTestStopping));
        OnPropertyChanged(nameof(CanStartPerformanceTest));
        OnPropertyChanged(nameof(PerformanceTestStatus));
        OnPropertyChanged(nameof(CurrentCaptureNotice));
    }
}
