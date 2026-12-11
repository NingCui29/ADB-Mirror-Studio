using System.ComponentModel;
using AdbMirrorStudio.Application.Commands;
using AdbMirrorStudio.Application.Devices;
using AdbMirrorStudio.Infrastructure.Adb;
using AdbMirrorStudio.Infrastructure.Persistence;

namespace AdbMirrorStudio.UnitTests;

public sealed class DevicePerformanceReportTests
{
    [Fact]
    public void FrameCounterUsesOnlyThePrimaryDisplayEvenWhenMirroring()
    {
        const string output = """
            FOREGROUND=com.example/.MainActivity
            SF_PID=135
            + DisplayDevice{11529215047824276049, virtual, "scrcpy"}
            flips=500
            + DisplayDevice{0, internal, primary, "Internal display"}
            flips=80
            + DisplayDevice{1, external, "External display"}
            flips=300
            """;
        var counter = AdbService.ParsePerformanceFrameCounter(output);

        Assert.Equal(new PerformanceFrameCounter("com.example", "com.example/com.example.MainActivity", 135, 0, 80), counter);
        var unsupported = AdbService.ParsePerformanceFrameCounter(output.Replace("flips=80", "flips=unknown"));
        Assert.Equal("com.example", unsupported.Package);
        Assert.Null(unsupported.TotalFrames);
        Assert.Null(AdbService.ParsePerformanceFrameCounter(output.Replace(", primary", "")).TotalFrames);
        Assert.Equal(0L, AdbService.ParsePerformanceFrameCounter("+ DisplayDevice{0, internal, primary}\nflips=0").TotalFrames);
    }

    [Fact]
    public void MissingCpuCountersKeepGpuAndMemoryAvailable()
    {
        var counters = DevicePerformanceParser.Parse("GPU_VALUE=42\nMemTotal: 1000 kB\nMemAvailable: 500 kB");
        var reading = new DevicePerformanceWindow(TimeSpan.FromSeconds(30)).Add(counters, DateTimeOffset.UtcNow);

        Assert.False(counters.CpuAvailable);
        Assert.Null(reading.CpuUsagePercent);
        Assert.Equal(42, reading.GpuUsagePercent);
        Assert.Equal(50, reading.MemoryUsagePercent);
    }

