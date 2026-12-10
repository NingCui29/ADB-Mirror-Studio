using AdbMirrorStudio.Application.Devices;

namespace AdbMirrorStudio.UnitTests;

public sealed partial class MainViewModelBehaviorTests
{
    [Fact]
    public async Task ClearingHistoryDuringCaptureKeepsSamplingAndSavesTheNextReport()
    {
        var directory = Directory.CreateTempSubdirectory("capture-clear-");
        try
        {
            var store = new AdbMirrorStudio.Infrastructure.Persistence.JsonPerformanceReportStore(directory.FullName);
            using var model = Create(new FakeAdb { Devices = [Device("target")] }, performanceReports: store);
            await model.RefreshAsync();
            await model.LoadPerformanceReportsAsync();
            var previous = model.StartPerformanceTestAsync(Timeout.InfiniteTimeSpan, "历史");
            await model.StopPerformanceTestAsync();
            await previous;
            Assert.Equal("当前显示 1 份本机报告", model.PerformanceHistoryNotice);
            Assert.True(model.CanClearPerformanceReports);

            var capture = model.StartPerformanceTestAsync(Timeout.InfiniteTimeSpan, "本次");
            try
            {
                Assert.Contains("采集中", model.CurrentCaptureNotice);
                await model.ClearPerformanceReportsAsync();
                Assert.True(model.IsPerformanceTestRunning);
                Assert.Empty(model.PerformanceReports);
                Assert.Empty(model.PerformanceHistoryNotice);
                Assert.False(model.CanClearPerformanceReports);
            }
            finally { await model.StopPerformanceTestAsync(); }
            await capture;
            Assert.Empty(model.CurrentCaptureNotice);
            Assert.Equal("本次", Assert.Single(await store.LoadAsync(CancellationToken.None)).Target.Scenario);
            Assert.True(model.CanClearPerformanceReports);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerformanceHistoryLoadsOnlyOnDemandAndSharesTheInFlightLoad()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<DevicePerformanceReport>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakePerformanceReports(_ => completion.Task) { SkippedReportCount = 1 };
        using var model = Create(new FakeAdb(), performanceReports: store);

        await model.InitializeAsync();
        Assert.Equal(0, store.LoadCalls);

        var first = model.LoadPerformanceReportsAsync();
        Assert.Same(first, model.LoadPerformanceReportsAsync());
        Assert.True(model.IsPerformanceHistoryLoading);
        completion.SetResult([]);
        await first;

        Assert.False(model.IsPerformanceHistoryLoading);
        Assert.Contains("已跳过 1 份", model.PerformanceHistoryNotice);
        await model.LoadPerformanceReportsAsync();
        Assert.Equal(1, store.LoadCalls);
    }

    [Fact]
    public async Task PerformanceHistoryFailureCanBeRetriedOnTheNextOpen()
    {
        var attempt = 0;
        var store = new FakePerformanceReports(_ => ++attempt == 1
            ? Task.FromException<IReadOnlyList<DevicePerformanceReport>>(new IOException("History unavailable"))
            : Task.FromResult<IReadOnlyList<DevicePerformanceReport>>([]));
        using var model = Create(new FakeAdb(), performanceReports: store);

        await model.LoadPerformanceReportsAsync();
        Assert.Contains("可重试", model.PerformanceHistoryNotice);

        await model.LoadPerformanceReportsAsync();
        Assert.Empty(model.PerformanceHistoryNotice);
        Assert.Equal(2, store.LoadCalls);
    }

    private sealed class FakePerformanceReports(Func<CancellationToken, Task<IReadOnlyList<DevicePerformanceReport>>> load) : IPerformanceReportStore
    {
        public int LoadCalls { get; private set; }
        public int SkippedReportCount { get; init; }

        public Task<IReadOnlyList<DevicePerformanceReport>> LoadAsync(CancellationToken cancellationToken)
        {
            LoadCalls++;
            return load(cancellationToken);
        }

        public Task ClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SaveAsync(DevicePerformanceReport report, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
