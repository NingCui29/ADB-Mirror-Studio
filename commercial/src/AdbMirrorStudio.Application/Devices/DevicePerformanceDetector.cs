using System.ComponentModel;
using AdbMirrorStudio.Application.Adb;

namespace AdbMirrorStudio.Application.Devices;

public sealed class DevicePerformanceDetector(IAdbService adb, TimeProvider timeProvider)
{
    private const string AdbStartFailure = "无法启动本机 ADB";
    public const string AdbUnavailableEndReason = AdbStartFailure + "，检测提前结束";
    public static TimeSpan SamplingInterval { get; } = TimeSpan.FromSeconds(2);

    public async Task<DevicePerformanceReport> RunAsync(PerformanceTarget target, TimeSpan duration,
        Action<PerformanceSample> onSample, CancellationToken cancellationToken)
    {
        var unlimited = duration == Timeout.InfiniteTimeSpan;
        if (!unlimited && duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        var startedAt = timeProvider.GetLocalNow();
        var start = timeProvider.GetTimestamp();
        var samples = new List<PerformanceSample>();
        var resources = new DevicePerformanceWindow(TimeSpan.FromSeconds(30));
        var hasCpuBaseline = false;
        var fps = new ForegroundFpsWindow(timeProvider);
        var versions = new Dictionary<string, Task<(string? Value, string? Error)>>(StringComparer.Ordinal);
        using var deadline = new CancellationTokenSource(duration, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var token = linked.Token;
        var platformTask = ReadAsync(() => adb.GetPerformancePlatformAsync(target.Serial, token), token);
        var endReason = "达到设定时长";

        try
        {
            while (!token.IsCancellationRequested)
            {
                var elapsed = timeProvider.GetElapsedTime(start);
                if (!unlimited && elapsed >= duration) break;
                var resourceTask = ReadAsync(() => adb.GetPerformanceCountersAsync(target.Serial, token), token);
                var frameTask = ReadFramesAsync();
                await Task.WhenAll(resourceTask, frameTask).ConfigureAwait(false);
                var (counters, resourceError) = resourceTask.Result;
                var (frame, frameError, observedAt) = frameTask.Result;
                if (token.IsCancellationRequested && counters is null && frame is null) break;
                var adbUnavailable = resourceError == AdbStartFailure && frameError == AdbStartFailure;
                if (adbUnavailable)
                {
                    endReason = AdbUnavailableEndReason;
                    if (samples.Count == 0) break;
                }

                var gaps = new List<PerformanceGap>();
                var reading = counters is null ? null : resources.Add(counters, startedAt + elapsed);
                if (counters is null)
                {
                    gaps.Add(new(null, resourceError ?? "未取得资源计数器"));
                    resources = new DevicePerformanceWindow(TimeSpan.FromSeconds(30));
                }
                else
                {
                    if (reading!.CpuUsagePercent is null) gaps.Add(new(PerformanceMetric.Cpu,
                        !counters.CpuAvailable ? "整机 CPU 计数器不可读" : hasCpuBaseline ? "CPU 计数器重置或未前进" : "建立 CPU 计数基线"));
                    if (reading.GpuUsagePercent is null) gaps.Add(new(PerformanceMetric.Gpu,
                        counters.GpuAccessRestricted ? "系统未开放 GPU 占用计数器" : "未取得可读 GPU 占用节点"));
                    if (reading.DdrUsagePercent is null) gaps.Add(new(PerformanceMetric.Ddr,
                        counters.DdrAccessRestricted ? "系统未开放 DDR 带宽计数器" : "未取得可读 DDR 带宽节点"));
                    if (reading.MemoryUsagePercent is null) gaps.Add(new(PerformanceMetric.Memory, "未取得有效的 MemAvailable / MemTotal"));
                }
                hasCpuBaseline = counters?.CpuAvailable == true;

                var frameReading = fps.Add(frame, frameError, observedAt);
                if (frameReading.Reason is { } reason) gaps.Add(new(PerformanceMetric.Fps, reason));
                string? version = null;
                if (frame?.Package is { } package)
                {
                    if (!versions.TryGetValue(package, out var lookup) && !token.IsCancellationRequested)
                    {
                        lookup = ReadAsync(() => adb.GetPerformanceAppVersionAsync(target.Serial, package, token), token);
                        versions.Add(package, lookup);
                    }
                    if (lookup is { IsCompletedSuccessfully: true }) version = lookup.Result.Value;
                }

                var sample = new PerformanceSample(elapsed, reading?.CpuUsagePercent, reading?.GpuUsagePercent,
                    reading?.DdrUsagePercent, reading?.MemoryUsagePercent, frameReading.Fps, counters,
                    frame?.Package, frame?.Activity, version, frameReading.Segment, frameReading.NewFrames, frameReading.Seconds, gaps);
                samples.Add(sample);
                onSample(sample);
                if (token.IsCancellationRequested || adbUnavailable) break;

                if (resourceError is not null && frameError is not null)
                {
                    var (online, error) = await ReadAsync(() => adb.IsOnlineAsync(target.Serial, token), token).ConfigureAwait(false);
                    if (error == AdbStartFailure)
                    {
                        endReason = AdbUnavailableEndReason;
                        break;
                    }
                    if (!online && error is null)
                    {
                        endReason = "设备已离线";
                        break;
                    }
                }

                var delay = elapsed + SamplingInterval - timeProvider.GetElapsedTime(start);
                if (delay > TimeSpan.Zero) await Task.Delay(delay, timeProvider, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested) endReason = "手动结束";
        }

        if (cancellationToken.IsCancellationRequested) endReason = "手动结束";
        var endedAt = timeProvider.GetLocalNow();
        var totalElapsed = timeProvider.GetElapsedTime(start);
        var (platform, _) = await platformTask.ConfigureAwait(false);
        await Task.WhenAll(versions.Values).ConfigureAwait(false);
        var completedSamples = samples.Select(sample => sample.Package is { } package && versions.TryGetValue(package, out var version)
            ? sample with { AppVersion = version.Result.Value }
            : sample).ToArray();
        return new(Guid.NewGuid(), target, platform, startedAt, endedAt, duration, totalElapsed, endReason, completedSamples);

        async Task<(PerformanceFrameCounter? Frame, string? Error, long ObservedAt)> ReadFramesAsync()
        {
            var (frame, error) = await ReadAsync(() => adb.GetPerformanceFrameCounterAsync(target.Serial, token), token).ConfigureAwait(false);
            return (frame, error, timeProvider.GetTimestamp());
        }
    }

    private static async Task<(T Value, string? Error)> ReadAsync<T>(Func<Task<T>> read, CancellationToken token)
    {
        try { return (await read().ConfigureAwait(false), null); }
        catch (OperationCanceledException) { return (default!, token.IsCancellationRequested ? "本轮采样随检测结束而取消" : "ADB 采样已取消"); }
        catch (AdbCommandException exception) { return (default!, exception.TimedOut ? "ADB 采样超时" : "ADB 命令执行失败"); }
        catch (Exception exception) when (exception is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return (default!, AdbStartFailure);
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or FormatException or UnauthorizedAccessException)
        {
            return (default!, "无法读取设备数据");
        }
    }
}

internal sealed class ForegroundFpsWindow(TimeProvider timeProvider)
{
    private PerformanceFrameCounter? _previous;
    private long _previousAt;
    private int _segment;

    public (double? Fps, string? Reason, int Segment, long? NewFrames, double? Seconds) Add(
        PerformanceFrameCounter? current, string? error, long observedAt)
    {
        var previous = _previous;
        var previousAt = _previousAt;
        _previous = current?.TotalFrames is not null ? current : null;
        _previousAt = observedAt;
        if (error is not null) return (null, error, 0, null, null);
        if (current?.Package is null) return (null, "未识别到前台应用", 0, null, null);
        if (current.TotalFrames is not { } total) return (null, "前台窗口未提供 UI 帧计数", 0, null, null);
        if (previous?.TotalFrames is not { } previousTotal)
            return (null, "建立前台窗口帧计数基线", ++_segment, null, null);
        if (current.Activity != previous.Activity || current.Package != previous.Package)
            return (null, "前台应用或窗口切换，重新建立基线", ++_segment, null, null);
        if (current.ProcessId != previous.ProcessId || current.CounterStart != previous.CounterStart || total < previousTotal)
            return (null, "前台窗口计数器重置", ++_segment, null, null);
        if (total == previousTotal) return (null, "本轮没有新增 UI 渲染帧", _segment, null, null);
        var seconds = timeProvider.GetElapsedTime(previousAt, observedAt).TotalSeconds;
        if (seconds <= 0) return (null, "采样间隔无效", _segment, null, null);
        var count = total - previousTotal;
        return (count / seconds, null, _segment, count, seconds);
    }
}
