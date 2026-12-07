using AdbMirrorStudio.Infrastructure.Persistence;

namespace AdbMirrorStudio.UnitTests;

public sealed partial class MainViewModelBehaviorTests
{
    [Fact]
    public async Task Shell_LateOutputAndClearStayWithTheOriginalDevice()
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = Create(new FakeAdb { Shell = _ => completion.Task });
        model.SelectedDeviceSerial = "first";
        var pending = model.RunDeviceShellCommandAsync("first", "echo first");
        model.SelectedDeviceSerial = "second";
        completion.SetResult("only on first");
        await pending;
        Assert.Empty(model.ShellCommandHistory);
        Assert.DoesNotContain("only on first", model.ShellOutput);
        await model.RunDeviceShellCommandAsync("second", "echo second");
        await model.ClearShellCommandHistoryAsync();
        Assert.Empty(model.ShellCommandHistory);
        model.SelectedDeviceSerial = "first";
        Assert.Equal(["echo first"], model.ShellCommandHistory);
        Assert.Contains("only on first", model.ShellOutput);
        await model.ClearShellCommandHistoryAsync(allDevices: true);
        Assert.False(model.HasAnyShellHistory);
    }

    [Fact]
    public async Task Shell_RunRequiresAnOnlineTargetAndNonblankInput()
    {
        using var model = Create(new FakeAdb { Devices = [Device("device")] });
        await model.RefreshAsync();
        model.SelectedDeviceSerial = "device";
        model.ShellCommand = "   ";
        Assert.False(model.CanRunShellCommand);
        model.ShellCommand = "getprop ro.build.version.release";
        Assert.True(model.CanRunShellCommand);
        model.SelectedDeviceSerial = null;
        Assert.False(model.CanRunShellCommand);
    }

    [Fact]
    public async Task Shell_HostAdbInputShowsCorrectionWithoutExecutingOrBecomingBusy()
    {
        var adb = new FakeAdb();
        using var model = Create(adb);

        model.SelectedDeviceSerial = "selected-device";
        await model.RunDeviceShellCommandAsync("selected-device", "adb shell pm list packages | findstr com.android");

        Assert.Empty(adb.ShellCommands);
        Assert.Empty(model.ShellCommandHistory);
        Assert.Contains("pm list packages com.android", model.ShellOutput);
        Assert.Contains("未执行", model.StatusText);
        Assert.False(model.IsBusy);
        Assert.False(model.IsShellCommandRunning);

        await model.RunDeviceShellCommandAsync("selected-device", "pm list packages com.android");

        Assert.Equal(("selected-device", "pm list packages com.android"), Assert.Single(adb.ShellCommands));
        Assert.DoesNotContain("输入提示", model.ShellOutput);
    }

    [Fact]
    public void Shell_ValidationBeforeConfirmationShowsActionableInputHint()
    {
        using var model = Create(new FakeAdb());

        Assert.False(model.TryValidateDeviceShellCommand("adb -s other-device shell getprop"));
        Assert.Contains("adb shell", model.ShellOutput);
        Assert.Contains("未执行", model.StatusText);
        Assert.True(model.TryValidateDeviceShellCommand("echo 'adb shell' | grep adb"));
    }

    [Fact]
    public async Task Shell_HistoryKeepsRecentDistinctCommandsAcrossRestarts()
    {
        var settings = new FakeSettings();
        using (var model = Create(new FakeAdb(), settings: settings))
        {
            for (var index = 0; index < 51; index++)
            {
                await model.RunDeviceShellCommandAsync("first-device", $"echo command-{index}");
            }

            await model.RunDeviceShellCommandAsync("second-device", "  echo command-3  ");
            await model.RunDeviceShellCommandAsync("second-device", "echo Command-3");
        }

        using var reopened = Create(new FakeAdb(), settings: settings);
        await reopened.InitializeAsync();

        reopened.SelectedDeviceSerial = "first-device";
        Assert.True(reopened.HasShellCommandHistory);
        Assert.Equal(50, reopened.ShellCommandHistory.Count);
        Assert.Equal(["echo command-50", "echo command-49", "echo command-48"], reopened.ShellCommandHistory.Take(3));
        Assert.Single(reopened.ShellCommandHistory, command => command == "echo command-3");
        Assert.DoesNotContain("echo command-0", reopened.ShellCommandHistory);
        reopened.SelectedDeviceSerial = "second-device";
        Assert.Equal(["echo Command-3", "echo command-3"], reopened.ShellCommandHistory);
        Assert.Empty(reopened.ShellCommand);
        Assert.Equal("尚未执行设备命令。", reopened.ShellOutput);
    }

    [Fact]
    public async Task Shell_HistoryNavigationRestoresTheDraftAndStartsOverAfterEditing()
    {
        var adb = new FakeAdb();
        using var model = Create(adb);
        model.SelectedDeviceSerial = "device";
        await model.RunDeviceShellCommandAsync("device", "getprop ro.product.model");
        await model.RunDeviceShellCommandAsync("device", "echo latest");
        model.ShellCommand = "unfinished";

        Assert.True(model.BrowseShellCommandHistory(older: true));
        Assert.Equal("echo latest", model.ShellCommand);
        Assert.True(model.BrowseShellCommandHistory(older: true));
        Assert.True(model.BrowseShellCommandHistory(older: true));
        Assert.Equal("getprop ro.product.model", model.ShellCommand);
        Assert.True(model.BrowseShellCommandHistory(older: false));
        Assert.Equal("echo latest", model.ShellCommand);
        Assert.True(model.BrowseShellCommandHistory(older: false));
        Assert.Equal("unfinished", model.ShellCommand);
        Assert.False(model.BrowseShellCommandHistory(older: false));

        Assert.True(model.BrowseShellCommandHistory(older: true));
        model.ShellCommand = "echo edited";
        Assert.True(model.BrowseShellCommandHistory(older: true));
        Assert.Equal("echo latest", model.ShellCommand);
        Assert.True(model.BrowseShellCommandHistory(older: false));
        Assert.Equal("echo edited", model.ShellCommand);
        Assert.Equal(2, adb.ShellCommands.Count);
    }

    [Fact]
    public async Task Shell_SavingHistoryInASecondViewModelPreservesOtherPreferencesAndCommands()
    {
        var directory = Directory.CreateTempSubdirectory("adb-shared-settings-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            using var first = Create(new FakeAdb(), settings: new JsonAppSettingsStore(path));
            using var second = Create(new FakeAdb(), settings: new JsonAppSettingsStore(path));
            await first.InitializeAsync();
            await second.InitializeAsync();

            first.SelectedDeviceSerial = second.SelectedDeviceSerial = "device";
            await first.SetAutoRefreshAsync(false);
            await first.RunDeviceShellCommandAsync("device", "echo first");
            await second.RunDeviceShellCommandAsync("device", "echo second");

            var saved = await new JsonAppSettingsStore(path).LoadAsync();
            Assert.False(saved.AutoRefresh);
            Assert.Equal(["echo second", "echo first"], saved.ShellHistoryByDevice!["device"]);
            Assert.Equal(saved.ShellHistoryByDevice!["device"], second.ShellCommandHistory);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Shell_ClearHistoryCanBeRetriedAndStaysClearedAfterACommandFinishes()
    {
        var completion = new TaskCompletionSource<string>();
        var settings = new FakeSettings();
        using var model = Create(new FakeAdb { Shell = _ => completion.Task }, settings: settings);
        model.SelectedDeviceSerial = "device";
        model.ShellCommand = "unfinished";
        var run = model.RunDeviceShellCommandAsync("device", "getprop ro.product.model");
        Assert.Equal(["getprop ro.product.model"], settings.Settings.ShellHistoryByDevice!["device"]);

        model.ClearShellOutput();
        Assert.True(model.HasShellCommandHistory);
        settings.SaveFailure = new IOException("Settings file is temporarily locked");
        await model.ClearShellCommandHistoryAsync();
        Assert.True(model.HasShellCommandHistory);

        settings.SaveFailure = null;
        await model.ClearShellCommandHistoryAsync();
        completion.SetResult("test-device");
        await run;

        Assert.False(model.HasShellCommandHistory);
        Assert.False(settings.Settings.ShellHistoryByDevice!.ContainsKey("device"));
        Assert.Equal("unfinished", model.ShellCommand);
        Assert.Contains("test-device", model.ShellOutput);
    }
}
