using AdbMirrorStudio.Domain.Settings;
using AdbMirrorStudio.Infrastructure.Persistence;

namespace AdbMirrorStudio.UnitTests;

public sealed class JsonAppSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "AdbMirrorStudio.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(null, 100)]
    [InlineData(0, 0)]
    [InlineData(64, 64)]
    public async Task Load_GlassTransparencyDefaultsOnlyWhenMissing(int? saved, int expected)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        var data = new System.Text.Json.Nodes.JsonObject { ["schemaVersion"] = 2, ["theme"] = "GlassDark" };
        if (saved.HasValue) data["glassTransparency"] = saved.Value;
        await File.WriteAllTextAsync(path, data.ToJsonString());
        var actual = await new JsonAppSettingsStore(path).LoadAsync();
        Assert.Equal("GlassDark", actual.Theme);
        Assert.Equal(expected, actual.GlassTransparency);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAndLoad_RoundTripsSettings(bool performanceMonitoringEnabled)
    {
        var store = new JsonAppSettingsStore(Path.Combine(_directory, "settings.json"));
        var expected = AppSettings.Default with
        {
            Theme = "Dark",
            LastEndpoint = "pixel.local:5555",
            HasConnectedBefore = true,
            PerformanceMonitoringEnabled = performanceMonitoringEnabled,
            RememberedEndpoints = ["pixel.local:5555", "192.168.1.8:5555"],
            ShellCommandHistory = ["echo '你好'", "pm list packages | grep com.android"]
        };

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.Theme, actual.Theme);
        Assert.Equal(expected.Language, actual.Language);
        Assert.Equal(expected.LastEndpoint, actual.LastEndpoint);
        Assert.Equal(expected.AutoRefresh, actual.AutoRefresh);
        Assert.Equal(expected.PerformanceMonitoringEnabled, actual.PerformanceMonitoringEnabled);
        Assert.Equal(expected.MirrorProfileId, actual.MirrorProfileId);
        Assert.Equal(expected.FirstRunCompleted, actual.FirstRunCompleted);
        Assert.Equal(expected.AutoReconnect, actual.AutoReconnect);
        Assert.Equal(expected.HasConnectedBefore, actual.HasConnectedBefore);
        Assert.Equal(expected.RememberedEndpoints, actual.RememberedEndpoints);
        Assert.Equal(expected.ShellCommandHistory, actual.ShellCommandHistory);
        Assert.False(File.Exists(Path.Combine(_directory, "settings.json.tmp")));
    }

    [Fact]
    public async Task Load_CorruptFile_ReturnsDefaults_AndPreservesTheOriginalFile()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, "{not-json");
        var store = new JsonAppSettingsStore(path);

        var actual = await store.LoadAsync();

        Assert.Equal(AppSettings.Default, actual);
        Assert.Contains("损坏", store.LastLoadWarning!);
        Assert.False(File.Exists(path));
        var backup = Assert.Single(Directory.GetFiles(_directory, "*.bak"));
        Assert.Contains(".corrupt-", backup);
        Assert.Equal("{not-json", await File.ReadAllTextAsync(backup));
    }

    [Fact]
    public async Task Load_LockedFile_ReturnsDefaults_WithoutDeletingTheOriginal()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, "{}");
        await using var lockStream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var store = new JsonAppSettingsStore(path);

        var actual = await store.LoadAsync();

        Assert.Equal(AppSettings.Default, actual);
        Assert.Contains("暂时不可读取", store.LastLoadWarning!);
        Assert.True(File.Exists(path));
        Assert.Equal([path], Directory.GetFiles(_directory, "*.json"));
    }

    [Fact]
    public async Task Load_AfterSuccessfulRoundTrip_HasNoWarning()
    {
        var store = new JsonAppSettingsStore(Path.Combine(_directory, "settings.json"));
        await store.SaveAsync(AppSettings.Default with { Theme = "Dark" });

        var actual = await store.LoadAsync();

        Assert.Equal("Dark", actual.Theme);
        Assert.Null(store.LastLoadWarning);
    }

    [Fact]
    public async Task Load_LegacySettings_UpgradesToRememberedHistoryWithoutAutoConnect()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, """
            {
              "schemaVersion": 1,
              "theme": "System",
              "language": "zh-CN",
              "lastEndpoint": "pixel.local:5555",
              "autoRefresh": true,
              "mirrorProfileId": "balanced",
              "firstRunCompleted": true,
              "autoReconnect": true,
              "hasConnectedBefore": true
            }
            """);

        var loaded = await new JsonAppSettingsStore(path).LoadAsync();
        var upgraded = loaded.UpgradeConnectionHistory();

        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.SchemaVersion);
        Assert.Equal(["pixel.local:5555"], upgraded.RememberedEndpoints);
        Assert.False(upgraded.AutoReconnect);
        Assert.False(upgraded.PerformanceMonitoringEnabled);
    }

    [Fact]
    public async Task Load_PreviousSettings_DefaultsToDisabledMonitoringAndEmptyShellHistory()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, """
            {
              "schemaVersion": 2,
              "theme": "Dark",
              "language": "zh-CN",
              "lastEndpoint": "",
              "autoRefresh": true,
              "mirrorProfileId": "balanced"
            }
            """);

        var actual = await new JsonAppSettingsStore(path).LoadAsync();

        Assert.Equal("Dark", actual.Theme);
        Assert.True(actual.AutoRefresh);
        Assert.False(actual.PerformanceMonitoringEnabled);
        Assert.Empty(actual.ShellCommandHistory);
    }

    [Fact]
    public async Task Save_ConcurrentStoreInstancesKeepCompleteSettingsAndDoNotLeaveTemporaryFiles()
    {
        var path = Path.Combine(_directory, "settings.json");
        var candidates = Enumerable.Range(0, 24)
            .Select(index => AppSettings.Default with { LastEndpoint = $"{index}:" + new string('x', 64 * 1024) })
            .ToArray();

        await Task.WhenAll(candidates.Select(settings => new JsonAppSettingsStore(path).SaveAsync(settings)));
        var actual = await new JsonAppSettingsStore(path).LoadAsync();

        Assert.Contains(candidates, item => item.LastEndpoint == actual.LastEndpoint);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Save_PreCancelledOperationPreservesSavedSettings()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new JsonAppSettingsStore(path);
        await store.SaveAsync(AppSettings.Default with { LastEndpoint = "original.local:5555" });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SaveAsync(AppSettings.Default, new CancellationToken(true)));

        Assert.Equal("original.local:5555", (await store.LoadAsync()).LastEndpoint);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Save_CanReplaceFileWhileAnotherReaderRetainsPreviousSnapshot()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new JsonAppSettingsStore(path);
        await store.SaveAsync(AppSettings.Default);
        await using var previousSnapshot = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);

        await store.SaveAsync(AppSettings.Default with { Theme = "Dark" });

        Assert.Equal("Dark", (await store.LoadAsync()).Theme);
        using var reader = new StreamReader(previousSnapshot);
        Assert.Contains(AppSettings.Default.Theme, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Update_UsesCurrentSettingsInsteadOfAPreviouslyLoadedSnapshot()
    {
        var path = Path.Combine(_directory, "settings.json");
        var first = new JsonAppSettingsStore(path);
        var second = new JsonAppSettingsStore(path);
        Assert.True((await second.LoadAsync()).AutoRefresh);

        await first.UpdateAsync(settings => settings with { AutoRefresh = false });
        await second.UpdateAsync(settings => settings with { ShellCommandHistory = ["getprop"] });

        var actual = await first.LoadAsync();
        Assert.False(actual.AutoRefresh);
        Assert.Equal(["getprop"], actual.ShellCommandHistory);
    }

    [Fact]
    public async Task Update_SerializesConcurrentReadModifyWriteOperations()
    {
        var path = Path.Combine(_directory, "settings.json");
        var expected = Enumerable.Range(1, 24).Select(index => $"command-{index}").ToArray();
        await Task.WhenAll(expected.Select(command => new JsonAppSettingsStore(path).UpdateAsync(settings => settings with
        {
            ShellCommandHistory = [.. settings.ShellCommandHistory, command]
        })));

        var actual = await new JsonAppSettingsStore(path).LoadAsync();
        Assert.Equal(expected.Order(), actual.ShellCommandHistory.Order());
    }

    [Fact]
    public async Task Update_WaitsForAnExclusiveFileLockAndCanBeCancelled()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        var store = new JsonAppSettingsStore(path);
        await store.SaveAsync(AppSettings.Default);
        using (var otherInstance = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.UpdateAsync(
                settings => settings with { Theme = "Dark" }, cancellation.Token));
        }

        Assert.Equal(AppSettings.Default.Theme, (await store.LoadAsync()).Theme);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