    [Fact]
    public void RestrictedVendorCountersRemainUnavailable()
    {
        var counters = DevicePerformanceParser.Parse("cpu 100 0 0 50 0 0 0 0\nGPU_STATUS=RESTRICTED\nDMC_STATUS=RESTRICTED");

        Assert.True(counters.GpuAccessRestricted);
        Assert.True(counters.DdrAccessRestricted);
        Assert.Null(counters.GpuUsagePercent);
        Assert.Null(counters.DdrUsagePercent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetectionRetainsCompletedSamplesWhenAppVersionLookupIsCancelled(bool unlimited)
    {
        var versionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new PerformanceRunner { VersionStarted = versionStarted };
        var detector = new DevicePerformanceDetector(new AdbService(runner, Environment.ProcessPath!), TimeProvider.System);
        using var stop = new CancellationTokenSource();
        var run = detector.RunAsync(new PerformanceTarget("test", "测试机", "USB", false, "test"),
            unlimited ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(20), _ => { }, stop.Token);
        await versionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();

        var report = await run.WaitAsync(TimeSpan.FromSeconds(5));
        var sample = Assert.Single(report.Samples);
        Assert.Equal("手动结束", report.EndReason);
        Assert.Equal(40, sample.Gpu);
        Assert.Equal("com.example.first", sample.Package);
        Assert.Null(sample.AppVersion);
    }

    [Fact]
    public async Task DetectionRetainsResourcesWhenFpsProbeIsCancelled()
    {
        var frameStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new PerformanceRunner { FrameStarted = frameStarted };
        var detector = new DevicePerformanceDetector(new AdbService(runner, Environment.ProcessPath!), TimeProvider.System);
        using var stop = new CancellationTokenSource();
        var run = detector.RunAsync(new PerformanceTarget("test", "测试机", "USB", false, "test"),
            TimeSpan.FromSeconds(20), _ => { }, stop.Token);
        await frameStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();

        var report = await run.WaitAsync(TimeSpan.FromSeconds(5));
        var sample = Assert.Single(report.Samples);
        Assert.Equal(40, sample.Gpu);
        Assert.Null(sample.Fps);
        Assert.Contains("取消", sample.MissingReason(PerformanceMetric.Fps));
    }

    [Fact]
    public async Task DetectionPreservesEarlierRoundsAndReportsAdbStartupFailure()
    {
        var runner = new PerformanceRunner { FailSamplingFromRound = 2, FailVersion = true };
        var detector = new DevicePerformanceDetector(new AdbService(runner, Environment.ProcessPath!), TimeProvider.System);

        var report = await detector.RunAsync(new PerformanceTarget("test", "测试机", "USB", false, "test"),
            TimeSpan.FromSeconds(20), _ => { }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Equal(DevicePerformanceDetector.AdbUnavailableEndReason, report.EndReason);
        Assert.Collection(report.Samples,
            sample => { Assert.Equal(40, sample.Gpu); Assert.Null(sample.AppVersion); },
            sample =>
            {
                Assert.Null(sample.Gpu);
                Assert.Contains("无法启动本机 ADB", sample.MissingReason(PerformanceMetric.Gpu));
                Assert.Contains("无法启动本机 ADB", sample.MissingReason(PerformanceMetric.Fps));
            });
    }

    [Fact]
    public async Task DetectionReportsInitialAdbStartupFailureWithoutAnEmptyReport()
    {
        var detector = new DevicePerformanceDetector(new AdbService(new PerformanceRunner { FailSamplingFromRound = 1 },
            Environment.ProcessPath!), TimeProvider.System);

        var report = await detector.RunAsync(new PerformanceTarget("test", "测试机", "USB", false, "test"),
            TimeSpan.FromSeconds(20), _ => throw new InvalidOperationException("No sample expected"),
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DevicePerformanceDetector.AdbUnavailableEndReason, report.EndReason);
        Assert.Empty(report.Samples);
    }

    [Fact]
    public void FpsStatisticsIgnoreMissingOrInvalidFrameInputs()
    {
        var valid = RecordedReport(DateTimeOffset.UtcNow).Samples[0];
        var stats = PerformanceStatistics.Calculate([
            valid, valid with { NewFrames = null }, valid with { FrameIntervalSeconds = 0 },
            valid with { FrameIntervalSeconds = double.PositiveInfinity }
        ], PerformanceMetric.Fps);

        Assert.Equal(1, stats.Count);
        Assert.Equal(20, stats.Average);
        Assert.Same(valid, stats.Minimum);
        Assert.Same(valid, stats.Maximum);

        var idle = valid with { Fps = 0, NewFrames = 0, FrameIntervalSeconds = 3 };
        var display = PerformanceStatistics.Calculate([valid, idle, idle with { NewFrames = 1 }], PerformanceMetric.Fps);
        Assert.Equal(2, display.Count);
        Assert.Equal(8, display.Average);
        Assert.Same(idle, display.Minimum);
        Assert.False(idle.HasValidFps(allowZero: false));
    }

    [Fact]
    public async Task HistoryLoadsOnlyTheLatestFiftyFilesAndLeavesEarlierFilesOnDisk()
    {
        var directory = Directory.CreateTempSubdirectory("adb-performance-history-");
        try
        {
            var store = new JsonPerformanceReportStore(directory.FullName);
            var start = new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);
            var original = RecordedReport(start);
            await store.SaveAsync(original, CancellationToken.None);
            for (var index = 1; index <= IPerformanceReportStore.RecentReportLimit; index++)
                await store.SaveAsync(RecordedReport(start.AddMinutes(index)), CancellationToken.None);

            var reports = await store.LoadAsync(CancellationToken.None);

            Assert.Equal(IPerformanceReportStore.RecentReportLimit, reports.Count);
            Assert.Equal(start.AddMinutes(IPerformanceReportStore.RecentReportLimit), reports[0].StartedAt);
            Assert.DoesNotContain(reports, report => report.Id == original.Id);
            Assert.Equal(IPerformanceReportStore.RecentReportLimit + 1, directory.EnumerateFiles("*.json").Count());
            var otherFile = Path.Combine(directory.FullName, "settings.json");
            await File.WriteAllTextAsync(otherFile, "{}");
            await store.ClearAsync(CancellationToken.None);
            Assert.Empty(await store.LoadAsync(CancellationToken.None));
            Assert.Equal(otherFile, Assert.Single(directory.EnumerateFiles()).FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task HistorySkipsMalformedAndInconsistentRecordsWithoutRemovingThem()
    {
        var directory = Directory.CreateTempSubdirectory("adb-performance-history-");
        try
        {
            var store = new JsonPerformanceReportStore(directory.FullName);
            var healthy = RecordedReport(DateTimeOffset.UtcNow);
            var sample = healthy.Samples[0];
            await store.SaveAsync(healthy, CancellationToken.None);
            await store.SaveAsync(healthy with { Id = Guid.NewGuid(), Samples = [sample with { NewFrames = null }] }, CancellationToken.None);
            await store.SaveAsync(healthy with { Id = Guid.NewGuid(), Samples = [sample with { Gaps = [null!] }] }, CancellationToken.None);
            var broken = Path.Combine(directory.FullName, "performance-broken.json");
            await File.WriteAllTextAsync(broken, "{ invalid JSON");

            var loaded = Assert.Single(await store.LoadAsync(CancellationToken.None));

            Assert.Equal(healthy.Id, loaded.Id);
            Assert.False(loaded.UsesDisplayFps);
            Assert.Contains("gfxinfo", PerformanceReportExport.Csv(loaded));
            Assert.Contains("FPS · com.example", PerformanceReportExport.Markdown(loaded));
            Assert.Equal(3, store.SkippedReportCount);
            Assert.Equal(4, directory.EnumerateFiles("*.json").Count());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task DetectionKeepsMainDisplayFpsAcrossForegroundChangesAndCountsIdleTime()
    {
        var adb = new AdbService(new PerformanceRunner(), Environment.ProcessPath!);
        var detector = new DevicePerformanceDetector(adb, TimeProvider.System);
        using var stop = new CancellationTokenSource();
        var round = 0;
        var report = await detector.RunAsync(new PerformanceTarget("test", "测试机", "USB", false, "=复测"),
            TimeSpan.FromSeconds(20), _ => { if (++round == 4) stop.Cancel(); }, stop.Token);

        Assert.Equal("手动结束", report.EndReason);
        Assert.Equal(4, report.Samples.Count);
        Assert.Equal("14", report.Platform!.AndroidVersion);
        Assert.Null(report.Samples[0].Cpu);
        Assert.Equal(70, report.Samples[1].Cpu);
        Assert.Equal(40, report.Samples[1].Gpu);
        Assert.Equal(20, report.Samples[1].Ddr);
        Assert.Equal(60, report.Samples[1].Memory);
        Assert.Null(report.Samples[0].Fps);
        Assert.Equal(100L, report.Samples[1].NewFrames);
        Assert.Equal("com.example.second", report.Samples[2].Package);
        Assert.Equal(0, report.Samples[2].Fps);
        Assert.Equal(0L, report.Samples[2].NewFrames);
        Assert.DoesNotContain(report.Samples[2].Gaps, gap => gap.Metric == PerformanceMetric.Fps);
        Assert.Equal(60L, report.Samples[3].NewFrames);
        Assert.Single(report.Samples.Select(sample => sample.FrameSegment).Distinct());
        Assert.Empty(report.ForegroundFrameSegments());

        var csv = PerformanceReportExport.Csv(report);
        Assert.Contains("'=" + "复测", csv);
        Assert.Equal(5, csv.Split(Environment.NewLine).Length);
        Assert.Contains("SurfaceFlinger", csv);
        Assert.Contains("FPS · 主屏", PerformanceReportExport.Markdown(report));
        Assert.DoesNotContain("FPS · com.example", PerformanceReportExport.Markdown(report));

        var directory = Directory.CreateTempSubdirectory("adb-performance-tests-");
        try
        {
            var store = new JsonPerformanceReportStore(directory.FullName);
            await store.SaveAsync(report, CancellationToken.None);
            var loaded = Assert.Single(await store.LoadAsync(CancellationToken.None));
            Assert.Equal(report.Id, loaded.Id);
            Assert.True(loaded.UsesDisplayFps);
            Assert.Equal(report.Samples.Select(sample => sample.Fps), loaded.Samples.Select(sample => sample.Fps));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static DevicePerformanceReport RecordedReport(DateTimeOffset time) =>
        new(Guid.NewGuid(), new PerformanceTarget("test", "测试机", "USB", false, "test"), null, time, time.AddSeconds(4),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(4), "手动结束",
            [new(TimeSpan.FromSeconds(2), 15, 30, null, 50, 20, null, "com.example", "com.example/.Main", null, 1, 40, 2, [])]);

    private sealed class PerformanceRunner : ICommandRunner
    {
        private int _frames;
        private int _resources;
        public TaskCompletionSource? VersionStarted { get; init; }
        public TaskCompletionSource? FrameStarted { get; init; }
        public int? FailSamplingFromRound { get; init; }
        public bool FailVersion { get; init; }

        public async Task<CommandResult> RunAsync(CommandRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var command = request.Arguments[^1];
            if (command.StartsWith("activity=", StringComparison.Ordinal) && _frames + 1 >= FailSamplingFromRound
                || command.StartsWith("dumpsys -t 2 package", StringComparison.Ordinal) && FailVersion)
                throw new Win32Exception(5);
            if (command.StartsWith("head -n 1", StringComparison.Ordinal) && _resources + 1 >= FailSamplingFromRound)
                throw new InvalidOperationException("ADB process did not start");
            var gate = command.StartsWith("dumpsys -t 2 package", StringComparison.Ordinal) ? VersionStarted
                : command.StartsWith("activity=", StringComparison.Ordinal) ? FrameStarted : null;
            if (gate is not null)
            {
                gate.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            var output = command switch
            {
                _ when command.StartsWith("activity=", StringComparison.Ordinal) => FrameOutput(++_frames),
                _ when command.StartsWith("head -n 1", StringComparison.Ordinal) => ResourceOutput(++_resources),
                _ when command.StartsWith("getprop", StringComparison.Ordinal) => "14\n34\n",
                _ when command.StartsWith("dumpsys -t 2 package", StringComparison.Ordinal) => "1.2.0\n",
                _ => throw new InvalidOperationException("Unexpected ADB command")
            };
            return new CommandResult(0, output, string.Empty, TimeSpan.Zero, false, false);
        }

        private static string FrameOutput(int index)
        {
            var package = index < 3 ? "com.example.first" : "com.example.second";
            var total = index switch { 1 => 100, 2 or 3 => 200, _ => 260 };
            return $"FOREGROUND={package}/.Main\nSF_PID=100\n+ DisplayDevice{{0, internal, primary}}\nflips={total}\n";
        }

        private static string ResourceOutput(int index) =>
            $"cpu {index * 70} 0 0 {index * 30} 0 0 0 0\nGPU_VALUE=40\nDMC_VALUE=20@2112000000Hz\nMemTotal: 1000 kB\nMemAvailable: 400 kB\n";
    }
}
