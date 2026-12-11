using System.Text.Json;
using AdbMirrorStudio.Application.Devices;
using AdbMirrorStudio.Infrastructure.Serialization;

namespace AdbMirrorStudio.Infrastructure.Persistence;

public sealed class JsonPerformanceReportStore(string directory) : IPerformanceReportStore
{
    public int SkippedReportCount { get; private set; }

    public Task<IReadOnlyList<DevicePerformanceReport>> LoadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => LoadRecentAsync(cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<DevicePerformanceReport>> LoadRecentAsync(CancellationToken cancellationToken)
    {
        SkippedReportCount = 0;
        if (!Directory.Exists(directory)) return [];
        var reports = new List<DevicePerformanceReport>();
        var recent = Directory.EnumerateFiles(directory, "performance-*.json")
            .OrderDescending(StringComparer.Ordinal)
            .Take(IPerformanceReportStore.RecentReportLimit);
        foreach (var path in recent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var report = await JsonSerializer.DeserializeAsync(stream, AdbMirrorStudioJsonContext.Default.DevicePerformanceReport,
                    cancellationToken).ConfigureAwait(false);
                if (report is not null && IsConsistent(report))
                {
                    reports.Add(report);
                    continue;
                }
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException) { }
            SkippedReportCount++;
        }
        return reports.OrderByDescending(report => report.StartedAt).ToArray();
    }

    private static bool IsConsistent(DevicePerformanceReport report)
    {
        if (report.Id == Guid.Empty || report.Target is null || string.IsNullOrWhiteSpace(report.Target.Serial)
            || report.Samples is not { Count: > 0 } || report.Elapsed < TimeSpan.Zero)
        {
            return false;
        }

        var previous = TimeSpan.Zero;
        foreach (var sample in report.Samples)
        {
            if (sample is null || sample.Elapsed < previous || sample.Elapsed > report.Elapsed
                || sample.Gaps is null || sample.Gaps.Any(gap => gap is null || string.IsNullOrWhiteSpace(gap.Reason)
                    || gap.Metric is { } metric && !Enum.IsDefined(metric))
                || sample.Fps is not null && !sample.HasValidFps(allowZero: report.UsesDisplayFps)) return false;
            previous = sample.Elapsed;
        }
        return true;
    }

    public Task ClearAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "performance-*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(file);
        }
        SkippedReportCount = 0;
    }, cancellationToken);

    public async Task SaveAsync(DevicePerformanceReport report, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"performance-{report.StartedAt:yyyyMMdd-HHmmss}-{report.Id:N}.json");
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, report, AdbMirrorStudioJsonContext.Default.DevicePerformanceReport, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
