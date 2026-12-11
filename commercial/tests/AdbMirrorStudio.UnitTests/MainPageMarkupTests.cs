using System.Xml.Linq;

namespace AdbMirrorStudio.UnitTests;

public sealed class MainPageMarkupTests
{
    [Fact]
    public void CancelledFilePickerPreservesExistingQueue()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MainPage.xaml.cs"));
        var start = source.IndexOf("var files = await picker.PickMultipleFilesAsync();", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("ViewModel.AppendTransferFiles(files.Select(file => file.Path));", start, StringComparison.Ordinal);
        Assert.True(end > start);
        Assert.Contains("if (_shutdown || files.Count == 0) return;", source[start..end]);
    }

    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void UnifiedRailSeparatesDeviceFunctionsFromGlobalTasksAndSettings()
    {
        var navigation = ElementNamed("Navigation");
        var footer = ElementNamed("FooterNavigation");
        Assert.Equal(Ui + "ListView", navigation.Name);
        Assert.Equal(Ui + "ListView", footer.Name);
        Assert.Equal(["screen", "performance", "ui-test", "files", "apps", "terminal"], navigation
            .Elements(Ui + "ListViewItem").Select(item => (string?)item.Attribute("Tag")));
        Assert.Equal(["屏幕镜像", "性能检测", "界面测试", "文件管理", "应用管理", "终端"], navigation
            .Elements(Ui + "ListViewItem").Select(item => (string?)item.Attribute("AutomationProperties.Name")));
        Assert.Equal(["tasks", "settings"], footer
            .Elements(Ui + "ListViewItem").Select(item => (string?)item.Attribute("Tag")));
        foreach (var selector in new[] { navigation, footer })
        {
                Assert.Equal("Navigation_SelectionChanged", (string?)selector.Attribute("SelectionChanged"));
            Assert.Contains(selector.Ancestors(), ancestor => (string?)ancestor.Attribute(Xaml + "Name") == "DeviceRail");
        }
        Assert.Equal("0", (string?)navigation.Attribute("SelectedIndex"));
        Assert.Equal("WorkbenchShell", (string?)ElementNamed("DeviceRail").Parent?.Attribute(Xaml + "Name"));
        Assert.Empty(Markup.Descendants(Ui + "NavigationView"));
        Assert.DoesNotContain(Markup.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "WorkspaceTabs");
    }

    [Fact]

    public void DeviceWorkspaceStartsOnScreenAndKeepsPerformanceReportsAccessibleWithoutADevice()
    {
        Assert.Equal(["UiTestScrollViewer", "FilesScrollViewer", "AppsScrollViewer", "TerminalScrollViewer"],
            ElementNamed("WorkspacePanels").Elements(Ui + "ScrollViewer").Select(panel => (string?)panel.Attribute(Xaml + "Name")));
        var screen = ElementNamed("ScreenScrollViewer");
        var performance = ElementNamed("PerformanceArea");
        Assert.Null(screen.Attribute("Visibility"));
        Assert.Equal("Collapsed", (string?)performance.Attribute("Visibility"));
        Assert.Equal((string?)screen.Parent?.Attribute(Xaml + "Name"), (string?)performance.Parent?.Attribute(Xaml + "Name"));
        Assert.Equal("WorkspaceView", (string?)performance.Parent?.Attribute(Xaml + "Name"));
    }

