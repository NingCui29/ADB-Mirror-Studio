using System.Globalization;
using AdbMirrorStudio.Domain.Devices;

namespace AdbMirrorStudio.Application.Devices;

public enum PerformanceMetric { Cpu, Gpu, Ddr, Memory, Fps }

public static class PerformanceMetrics
{
    public static IReadOnlyList<PerformanceMetric> All { get; } = Enum.GetValues<PerformanceMetric>();

    public static string Label(this PerformanceMetric metric) => metric switch
    {
        PerformanceMetric.Cpu => "CPU",
        PerformanceMetric.Gpu => "GPU",
        PerformanceMetric.Ddr => "DDR 带宽",
        PerformanceMetric.Memory => "内存",
        PerformanceMetric.Fps => "FPS",
        _ => throw new ArgumentOutOfRangeException(nameof(metric))
    };

    public static string Format(this PerformanceMetric metric, double? value) => value is { } number
        ? number.ToString("F1", CultureInfo.InvariantCulture) + (metric == PerformanceMetric.Fps ? " FPS" : "%")
        : "—";

    public static string TimeLabel(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? FormattableString.Invariant($"{(long)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}")
        : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    public static string DurationLabel(TimeSpan duration) => duration == Timeout.InfiniteTimeSpan ? "不限时" : TimeLabel(duration);
    public static string Temperature(double? value) => value is { } temperature
        ? temperature.ToString("F1", CultureInfo.InvariantCulture) + " °C" : "—";
}

public sealed record PerformancePlatform(string AndroidVersion, string ApiLevel);
public sealed record PerformanceFrameCounter(string? Package, string? Activity, int? ProcessId, ulong? DisplayId, long? TotalFrames);
public sealed record PerformanceGap(PerformanceMetric? Metric, string Reason)
{
    public string Scope => Metric?.Label() ?? "整机资源";
}

public sealed record PerformanceSample(
    TimeSpan Elapsed, double? Cpu, double? Gpu, double? Ddr, double? Memory, double? Fps,
    DevicePerformanceCounters? Counters, string? Package, string? Activity, string? AppVersion,
    int FrameSegment, long? NewFrames, double? FrameIntervalSeconds, IReadOnlyList<PerformanceGap> Gaps)
{
    public double? Value(PerformanceMetric metric) => metric switch
    {
        PerformanceMetric.Cpu => Cpu,
        PerformanceMetric.Gpu => Gpu,
        PerformanceMetric.Ddr => Ddr,
        PerformanceMetric.Memory => Memory,
        PerformanceMetric.Fps => Fps,
        _ => throw new ArgumentOutOfRangeException(nameof(metric))
    };

    public bool HasValidFps(bool allowZero = true) => Fps is { } fps && double.IsFinite(fps)
        && (fps > 0 && NewFrames is > 0 || allowZero && fps == 0 && NewFrames == 0)
        && FrameIntervalSeconds is { } interval && double.IsFinite(interval) && interval > 0;

    public string MissingReason(PerformanceMetric metric) => Gaps.FirstOrDefault(gap => gap.Metric == metric)?.Reason
        ?? (metric != PerformanceMetric.Fps ? Gaps.FirstOrDefault(gap => gap.Metric is null)?.Reason : null)
        ?? "无有效数据";
}

public sealed record PerformanceTarget(string Serial, string Model, string Connection, bool Mirroring, string Scenario);

public sealed record DevicePerformanceReport(
    Guid Id, PerformanceTarget Target, PerformancePlatform? Platform, DateTimeOffset StartedAt,
    DateTimeOffset EndedAt, TimeSpan PlannedDuration, TimeSpan Elapsed, string EndReason,
    IReadOnlyList<PerformanceSample> Samples)
{
    // Reports saved before display sampling have no source flag and retain their window statistics.
    public bool UsesDisplayFps { get; init; }

    public string FpsSource() => UsesDisplayFps
        ? "dumpsys SurfaceFlinger · 主屏画面更新率（primary flips）"
        : "dumpsys gfxinfo framestats · 前台窗口 Total frames rendered";

    public IEnumerable<IGrouping<int, PerformanceSample>> ForegroundFrameSegments() => UsesDisplayFps ? [] : Samples
        .Where(sample => sample.FrameSegment > 0 && sample.Package is not null)
        .GroupBy(sample => sample.FrameSegment);

    public string Summary()
    {
        var cpu = PerformanceStatistics.Calculate(Samples, PerformanceMetric.Cpu).Maximum;
        var fps = PerformanceStatistics.Calculate(Samples, PerformanceMetric.Fps).Minimum;
        var cpuText = cpu is null ? "CPU 无有效采样。" : $"CPU 在 {PerformanceMetrics.TimeLabel(cpu.Elapsed)} 达到 {PerformanceMetric.Cpu.Format(cpu.Cpu)}。";
        if (UsesDisplayFps)
            return cpuText + (fps is null ? "主屏帧率无有效采样。" : $"主屏最低更新率为 {PerformanceMetric.Fps.Format(fps.Fps)}，出现在 {PerformanceMetrics.TimeLabel(fps.Elapsed)}。");
        return cpuText + (fps is null ? "前台应用帧率无有效采样。" : $"最低采样帧率为 {PerformanceMetric.Fps.Format(fps.Fps)}，出现在 {PerformanceMetrics.TimeLabel(fps.Elapsed)}（{fps.Package}）。");
    }

    public string TemperatureSummary() =>
        $"CPU 最高热区 {PerformanceMetrics.Temperature(Samples.Max(sample => sample.Counters?.CpuTemperatureCelsius))} · GPU 最高温度 {PerformanceMetrics.Temperature(Samples.Max(sample => sample.Counters?.GpuTemperatureCelsius))}";
}

public sealed record PerformanceStatistics(int Count, double? Average, PerformanceSample? Minimum, PerformanceSample? Maximum)
{
    public static PerformanceStatistics Calculate(IEnumerable<PerformanceSample> samples, PerformanceMetric metric)
    {
        var valid = samples.Where(sample => metric == PerformanceMetric.Fps
            ? sample.HasValidFps()
            : sample.Value(metric) is { } value && double.IsFinite(value)).ToArray();
        if (valid.Length == 0) return new(0, null, null, null);

        var average = metric == PerformanceMetric.Fps
            ? valid.Sum(sample => (double)sample.NewFrames.GetValueOrDefault()) / valid.Sum(sample => sample.FrameIntervalSeconds.GetValueOrDefault())
            : valid.Average(sample => sample.Value(metric)!.Value);
        return new(valid.Length, average, valid.MinBy(sample => sample.Value(metric)), valid.MaxBy(sample => sample.Value(metric)));
    }
}

public interface IPerformanceReportStore
{
    const int RecentReportLimit = 50;
    int SkippedReportCount => 0;
    Task<IReadOnlyList<DevicePerformanceReport>> LoadAsync(CancellationToken cancellationToken);
    Task ClearAsync(CancellationToken cancellationToken);
    Task SaveAsync(DevicePerformanceReport report, CancellationToken cancellationToken);
}