    [Fact]
    public void FilesAndAppsOwnTheirRespectiveCommands()
    {
        var fileHandlers = WorkspaceArea("文件").Descendants()
            .Select(element => (string?)element.Attribute("Click"))
            .Where(value => value is not null)
            .ToHashSet(StringComparer.Ordinal);
        var appHandlers = WorkspaceArea("应用").Descendants()
            .Select(element => (string?)element.Attribute("Click"))
            .Where(value => value is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("ChooseFile_Click", fileHandlers);
        Assert.Contains("PushFile_Click", fileHandlers);
        Assert.Contains("RemoveTransferFile_Click", fileHandlers);
        Assert.DoesNotContain("ChooseDownloadDirectory_Click", fileHandlers);
        Assert.Contains("PickSingleFolderAsync()", MethodCode("PullRemoteFile_Click"), StringComparison.Ordinal);
        Assert.Contains("PullRemoteFile_Click", fileHandlers);
        Assert.DoesNotContain("ChooseAndInstallApk_Click", fileHandlers);
        Assert.Contains("ChooseAndInstallApk_Click", appHandlers);
        Assert.Contains("AppAction_Click", appHandlers);
    }

    [Fact]

    public void DeviceRailProvidesSingleSearchableTargetSelection()
    {
        var selector = ElementNamed("DeviceList");
        Assert.Contains(ElementNamed("DevicePickerButton").Ancestors(), ancestor => (string?)ancestor.Attribute(Xaml + "Name") == "DeviceRail");
        Assert.Contains(selector.Ancestors(), ancestor => (string?)ancestor.Attribute(Xaml + "Name") == "DevicePickerContent");
        Assert.Equal("DevicePicker_ItemClick", (string?)selector.Attribute("ItemClick"));
        Assert.Equal("True", (string?)selector.Attribute("IsItemClickEnabled"));
        Assert.NotNull(selector.Attribute("MaxHeight"));
        Assert.Equal("DeviceSearch_Changed", (string?)ElementNamed("DeviceSearchBox").Attribute("TextChanged"));
        Assert.Contains("ViewModel.SelectedDeviceSerial = device.Serial", MethodCode("DevicePicker_ItemClick"), StringComparison.Ordinal);
        Assert.DoesNotContain(Markup.Descendants(), element =>
            (string?)element.Attribute(Xaml + "Name") is "TransferDeviceSelector" or "ToolsDeviceSelector");
    }

    [Fact]
    public void SettingsOwnsOnlyAppScopedSections()
    {
        var labels = ElementNamed("SettingsView").Descendants(Ui + "TextBlock")
            .Select(item => (string?)item.Attribute("Text"))
            .Where(value => value is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("外观", labels);
        Assert.Contains("设备与镜像", labels);
        Assert.Contains("系统维护", labels);
        Assert.Contains("正式发行版", labels);
        Assert.Contains(ElementNamed("DiagnosticsCard").Descendants(Ui + "Button"),
            button => (string?)button.Attribute("Click") == "CheckUpdates_Click");
        Assert.Contains(ElementNamed("DeviceDetailsContent").Descendants(Ui + "Button"),
            button => (string?)button.Attribute(Xaml + "Name") == "MirrorSettingsButton");
        Assert.Empty(ElementNamed("SettingsView").Descendants(Ui + "TabViewItem"));
        Assert.Equal(["Glass", "Light", "Dark"], ElementNamed("ThemeSelector").Elements(Ui + "RadioButton").Select(theme => (string?)theme.Attribute("Tag")));
        var palette = XDocument.Load(FixturePath("MaterialTheme.xaml"));
        string? Canvas(string theme) => (string?)palette.Descendants(Ui + "ResourceDictionary")
            .Single(dictionary => (string?)dictionary.Attribute(Xaml + "Key") == theme)
            .Elements(Ui + "SolidColorBrush")
            .Single(brush => (string?)brush.Attribute(Xaml + "Key") == "SkySurfaceBrush").Attribute("Color");
        Assert.Equal("#F6F3ED", Canvas("Light"));
        Assert.Equal("#17181A", Canvas("Default"));
        Assert.Equal("True", (string?)ElementNamed("WarmThemeOption").Attribute("IsChecked"));
        Assert.Contains(ElementNamed("SettingsView").Descendants(Ui + "TextBlock"),
            item => (string?)item.Attribute("Text") == "{Binding AppReleaseLabel}");
    }

    [Fact]
    public void GlobalStatusIsBoundedAndIndependentOfSwitchedViews()
    {
        var notification = ElementNamed("StatusNotification");
        Assert.Equal("WorkbenchShell", (string?)notification.Parent?.Attribute(Xaml + "Name"));
        Assert.Equal("{Binding IsStatusOpen, Mode=TwoWay}", (string?)notification.Attribute("IsOpen"));
        Assert.Equal("{Binding StatusText}", (string?)notification.Attribute("Message"));
        Assert.Equal("Right", (string?)notification.Attribute("HorizontalAlignment"));
        Assert.Equal("Bottom", (string?)notification.Attribute("VerticalAlignment"));
        Assert.Equal("560", (string?)notification.Attribute("MaxWidth"));
        Assert.Null(notification.Element(Ui + "InfoBar.ActionButton"));
        var actions = notification.Descendants(Ui + "MenuFlyoutItem")
            .Select(item => new
            {
                Text = (string?)item.Attribute("Text"),
                Click = (string?)item.Attribute("Click")
            })
            .ToArray();

        Assert.Contains(actions, action => action is { Text: "复制状态", Click: "CopyStatus_Click" });
        Assert.Contains(actions, action => action is { Text: "打开诊断", Click: "OpenDiagnostics_Click" });
    }

    [Fact]
    public void NavigationKeepsOneActiveSectionWithoutChangingTargetDevice()
    {
        var selection = MethodCode("SelectSection");
        Assert.Contains("Navigation.SelectedItem =", selection, StringComparison.Ordinal);
        Assert.Contains("FooterNavigation.SelectedItem =", selection, StringComparison.Ordinal);
        Assert.Contains("_synchronizingNavigation = true;", selection, StringComparison.Ordinal);
        Assert.Contains("_synchronizingNavigation = false;", selection, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedDeviceSerial", selection, StringComparison.Ordinal);
        Assert.DoesNotContain("DeviceList.Selected", selection, StringComparison.Ordinal);
        foreach (var panel in new[] { "UiTestScrollViewer", "FilesScrollViewer", "AppsScrollViewer", "TerminalScrollViewer", "TasksView", "SettingsView" })
            Assert.Contains($"{panel}.Visibility =", selection, StringComparison.Ordinal);

        Assert.Contains("UpdateWorkspaceContent();", selection, StringComparison.Ordinal);
        var workspace = MethodCode("UpdateWorkspaceContent");
        Assert.Contains("_selectedSection == \"screen\" && hasDevices", workspace, StringComparison.Ordinal);
        Assert.Contains("_selectedSection == \"performance\" && (hasDevices || PerformanceWorkspace.IsShowingReport)", workspace, StringComparison.Ordinal);
        Assert.Contains("ScreenScrollViewer.Visibility = showMirror", workspace, StringComparison.Ordinal);
        Assert.Contains("PerformanceArea.Visibility = showPerformance", workspace, StringComparison.Ordinal);
        Assert.Contains("StandardWorkspaceContent.Visibility = showMirror || showPerformance ? Visibility.Collapsed", workspace, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedDeviceSerial", workspace, StringComparison.Ordinal);
        Assert.DoesNotContain("DeviceList.Selected", workspace, StringComparison.Ordinal);

        var handler = MethodCode("Navigation_SelectionChanged");
        Assert.Contains("_synchronizingNavigation", handler, StringComparison.Ordinal);
        Assert.Contains("SelectSection(_selectedSection);", handler, StringComparison.Ordinal);
        Assert.DoesNotContain(".Focus(", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceCardShowsStatusImmediatelyAfterDeviceName()
    {
        var deviceName = Markup.Descendants(Ui + "TextBlock")
            .Single(element => (string?)element.Attribute("Text") == "{Binding ModelLabel}");
        var row = deviceName.Parent ?? throw new InvalidDataException("设备名称缺少容器。");
        var bindings = row.Descendants(Ui + "TextBlock")
            .Select(element => (string?)element.Attribute("Text")
                ?? throw new InvalidDataException("设备状态缺少 Text。"))
            .ToArray();

        Assert.Equal(
            ["{Binding ModelLabel}", "{Binding StateLabel}", "{Binding ConnectionLabel}", "当前", "{Binding Serial}"],
            bindings);
    }

    [Fact]
    public void DevicePickerOwnsUtilityActionsAndTargetedConnectionMenu()
    {
        var toolbar = ElementNamed("DeviceToolbar");
        var picker = toolbar.Ancestors(Ui + "Button").Single();
        Assert.Equal("DevicePickerButton", (string?)picker.Attribute(Xaml + "Name"));
        Assert.Contains(toolbar.Ancestors(), element => element.Name == Ui + "Button.ContextFlyout");
        Assert.Equal("{Binding HasSelectedDevice, Converter={StaticResource BooleanVisibility}}",
            (string?)toolbar.Attribute("Visibility"));
        var screenshot = toolbar.Elements(Ui + "Button")
            .Single(button => (string?)button.Attribute("Click") == "SaveScreenshot_Click");
        Assert.Equal("{Binding CanUseSelectedDevice}", (string?)screenshot.Attribute("IsEnabled"));

        var menuItems = ElementNamed("DeviceMoreButton").Descendants(Ui + "MenuFlyoutItem")
            .Where(item => item.Attribute("CommandParameter") is not null).ToArray();
        Assert.Equal(["DeviceDetails_Click", "EnableTcpIp_Click", "Reboot_Click", "Disconnect_Click"],
            menuItems.Select(item => (string?)item.Attribute("Click")));
        foreach (var item in menuItems)
        {
            Assert.Equal("{Binding SelectedDeviceSerial}", (string?)item.Attribute("CommandParameter"));
            Assert.Equal("{Binding CanUseSelectedDevice}", (string?)item.Attribute("IsEnabled"));
        }
        Assert.DoesNotContain(WorkspaceArea("屏幕").Descendants(), element =>
            (string?)element.Attribute("Click") is "EnableTcpIp_Click" or "Reboot_Click" or "Disconnect_Click");
    }

    [Fact]
    public void DeviceMenuCommandsRetainTheirCapturedTargetAcrossConfirmation()
    {
        var code = File.ReadAllText(FixturePath("MainPage.xaml.cs"));
        Assert.Contains("MenuFlyoutItem { CommandParameter: string serial } => serial", code, StringComparison.Ordinal);

        foreach (var (handler, execution) in new[]
                 {
                     ("Disconnect_Click", "ViewModel.DisconnectAsync(serial)"),
                     ("Reboot_Click", "ViewModel.RebootAsync(serial)"),
                     ("EnableTcpIp_Click", "ViewModel.EnableTcpIpAsync(serial, (int)portBox.Value)")
                 })
        {
            var method = MethodCode(handler);
            if (handler == "Disconnect_Click")
            {
                Assert.Contains("await ConfirmDisconnectAsync(serial)", method);
                Assert.Contains("await ConfirmDisconnectAsync(details.Serial)", MethodCode("DeviceDetails_Click"));
                method += MethodCode("ConfirmDisconnectAsync");
            }
            Assert.Contains("GetCommandSerial(sender) is not { } serial", method, StringComparison.Ordinal);
            Assert.Contains("await dialog.ShowAsync()", method, StringComparison.Ordinal);
            Assert.Contains(execution, method, StringComparison.Ordinal);
            Assert.True(method.IndexOf("GetCommandSerial(sender)", StringComparison.Ordinal)
                < method.IndexOf("await dialog.ShowAsync()", StringComparison.Ordinal));
            Assert.True(method.IndexOf(execution, StringComparison.Ordinal)
                > method.IndexOf("await dialog.ShowAsync()", StringComparison.Ordinal));
            Assert.DoesNotContain("ViewModel.SelectedDeviceSerial", method, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DeviceWorkspaceReflowsRailAboveContentAtNarrowWidths()
    {
        var adaptiveWidths = Markup.Descendants(Ui + "AdaptiveTrigger")
            .Select(trigger => (string?)trigger.Attribute("MinWindowWidth"))
            .Where(width => width is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("716", adaptiveWidths);
        Assert.Contains("0", adaptiveWidths);
        Assert.NotNull(ElementNamed("DeviceRail"));
        Assert.NotNull(ElementNamed("PageViews"));
        Assert.Contains(Markup.Descendants(Ui + "Setter"), setter =>
            (string?)setter.Attribute("Target") == "PageViews.(Grid.Row)"
            && (string?)setter.Attribute("Value") == "1");
        foreach (var navigation in new[] { "Navigation", "FooterNavigation" })
            Assert.Contains(Markup.Descendants(Ui + "Setter"), setter =>
                (string?)setter.Attribute("Target") == $"{navigation}.ItemsPanel"
                && (string?)setter.Attribute("Value") == "{StaticResource RailHorizontalPanel}");
    }

    [Fact]
    public void CompactRailKeepsRefreshAccessibleWhenTheDeviceHeaderIsHidden()
    {
        var refresh = ElementNamed("CompactRefreshDevicesButton");
        Assert.Equal("Collapsed", (string?)refresh.Attribute("Visibility"));
        Assert.Equal("Refresh_Click", (string?)refresh.Attribute("Click"));
        Assert.Equal("{Binding IsIdle}", (string?)refresh.Attribute("IsEnabled"));
        Assert.Equal("DeviceConnectionActions", (string?)refresh.Parent?.Attribute(Xaml + "Name"));
        Assert.Equal("DeviceConnectionActions", (string?)ElementNamed("AddDeviceButton").Parent?.Attribute(Xaml + "Name"));
        Assert.DoesNotContain(refresh.Ancestors(), element =>
            (string?)element.Attribute(Xaml + "Name") == "DeviceRailHeader");

        AssertStateSetter("CompactWorkspace", "DeviceRailHeader.Visibility", "Collapsed");
        AssertStateSetter("CompactWorkspace", "CompactRefreshDevicesButton.Visibility", "Visible");
        AssertStateSetter("CompactWorkspace", "DeviceConnectionActions.(Grid.Row)", "0");
        AssertStateSetter("CompactWorkspace", "DeviceConnectionActions.(Grid.Column)", "1");
    }

    [Fact]
    public void HorizontalNavigationCanScrollOnNarrowWindows()
    {
        foreach (var navigation in new[] { "Navigation", "FooterNavigation" })
        {
            AssertStateSetter("CompactWorkspace", $"{navigation}.(ScrollViewer.HorizontalScrollMode)", "Enabled");
            AssertStateSetter("CompactWorkspace", $"{navigation}.(ScrollViewer.VerticalScrollMode)", "Disabled");
        }

    }

    [Fact]
    public void UiTestingHasItsOwnWorkspaceAndNoApplicationManagementTabs()
    {
        Assert.Equal("ui-test", (string?)ElementNamed("UiTestNavigationItem").Attribute("Tag"));
        AssertStateSetter("CompactWorkspace", "UiTestRailIcon.Visibility", "Collapsed");
        var panel = Assert.Single(Markup.Descendants(), element => element.Name.LocalName == "AndroidQaPanel");
        Assert.Equal("UiTestScrollViewer", (string?)panel.Parent?.Attribute(Xaml + "Name"));
        Assert.Equal("Collapsed", (string?)panel.Parent?.Attribute("Visibility"));
        Assert.DoesNotContain(Markup.Descendants(), element =>
            (string?)element.Attribute(Xaml + "Name") is "WorkspaceAppsTabs" or "AppsListTab" or "AppsQaTab");
        Assert.Equal("AppSearch_Changed", (string?)ElementNamed("AppSearchBox").Attribute("TextChanged"));
        Assert.Contains(ElementNamed("AppSearchBox").Ancestors(), ancestor =>
            (string?)ancestor.Attribute(Xaml + "Name") == "AppsScrollViewer");
    }

    [Fact]
    public void WorkspacesProvideResponsivePerformanceMetrics()
    {
        var adaptiveWidths = Markup.Descendants(Ui + "AdaptiveTrigger")
            .Select(trigger => (string?)trigger.Attribute("MinWindowWidth"))
            .Where(width => width is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("1180", adaptiveWidths);
        Assert.Contains("620", adaptiveWidths);
        Assert.Equal((string?)ElementNamed("FilesSendCard").Attribute("Grid.Row"), (string?)ElementNamed("FilesReceiveCard").Attribute("Grid.Row"));
        Assert.Contains(Markup.Descendants(Ui + "Setter"), setter =>
            (string?)setter.Attribute("Target") == "MemoryMetricCard.(Grid.Column)"
            && (string?)setter.Attribute("Value") == "2");
        Assert.Contains(Markup.Descendants(Ui + "Setter"), setter =>
            (string?)setter.Attribute("Target") == "DdrMetricCard.(Grid.Column)"
            && (string?)setter.Attribute("Value") == "3");
    }

    [Fact]
    public void CollapsedMetricTracksDoNotLeaveGridSpacingBehind()
    {
        var grid = ElementNamed("PerformanceGrid");
        Assert.Equal("0", (string?)grid.Attribute("ColumnSpacing"));
        Assert.Equal("0", (string?)grid.Attribute("RowSpacing"));
        foreach (var name in new[] { "CpuMetricCard", "GpuMetricCard", "MemoryMetricCard", "DdrMetricCard" })
        {
            Assert.NotNull(ElementNamed(name).Attribute("Margin"));
            foreach (var state in new[] { "WideMetrics", "NarrowMetrics" })
                Assert.Contains(ElementNamed(state).Descendants(Ui + "Setter"), setter =>
                    (string?)setter.Attribute("Target") == $"{name}.Margin");
        }
    }

    [Fact]
    public void DeviceWorkspacePanelsStretchWithinAvailableWidth()
    {
        foreach (var name in new[] { "DeviceHeader", "StandardWorkspaceContent", "PerformanceArea", "ScreenScrollViewer" })
        {
            Assert.Equal("WorkspaceView", (string?)ElementNamed(name).Parent?.Attribute(Xaml + "Name"));
        }
        Assert.Equal("StandardWorkspaceContent", (string?)ElementNamed("WorkspacePanels").Parent?.Attribute(Xaml + "Name"));
        foreach (var panel in ElementNamed("WorkspacePanels").Elements(Ui + "ScrollViewer"))
        {
            Assert.Equal("Stretch", (string?)panel.Attribute("HorizontalContentAlignment"));
            Assert.Equal("Stretch", (string?)panel.Attribute("HorizontalAlignment"));
            Assert.Equal("Disabled", (string?)panel.Attribute("HorizontalScrollBarVisibility"));
            Assert.Null(panel.Attribute("Width"));
            Assert.Null(panel.Attribute("MaxWidth"));
        }
        var pageCode = File.ReadAllText(FixturePath("MainPage.xaml.cs"));
        Assert.DoesNotContain("scrollViewer.Width =", pageCode, StringComparison.Ordinal);
        Assert.DoesNotContain("UpdateWorkspaceContentWidth", pageCode, StringComparison.Ordinal);
    }

    [Fact]
    public void NoSelectionShowsConnectionGuideInsteadOfDeviceCommands()
    {
        Assert.Equal("{Binding HasSelectedDevice, Converter={StaticResource BooleanVisibility}}",
            (string?)ElementNamed("WorkspacePanels").Attribute("Visibility"));
        Assert.Null(ElementNamed("Navigation").Attribute("Visibility"));
        Assert.Null(ElementNamed("FooterNavigation").Attribute("Visibility"));
        var emptyWorkspace = ElementNamed("EmptyWorkspace");
        Assert.Equal("{Binding HasSelectedDevice, Converter={StaticResource BooleanVisibility}, ConverterParameter=Invert}",
            (string?)emptyWorkspace.Attribute("Visibility"));

        var handlers = emptyWorkspace.Descendants(Ui + "Button")
            .Select(button => (string?)button.Attribute("Click"))
            .ToArray();
        Assert.Contains("OpenAddDevice_Click", handlers);
        Assert.Contains("Refresh_Click", handlers);
        Assert.Contains("OpenDiagnostics_Click", handlers);
        Assert.DoesNotContain("MirrorAction_Click", handlers);
    }

    [Fact]
    public void PerformanceWorkspaceOwnsNumericMetersAndContext()
    {
        var performance = ElementNamed("PerformanceCard");
        var bindings = performance.Descendants()
            .Select(element => (string?)element.Attribute("Text"))
            .Where(text => text is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("{Binding CpuUsageText}", bindings);
        Assert.Contains("{Binding CpuAverageText}", bindings);
        Assert.Contains("{Binding CpuTemperatureText}", bindings);
        Assert.Contains("{Binding GpuUsageText}", bindings);
        Assert.Contains("{Binding GpuAverageText}", bindings);
        Assert.Contains("{Binding GpuTemperatureText}", bindings);
        Assert.Contains("{Binding MemoryUsageText}", bindings);
        Assert.Contains("{Binding MemoryAverageText}", bindings);
        Assert.Contains("{Binding MemoryDetailText}", bindings);
        Assert.Contains("{Binding DdrUsageText}", bindings);
        Assert.Contains("{Binding DdrAverageText}", bindings);
        Assert.Contains("{Binding DdrFrequencyText}", bindings);
        Assert.Contains(performance.Ancestors(), element => (string?)element.Attribute(Xaml + "Name") == "PerformanceArea");
        Assert.DoesNotContain(WorkspaceArea("屏幕").Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "PerformanceCard");
        Assert.Contains("ShouldPollQuickMetrics()", MethodCode("UpdatePerformanceMonitoring"), StringComparison.Ordinal);
        Assert.Contains("ShouldPollQuickMetrics()", MethodCode("PerformanceTimer_Tick"), StringComparison.Ordinal);
        var gate = MethodCode("ShouldPollQuickMetrics");
        Assert.Equal("Grid", ElementNamed("QuickMonitoring").Name.LocalName);
        Assert.Null(performance.Attribute("Style"));
        Assert.Contains("HasSelectedDevice: true", gate, StringComparison.Ordinal);
        Assert.Contains("PerformanceMonitoringEnabled: true", gate, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(_workspaceDialog?.Content, QuickMonitoring)", gate, StringComparison.Ordinal);
        Assert.Contains("IsPerformanceTestRunning: false", gate, StringComparison.Ordinal);
        Assert.Equal("Collapsed", (string?)ElementNamed("PerformanceMetricsPanel").Attribute("Visibility"));
        Assert.Single(Markup.Descendants(Ui + "ToggleSwitch"), element =>
            (string?)element.Attribute("Toggled") == "PerformanceMonitoringToggle_Toggled");
        Assert.Equal(["{Binding CpuUsagePercent}", "{Binding GpuUsagePercent}", "{Binding MemoryUsagePercent}", "{Binding DdrUsagePercent}"],
            performance.Descendants(Ui + "ProgressBar").Select(bar => (string?)bar.Attribute("Value")));
    }

    [Fact]

    public void ViewerOwnsStartStopAndRecordingControls()
    {
        var viewer = ElementNamed("MirrorLaunchCard");
        Assert.Contains(viewer.Descendants(Ui + "Image"), element =>
            (string?)element.Attribute(Xaml + "Name") == "MirrorVideo" &&
            (string?)element.Attribute("Stretch") == "Uniform");
        Assert.Equal("MirrorAction_Click", (string?)ElementNamed("MirrorActionButton").Attribute("Click"));
        Assert.Equal("EmbeddedMirrorStop_Click", (string?)ElementNamed("StopEmbeddedMirror").Attribute("Click"));
        Assert.Equal("EmbeddedMirrorRecord_Click", (string?)ElementNamed("MirrorRecordButton").Attribute("Click"));
        Assert.Equal("MirrorFullscreen_Click", (string?)ElementNamed("MirrorFullscreenButton").Attribute("Click"));
        Assert.All(new[] { "MirrorActionButton", "StopEmbeddedMirror", "MirrorRecordButton", "MirrorFullscreenButton" },
            name => Assert.Contains(ElementNamed(name).Ancestors(), element => (string?)element.Attribute(Xaml + "Name") == "MirrorLaunchCard"));
        Assert.Contains("StartEmbeddedMirror();", MethodCode("MirrorAction_Click"), StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPersistTheSelectedProfileAndRestoreDeselection()
    {
        var selector = ElementNamed("MirrorProfileSelector");
        Assert.Equal(Ui + "ComboBox", selector.Name);
        Assert.Equal("{Binding MirrorProfiles}", (string?)selector.Attribute("ItemsSource"));
        Assert.Equal("Id", (string?)selector.Attribute("SelectedValuePath"));
        Assert.Equal("{Binding SelectedMirrorProfileId, Mode=TwoWay}", (string?)selector.Attribute("SelectedValue"));
        Assert.Equal("MirrorProfileSelector_SelectionChanged", (string?)selector.Attribute("SelectionChanged"));

        var handler = MethodCode("MirrorProfileSelector_SelectionChanged");
        Assert.Contains("sender is not Selector selector", handler, StringComparison.Ordinal);
        Assert.Contains("selector.SelectedValue = ViewModel.SelectedMirrorProfileId;", handler, StringComparison.Ordinal);
        Assert.Contains("await ViewModel.SetMirrorProfileAsync(profileId);", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void MirrorSettingsKeepsRecordingAndSessionActionsAvailable()
    {
        var flyout = ElementNamed("MirrorSettingsButton").Descendants(Ui + "Flyout").Single();
        Assert.Contains(flyout.Descendants(Ui + "TextBox"), textBox =>
            (string?)textBox.Attribute("Text") == "{Binding RecordingPath, Mode=TwoWay}");
        var handlers = flyout.Descendants(Ui + "Button").Select(button => (string?)button.Attribute("Click")).ToArray();
        Assert.Contains("ChooseRecordingPath_Click", handlers);
        Assert.Contains("ClearRecordingPath_Click", handlers);
        Assert.Contains("OpenTasks_Click", handlers);
    }

    [Fact]
    public void ConnectUsesCurrentEditorTextAndRejectsBlankEndpoint()
    {
        Assert.Equal("{Binding Endpoint, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
            (string?)ElementNamed("EndpointBox").Attribute("Text"));

        var submit = MethodCode("WirelessConnection_Submit");
        var viewModelCode = File.ReadAllText(FixturePath("MainViewModel.cs"));
        var blank = submit.IndexOf("string.IsNullOrWhiteSpace(EndpointBox.Text)", StringComparison.Ordinal);
        var read = submit.IndexOf(".Endpoint = EndpointBox.Text?.Trim() ?? string.Empty;", StringComparison.Ordinal);
        var connect = submit.IndexOf(".ConnectAsync()", StringComparison.Ordinal);
        Assert.True(blank >= 0 && blank < read && read < connect);
        Assert.Contains("return;", submit[blank..read]);
        Assert.Contains("if (string.IsNullOrWhiteSpace(endpoint))", viewModelCode, StringComparison.Ordinal);
        Assert.Contains("StatusText = \"请输入设备 IP 地址和端口\";", viewModelCode, StringComparison.Ordinal);
        Assert.Contains("Endpoint = string.Empty;", viewModelCode, StringComparison.Ordinal);
    }

    [Fact]
    public void AddDeviceDialogContainsAddressConnectionAndWirelessPairing()
    {
        var addDeviceButton = ElementNamed("AddDeviceButton");
        Assert.Equal("OpenAddDevice_Click", (string?)addDeviceButton.Attribute("Click"));
        Assert.Equal(["通过地址连接", "使用配对码"], ElementNamed("ConnectionMode").Elements(Xaml + "String").Select(entry => entry.Value));
        Assert.NotNull(ElementNamed("EndpointBox"));
        Assert.NotNull(ElementNamed("PairingCodeBox"));
        Assert.Contains("ShowWorkspaceDialogAsync(WirelessDeviceContent", MethodCode("OpenAddDevice_Click"), StringComparison.Ordinal);
    }

    [Fact]
    public void AppRegistersAndRedirectsToSingleMainInstance()
    {
        var code = File.ReadAllText(FixturePath("App.xaml.cs"));

        Assert.Contains("AppInstance.FindOrRegisterForKey(MainInstanceKey)", code, StringComparison.Ordinal);
        Assert.Contains("RedirectActivationToAsync", code, StringComparison.Ordinal);
        Assert.Contains("ActivateExistingWindow", code, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceStatusWarningInfoBar_IsConfiguredInsideWorkspacePanels()
    {
        var infoBar = ElementNamed("DeviceStatusWarningInfoBar");
        Assert.Equal(Ui + "InfoBar", infoBar.Name);
        Assert.Equal("{Binding HasSelectedDeviceWarning}", (string?)infoBar.Attribute("IsOpen"));
        Assert.Equal("{Binding SelectedDeviceWarningSeverity}", (string?)infoBar.Attribute("Severity"));
        Assert.Equal("{Binding SelectedDeviceWarningTitle}", (string?)infoBar.Attribute("Title"));
        Assert.Equal("{Binding SelectedDeviceWarningMessage}", (string?)infoBar.Attribute("Message"));
        Assert.Equal("WorkspacePanels", (string?)infoBar.Parent?.Attribute(Xaml + "Name"));
    }

    [Fact]
    public void TasksNavigationItem_ContainsActiveTaskCountBadge()
    {
        var tasksItem = ElementNamed("TasksNavigationItem");
        var badge = Assert.Single(tasksItem.Descendants(Ui + "Border"),
            border => (string?)border.Attribute("Visibility") == "{Binding HasActiveTasks, Converter={StaticResource BooleanVisibility}}");
        var text = Assert.Single(badge.Descendants(Ui + "TextBlock"),
            tb => (string?)tb.Attribute("Text") == "{Binding ActiveTaskCountLabel}");
        Assert.NotNull(text);
    }

    [Fact]
    public void MirrorLaunchCard_ConfiguredWithDirectDragDrop()
    {
        var mirrorCard = ElementNamed("MirrorLaunchCard");
        Assert.Equal("True", (string?)mirrorCard.Attribute("AllowDrop"));
        Assert.Equal("ScreenDrop_DragOver", (string?)mirrorCard.Attribute("DragOver"));
        Assert.Equal("ScreenDrop_Drop", (string?)mirrorCard.Attribute("Drop"));
        var handler = MethodCode("ScreenDrop_Drop");
        var firstAwait = handler.IndexOf("await ", StringComparison.Ordinal);
        Assert.True(firstAwait > 0);
        Assert.Contains("targetSerial = model.SelectedDeviceSerial", handler[..firstAwait]);
        Assert.DoesNotContain("SelectedDeviceSerial", handler[firstAwait..]);
        Assert.Contains("RunScreenDropAsync(targetSerial,", handler[firstAwait..]);
    }

    [Fact]

    public void DeviceMenuOwnsLogcatWhileTheViewerOwnsNavigationKeys()
    {
        var viewer = ElementNamed("MirrorLaunchCard");
        Assert.Contains(viewer.Descendants(Ui + "Button"), button => (string?)button.Attribute("Click") == "MirrorBack_Click");
        Assert.Contains(viewer.Descendants(Ui + "Button"), button => (string?)button.Attribute("Click") == "MirrorHome_Click");
        var menu = ElementNamed("DeviceMoreButton");
        Assert.Contains(menu.Descendants(Ui + "MenuFlyoutItem"), item => (string?)item.Attribute("Click") == "ExportLogcat_Click");
        Assert.Contains(menu.Descendants(Ui + "MenuFlyoutItem"), item => (string?)item.Attribute("Click") == "OpenTerminal_Click");
    }

    [Fact]
    public void CommandPalette_OverlayAndToolbarLaunchAreConfigured()
    {
        var toolbar = ElementNamed("DeviceToolbar");
        var quickCmd = Assert.Single(toolbar.Elements(Ui + "Button"), b => (string?)b.Attribute("Click") == "QuickCommand_Click");
        Assert.Null((string?)quickCmd.Attribute("IsEnabled"));

        var overlay = ElementNamed("CommandPaletteOverlay");
        Assert.Equal("Collapsed", (string?)overlay.Attribute("Visibility"));
        Assert.NotNull(ElementNamed("CommandSearchBox"));
        Assert.NotNull(ElementNamed("CommandListView"));

        Assert.DoesNotContain(Markup.Descendants(Ui + "KeyboardAccelerator"),
            acc => (string?)acc.Attribute("Key") == "K" && (string?)acc.Attribute("Modifiers") == "Control");
        var code = File.ReadAllText(FixturePath("MainPage.xaml.cs"));
        Assert.Contains("AddHandler(KeyDownEvent, new KeyEventHandler(MainPage_KeyDown), true)", code);
        Assert.Matches(@"ctrlDown && e\.Key == VirtualKey\.K\)\s*\{\s*ToggleCommandPalette\(\);\s*e\.Handled = true;", code);
    }

    private static XDocument Markup => XDocument.Load(FixturePath("MainPage.xaml"));

    private static XElement ElementNamed(string name) => Markup.Descendants()
        .Single(element => (string?)element.Attribute(Xaml + "Name") == name);

    private static XElement WorkspaceArea(string header) => ElementNamed(header switch
    {
        "屏幕" => "ScreenScrollViewer",
        "文件" => "FilesScrollViewer",
        "应用" => "AppsScrollViewer",
        "终端" => "TerminalScrollViewer",
        _ => throw new ArgumentOutOfRangeException(nameof(header), header, "未知设备工作区。")
    });

    private static string MethodCode(string methodName)
    {
        var code = File.ReadAllText(FixturePath("MainPage.xaml.cs"));
        var declaration = code.IndexOf($" void {methodName}(", StringComparison.Ordinal);
        if (declaration < 0) declaration = code.IndexOf($" Task {methodName}(", StringComparison.Ordinal);
        if (declaration < 0) declaration = code.IndexOf($" bool {methodName}(", StringComparison.Ordinal);
        Assert.True(declaration >= 0, $"未找到方法 {methodName}。");
        var start = code.LastIndexOf('\n', declaration) + 1;
        var end = new[] { "\n    private ", "\n    protected ", "\n    public ", "\n    internal " }
            .Select(prefix => code.IndexOf(prefix, declaration, StringComparison.Ordinal))
            .Where(index => index >= 0)
            .DefaultIfEmpty(code.Length)
            .Min();
        return code[start..end];
    }

    private static void AssertStateSetter(string stateName, string target, string value) =>
        Assert.Contains(ElementNamed(stateName).Descendants(Ui + "Setter"), setter =>
            (string?)setter.Attribute("Target") == target && (string?)setter.Attribute("Value") == value);

    private static string FixturePath(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);
}
