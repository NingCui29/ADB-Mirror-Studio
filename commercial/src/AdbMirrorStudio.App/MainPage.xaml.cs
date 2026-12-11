using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.App.Mirroring;
using AdbMirrorStudio.Application.Updates;
using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Domain.Devices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using Windows.Storage;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;
using System.Diagnostics;
using Windows.System;

namespace AdbMirrorStudio.App;

public sealed partial class MainPage : Page
{
    private readonly DispatcherTimer _autoRefreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _performanceTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private MirrorToolbarHost? _mirrorToolbars;
    private bool _initializingSettings;
    private string _glassTheme = "Glass";
    private bool _shutdown;
    private bool _synchronizingNavigation;
    private bool _railExpanded;
    private string _selectedSection = "screen";
    private FrameworkElement _performanceTabs = null!;
    private StudioDialog? _workspaceDialog;
    public MainViewModel? ViewModel { get; private set; }

    public MainPage()
    {
        InitializeComponent();
        WorkspaceLayoutStates.CurrentStateChanged += (_, _) => UpdateRailLayout();
        UpdateRailLayout();
        _systemEffects.ColorValuesChanged += SystemToneChanged;
        _systemEffects.AdvancedEffectsEnabledChanged += SystemEffectsChanged;
        GlassAmount.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(GlassPointerChanged), true);
        GlassAmount.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(GlassPointerChanged), true);
        GlassAmount.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(GlassPointerEnded), true);
        GlassAmount.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(GlassPointerEnded), true);
        GlassAmount.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(GlassPointerEnded), true);
        GlassAmount.Unloaded += (_, _) => _glassContact = false;
        PerformanceArea.Children.Remove(QuickMonitoring);
        DialogContentParking.Children.Add(QuickMonitoring);
        _performanceTabs = PerformanceWorkspace.TakeViewSwitcher();
        WorkspacePageActions.Children.Add(_performanceTabs);
        WorkspaceDeviceDetails.ContextFlyout = DeviceMoreButton.Flyout;
        PerformanceWorkspace.ViewChanged += () =>
        {
            UpdateWorkspaceContent();
            UpdatePerformanceMonitoring();
        };
        SelectSection("screen");
        _autoRefreshTimer.Tick += AutoRefreshTimer_Tick;
        _performanceTimer.Tick += PerformanceTimer_Tick;
        AddHandler(KeyDownEvent, new KeyEventHandler(MainPage_KeyDown), true);
    }

    private void RailToggle_Click(object sender, RoutedEventArgs e)
    {
        _railExpanded = !_railExpanded;
        UpdateRailLayout();
    }

    private void UpdateRailLayout()
    {
        var workspace = WorkspaceLayoutStates.CurrentState?.Name;
        var compact = workspace == nameof(CompactWorkspace);
        var iconsOnly = !compact && !_railExpanded;
        var labels = iconsOnly ? Visibility.Collapsed : Visibility.Visible;
        var expandedWidth = workspace == nameof(MediumWorkspace) ? 154 : 194;
        WorkspaceRailColumn.Width = new GridLength(compact ? 0 : iconsOnly ? 64 : expandedWidth);
        RailCommands.Orientation = iconsOnly ? Orientation.Vertical : Orientation.Horizontal;
        RailDeviceCount.Visibility = RailDeviceDetails.Visibility = labels;
        RailDeviceIcon.Visibility = iconsOnly ? Visibility.Visible : Visibility.Collapsed;
        RailToggleIcon.Glyph = _railExpanded ? "\uE76B" : "\uE700";
        var action = _railExpanded ? "收起导航栏" : "展开导航栏";
        AutomationProperties.SetName(RailToggleButton, action);
        ToolTipService.SetToolTip(RailToggleButton, action);
        foreach (var item in Navigation.Items.Concat(FooterNavigation.Items).OfType<ListViewItem>())
        {
            if (iconsOnly) item.MinWidth = 0;
            else item.ClearValue(MinWidthProperty);
            item.HorizontalContentAlignment = iconsOnly ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            ToolTipService.SetToolTip(item, iconsOnly ? AutomationProperties.GetName(item) : null);
            if (item.Content is not Panel panel) continue;
            foreach (var label in panel.Children.OfType<TextBlock>()) label.Visibility = labels;
        }
        Grid.SetColumn(ActiveTaskBadge, iconsOnly ? 0 : 2);
        ActiveTaskBadge.Margin = iconsOnly ? new Thickness(10, -14, -10, 0) : new Thickness(8, 0, 0, 0);
        RailTaskLabel.Margin = new Thickness(compact || iconsOnly ? 0 : 8, 0, 0, 0);
    }

    // WinUI cannot await event handlers. Application.UnhandledException is the
    // global barrier for the async void handlers below; periodic sources are guarded
    // locally as well so one failing device operation cannot flood the crash log.
    private void WorkbenchShell_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (WorkspaceTitle is null || TasksHeading is null || SettingsHeading is null) return;
        var titleSize = args.NewSize.Width * 0.032;
        WorkspaceTitle.FontSize = Math.Clamp(titleSize, 24, 28);
        TasksHeading.FontSize = SettingsHeading.FontSize = Math.Clamp(titleSize, 25, 34);
    }

    private void UiTestScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var padding = UiTestScrollViewer.Padding;
        UiTestWorkspace.SetViewport(e.NewSize.Width - padding.Left - padding.Right,
            e.NewSize.Height - padding.Top - padding.Bottom);
    }

    private void Guard(Func<Task> operation)
    {
        _ = RunAsync();

        async Task RunAsync()
        {
            try
            {
                await operation();
            }
            catch (Exception exception)
            {
                if (!_shutdown) CrashLog.Write(exception);
            }
        }
    }

    private void SelectSection(string section)
    {
        if (PageViews is null || ScreenScrollViewer is null) return;
        if (section is not ("screen" or "performance" or "ui-test" or "files" or "apps" or "terminal" or "tasks" or "settings"))
            section = "screen";

        if (_selectedSection != section && ViewModel is { StatusSeverity: InfoBarSeverity.Success } previousPage)
            previousPage.IsStatusOpen = false;

        _selectedSection = section;
        _synchronizingNavigation = true;
        try
        {
            Navigation.SelectedItem = Navigation.Items.OfType<ListViewItem>()
                .FirstOrDefault(item => item.Tag as string == section);
            FooterNavigation.SelectedItem = FooterNavigation.Items.OfType<ListViewItem>()
                .FirstOrDefault(item => item.Tag as string == section);
        }
        finally
        {
            _synchronizingNavigation = false;
        }

        WorkspaceView.Visibility = section is "tasks" or "settings" ? Visibility.Collapsed : Visibility.Visible;
        TasksView.Visibility = section == "tasks" ? Visibility.Visible : Visibility.Collapsed;
        if (section == "tasks" && ViewModel is { } historyModel)
            _ = historyModel.LoadPerformanceReportsAsync();
        SettingsView.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;
        UpdateWorkspaceContent();
        WorkspaceDeviceDetails.Visibility = section == "screen" ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceTransferHistory.Visibility = section == "files" ? Visibility.Visible : Visibility.Collapsed;
        _performanceTabs.Visibility = section == "performance" ? Visibility.Visible : Visibility.Collapsed;
        UiTestScrollViewer.Visibility = section == "ui-test" ? Visibility.Visible : Visibility.Collapsed;
        FilesScrollViewer.Visibility = section == "files" ? Visibility.Visible : Visibility.Collapsed;
        AppsScrollViewer.Visibility = section == "apps" ? Visibility.Visible : Visibility.Collapsed;
        TerminalScrollViewer.Visibility = section == "terminal" ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceTitle.Text = section switch
        {
            "performance" => "性能检测",
            "ui-test" => "界面测试",
            "files" => "文件管理",
            "apps" => "应用管理",
            "terminal" => "终端",
            _ => "屏幕镜像"
        };
        UpdateEmbeddedMirror();
        UpdatePerformanceMonitoring();
        RefreshTaskRows();
        RefreshAppRows();
        if (section == "apps" && ViewModel is { CanUseSelectedDevice: true, InstalledApps.Count: 0 } model)
            Guard(() => model.RefreshInstalledAppsAsync(includeSystemApps: IncludeSystemApps.IsChecked == true));
    }

    private void UpdateWorkspaceContent()
    {
        var hasDevices = ViewModel?.Devices.Count > 0;
        var showMirror = _selectedSection == "screen" && hasDevices;
        var showPerformance = _selectedSection == "performance" && (hasDevices || PerformanceWorkspace.IsShowingReport);
        ScreenScrollViewer.Visibility = showMirror ? Visibility.Visible : Visibility.Collapsed;
        PerformanceArea.Visibility = showPerformance ? Visibility.Visible : Visibility.Collapsed;
        StandardWorkspaceContent.Visibility = showMirror || showPerformance ? Visibility.Collapsed : Visibility.Visible;
        PerformanceWorkspace.SetWorkspaceActive(showPerformance);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not AppServices services) return;
        _initializingSettings = true;
        ViewModel = new MainViewModel(services);
        ViewModel.PropertyChanged += MirrorSelectionChanged;
        ViewModel.PropertyChanged += AppDeviceChanged;
        ViewModel.InstalledApps.CollectionChanged += InstalledApps_Changed;
        ObserveTasks(ViewModel, observe: true);
        DataContext = ViewModel;
        _mirrorToolbars = new MirrorToolbarHost(DispatcherQueue, services.MirrorSessions, RunMirrorToolbarAction);
        try
        {
            await ViewModel.InitializeAsync();
            if (_shutdown) return;
            _glassTheme = ViewModel.FollowGlassSystem ? "GlassSystem" : ViewModel.PreferDarkGlass ? "GlassDark" : "Glass";
            GlassAmount.Value = ViewModel.GlassTransparency;
            PreviewGlassAmount();
            GlassAmount.ValueChanged += GlassAmount_Changed;
            ApplyTheme(ViewModel.Theme, updateSelector: true);
            UpdateEmbeddedMirror();
            AutoRefreshToggle.IsChecked = ViewModel.AutoRefresh;
            MirrorAudioToggle.IsChecked = ViewModel.MirrorAudioEnabled;
            PerformanceMonitoringToggle.IsOn = ViewModel.PerformanceMonitoringEnabled;
            if (!ViewModel.FirstRunCompleted) await ShowFirstRunDialogAsync();
            if (!_shutdown)
            {
                _autoRefreshTimer.Start();
                UpdatePerformanceMonitoring();
            }
        }
        catch (Exception exception)
        {
            if (_shutdown) return;
            CrashLog.Write(exception);
            var root = XamlRoot;
            if (_shutdown || root is null) return;
            await new StudioDialog
            {
                XamlRoot = root,
                Title = "初始化失败",
                Content = new ScrollViewer
                {
                    MaxHeight = 300,
                    Content = new TextBlock { Text = exception.Message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
                },
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Close
            }.ShowAsync();
        }
        finally
        {
            _initializingSettings = false;
        }
    }

    internal async Task ShutdownAsync()
    {
        if (_shutdown) return;
        SetMirrorFullscreen(false);
        ReleaseMirrorInput();
        MirrorVideo.Source = null;
        _shutdown = true;
        if (XamlRoot is { } root) StudioDialog.Dismiss(root);
        HideCommandPalette();
        DeviceMoreButton.Flyout?.Hide();
        DevicePickerButton.ContextFlyout?.Hide();
        MirrorSettingsButton.Flyout?.Hide();
        GlassAmount.ValueChanged -= GlassAmount_Changed;
        if (_glassFramePending) Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= RenderGlassAmount;
        _glassSaveTimer?.Stop();
        if (ViewModel is { } settingsModel) await settingsModel.SetGlassTransparencyAsync(GlassPercent);
        _systemEffects.ColorValuesChanged -= SystemToneChanged;
        _systemEffects.AdvancedEffectsEnabledChanged -= SystemEffectsChanged;
        IsEnabled = false;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= AutoRefreshTimer_Tick;
        _performanceTimer.Stop();
        _performanceTimer.Tick -= PerformanceTimer_Tick;
        _mirrorToolbars?.Dispose();
        if (ViewModel is { } model)
        {
            model.PropertyChanged -= MirrorSelectionChanged;
            model.PropertyChanged -= AppDeviceChanged;
            model.InstalledApps.CollectionChanged -= InstalledApps_Changed;
            ObserveTasks(model, observe: false);
            try
            {
                await Task.WhenAll(_embeddedMirrors.Values.Select(mirror => mirror.StopAsync()));
                await model.StopPerformanceTestAsync("应用关闭 · 提前结束");
            }
            finally
            {
                foreach (var session in _embeddedMirrors.Values)
                {
                    session.Changed -= EmbeddedMirrorChanged;
                    session.RecordingFinished -= EmbeddedRecordingFinished;
                }
                _embeddedMirrors.Clear();
                _shownMirror = null;
                model.Dispose();
            }
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.RefreshAsync();
    }

    private async void DevicePicker_Click(object sender, RoutedEventArgs args)
    {
        DeviceSearchBox.Text = string.Empty;
        FilterDevicePicker();
        await ShowWorkspaceDialogAsync(DevicePickerContent, "切换设备", dialog =>
        {
            dialog.Opened += (_, _) => DeviceSearchBox.Focus(FocusState.Programmatic);
        });
    }

    private void StudioFlyout_Opening(object sender, object args)
    {
        if (Microsoft.UI.Xaml.Application.Current is not App { MainWindow: { } window }) return;
        if (sender is MenuFlyout menu)
            menu.MenuFlyoutPresenterStyle = StudioPopupMaterial.PresenterStyle(typeof(MenuFlyoutPresenter), window);
        else if (sender is Flyout flyout)
            flyout.FlyoutPresenterStyle = StudioPopupMaterial.PresenterStyle(typeof(FlyoutPresenter), window);
    }

    private void DeviceSearch_Changed(object sender, TextChangedEventArgs args) => FilterDevicePicker();

    private void FilterDevicePicker()
    {
        if (DeviceList is null || DeviceSearchEmpty is null || ViewModel is not { } model) return;
        var queries = DeviceSearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = model.Devices.Where(device => queries.All(query =>
            $"{device.DisplayName} {device.Serial} {device.ConnectionLabel} {device.StateLabel}".Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(device => device.IsOnline).ToArray();
        var tiles = matches.Select(device => new DevicePickerTile(device, device.Serial == model.SelectedDeviceSerial)).ToArray();
        static void ShowGroup(StackPanel group, TextBlock title, ListView list, string label, DevicePickerTile[] items)
        {
            list.ItemsSource = items;
            group.Visibility = items.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            title.Text = $"{label} · {items.Length}";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, label + "设备");
        }

        ShowGroup(DeviceListGroup, OnlineGroupTitle, DeviceList, "在线",
            tiles.Where(tile => tile.Device.IsOnline).ToArray());
        ShowGroup(UnauthorizedListGroup, UnauthorizedGroupTitle, UnauthorizedList, "未授权",
            tiles.Where(tile => tile.Device.State == DeviceState.Unauthorized).ToArray());
        var unavailable = tiles.Where(tile => !tile.Device.IsOnline && tile.Device.State != DeviceState.Unauthorized).ToArray();
        ShowGroup(OfflineListGroup, OfflineGroupTitle, OfflineList,
            string.Join(" / ", unavailable.Select(tile => tile.Device.StateLabel).Distinct()), unavailable);
        DeviceSearchEmpty.Text = model.Devices.Count == 0 ? MainViewModel.NoDeviceConnected : "没有匹配的设备";
        DeviceSearchEmpty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var counts = matches.GroupBy(device => device.StateLabel).Select(group => $"{group.Count()} 台{group.Key}");
        DeviceSearchSummary.Text = queries.Length == 0
            ? string.Join(" · ", counts.Prepend($"{model.Devices.Count} 台设备"))
            : $"匹配 {matches.Length} / {model.Devices.Count} 台设备";
    }

    private void PickerPanel_Loaded(object sender, RoutedEventArgs args) => FitPickerColumns((ItemsWrapGrid)sender);

    private void PickerPanel_SizeChanged(object sender, SizeChangedEventArgs args) => FitPickerColumns((ItemsWrapGrid)sender);

    private static void FitPickerColumns(ItemsWrapGrid panel)
    {
        if (panel.ActualWidth <= 0) return;
        int columns = panel.XamlRoot?.Size.Width <= 535 ? 1 : 2;
        panel.MaximumRowsOrColumns = columns;
        panel.ItemWidth = Math.Floor(panel.ActualWidth / columns);
    }

    public sealed record DevicePickerTile(DeviceCardViewModel Device, bool IsCurrent)
    {
        public string DisplayName => Device.DisplayName;
        public string ModelLabel => Device.Model == "—" ? "未知设备" : Device.Model;
        public string Serial => Device.Serial;
        public string StateLabel => Device.StateLabel;
        public string ConnectionLabel => Device.ConnectionLabel;
        public object StateIndicatorBrush => Device.StateIndicatorBrush;
    }

    private void DevicePicker_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (ViewModel is null || args.ClickedItem is not DevicePickerTile { Device: var device }) return;
        if (ViewModel.Devices.Any(current => current.Serial == device.Serial)) ViewModel.SelectedDeviceSerial = device.Serial;
        _workspaceDialog?.Hide();
    }

    private void ShowFileSend_Click(object sender, RoutedEventArgs args) => ShowFileTransferDirection(true);

    private void ShowFileReceive_Click(object sender, RoutedEventArgs args) => ShowFileTransferDirection(false);

    private void ShowFileTransferDirection(bool send)
    {
        FilesSendCard.Visibility = send ? Visibility.Visible : Visibility.Collapsed;
        FilesReceiveCard.Visibility = send ? Visibility.Collapsed : Visibility.Visible;
        SendFileTab.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[send ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];
        ReceiveFileTab.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[send ? "StudioSegmentStyle" : "StudioSelectedSegmentStyle"];
        FileQueueActions.Visibility = SendDirectoryBox.Visibility = send ? Visibility.Visible : Visibility.Collapsed;
        TransferPathLabel.Text = send ? "设备目标目录" : "设备文件或目录的绝对路径";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(BrowseDevicePath, send ? "浏览设备目标目录" : "浏览设备文件或目录");
        ReceivePathBox.Visibility = send ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BrowseDevicePath_Click(object sender, RoutedEventArgs args)
    {
        if (_shutdown || XamlRoot is not { } root || StudioDialog.IsActive(root) ||
            ViewModel is not { IsSelectedDeviceOnline: true, SelectedDeviceSerial: { } serial } model) return;
        bool receive = ReceivePathBox.Visibility == Visibility.Visible;
        var picker = new DevicePathPicker(model, serial, receive);
        var path = await picker.PickAsync(root, receive ? model.RemoteFilePath : model.RemoteSendDirectory);
        if (_shutdown || path is null || !model.IsSelectedDeviceOnline || model.SelectedDeviceSerial != serial ||
            receive != (ReceivePathBox.Visibility == Visibility.Visible)) return;
        if (receive) model.RemoteFilePath = path;
        else model.RemoteSendDirectory = path;
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ClearRememberedEndpointsAsync();
    }

    private void MirrorAction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSection != "screen") SelectSection("screen");
        StartEmbeddedMirror();
    }

    private async void StandaloneMirror_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedDeviceSerial: { } serial, CanUseSelectedDevice: true } model) return;
        if (model.Sessions.Any(session => session.DeviceSerial == serial)) await model.StopMirrorAsync(serial);
        else await model.StartMirrorAsync(serial);
    }

    private void PairingCodeBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is PasswordBox passwordBox)
        {
            ViewModel.PairingCode = passwordBox.Password;
        }
    }

    private bool DeviceTargetReady(string? serial)
    {
        if (_shutdown || ViewModel is not { } model) return false;
        if (serial is not null && model.SelectedDeviceSerial == serial && model.CanUseSelectedDevice) return true;
        model.SetStatus("设备已切换、离线或忙碌，操作已取消。", InfoBarSeverity.Warning);
        return false;
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.IsBusy || GetCommandSerial(sender) is not { } serial) return;
        await ConfirmDisconnectAsync(serial);
    }

    private async Task ConfirmDisconnectAsync(string serial)
    {
        if (_shutdown || ViewModel is null || ViewModel.IsBusy) return;
        var device = ViewModel.Devices.FirstOrDefault(item => item.Serial == serial);
        var reason = device switch
        {
            null => "设备已移除，请刷新设备列表。",
            { StateLabel: "未授权" } => "请先解锁设备并允许 USB 调试。",
            { IsOnline: false } => "设备已离线，请重新连接。",
            { IsWireless: false } => "拔下 USB 数据线即可断开设备。",
            _ => ViewModel.DisconnectBlockReason(serial)
        };
        if (reason is not null)
        {
            await new StudioDialog { XamlRoot = XamlRoot, Title = "无法断开连接",
                Content = reason, CloseButtonText = "关闭" }.ShowAsync();
            return;
        }
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "确认断开设备",
            Content = $"断开 {ViewModel.GetDeviceLabel(serial)} 的无线连接？当前镜像和传输可能中断。",
            PrimaryButtonText = "断开连接",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
            await ViewModel.DisconnectAsync(serial);
    }

    private async void Reboot_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.IsBusy || GetCommandSerial(sender) is not { } serial) return;
        var target = ViewModel.GetDeviceLabel(serial);
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "确认重启设备",
            Content = $"设备 {target} 将立即重新启动，当前镜像和传输会中断。",
            PrimaryButtonText = "重启",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && DeviceTargetReady(serial)) await ViewModel.RebootAsync(serial);
    }

    private async void EnableTcpIp_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.IsBusy || GetCommandSerial(sender) is not { } serial) return;
        var portBox = new NumberBox
        {
            Header = $"{ViewModel.GetDeviceLabel(serial)} · 监听端口",
            Value = 5555,
            Minimum = 1,
            Maximum = 65535,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
        };
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "启用 ADB TCP/IP",
            Content = portBox,
            PrimaryButtonText = "启用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (portBox.Value is >= 1 and <= 65535 && portBox.Value == Math.Truncate(portBox.Value)) return;
            args.Cancel = true;
            portBox.Header = "请输入 1 到 65535 之间的整数端口";
            portBox.Focus(FocusState.Programmatic);
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && DeviceTargetReady(serial) && !double.IsNaN(portBox.Value))
        {
            await ViewModel.EnableTcpIpAsync(serial, (int)portBox.Value);
        }
    }

    private async Task ToggleStandaloneRecordingAsync(MirrorSessionCardViewModel session)
    {
        if (ViewModel is null || ViewModel.IsBusy) return;
        if (session.IsRecording)
        {
            await ViewModel.ToggleMirrorRecordingAsync(session.DeviceSerial);
            return;
        }

        var target = session.Session;
        var file = await PickRecordingFileAsync();
        if (file is not null && !_shutdown && ViewModel.CanUseMirrorSession(target) &&
            session.Session.Id == target.Id && !session.IsRecording)
            await ViewModel.ToggleMirrorRecordingAsync(target.DeviceSerial, file.Path);
    }

    private async void ArrangeWindows_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not FrameworkElement { Tag: string tag }) return;
        var layout = tag switch
        {
            "horizontal" => AdbMirrorStudio.Domain.Mirroring.MirrorWindowLayout.Horizontal,
            "vertical" => AdbMirrorStudio.Domain.Mirroring.MirrorWindowLayout.Vertical,
            _ => AdbMirrorStudio.Domain.Mirroring.MirrorWindowLayout.Grid
        };
        await ViewModel.ArrangeMirrorWindowsAsync(layout);
    }

    private static string? GetCommandSerial(object sender) => sender switch
    {
        Button { CommandParameter: string serial } => serial,
        MenuFlyoutItem { CommandParameter: string serial } => serial,
        FrameworkElement { Tag: string serial } => serial,
        _ => null
    };

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.RunDiagnosticsAsync();
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_synchronizingNavigation || PageViews is null || sender is not ListView list) return;
        if (list.SelectedItem is not ListViewItem { Tag: string section })
        {
            SelectSection(_selectedSection);
            return;
        }
        SelectSection(section);
    }

    private void OpenDevices_Click(object sender, RoutedEventArgs e)
    {
        SelectSection("screen");
        RefreshDevicesButton?.Focus(FocusState.Programmatic);
    }

    private async void OpenAddDevice_Click(object sender, RoutedEventArgs e)
    {
        WirelessConnectionStatus.Text = string.Empty;
        await ShowWorkspaceDialogAsync(WirelessDeviceContent, "添加无线设备", dialog =>
        {
            dialog.PrimaryButtonText = ConnectionMode.SelectedIndex == 1 ? "配对并连接" : "连接";
            dialog.Opened += (_, _) => EndpointBox.Focus(FocusState.Programmatic);
            dialog.PrimaryButtonClick += WirelessConnection_Submit;
            dialog.Closed += (_, _) => PairingCodeBox.Password = string.Empty;
        });
    }

    private async Task ShowWorkspaceDialogAsync(FrameworkElement content, string title, Action<StudioDialog> configure,
        UIElement? returnFocus = null)
    {
        if (_workspaceDialog is not null || XamlRoot is null || _shutdown) return;
        var previousFocus = returnFocus ?? FocusManager.GetFocusedElement(XamlRoot) as UIElement;
        DialogContentParking.Children.Remove(content);
        content.DataContext = ViewModel;
        var dialog = new StudioDialog { XamlRoot = XamlRoot, Title = title, Content = content, CloseButtonText = "关闭" };
        _workspaceDialog = dialog;
        try
        {
            configure(dialog);
            await dialog.ShowAsync();
        }
        finally
        {
            dialog.Content = null;
            DialogContentParking.Children.Add(content);
            _workspaceDialog = null;
            if (!_shutdown && (previousFocus is null || previousFocus.XamlRoot != XamlRoot ||
                !previousFocus.Focus(FocusState.Programmatic)))
                DevicePickerButton.Focus(FocusState.Programmatic);
        }
    }

    private void ConnectionMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DirectConnectionFields is null || PairConnectionFields is null) return;
        bool pair = ConnectionMode.SelectedIndex == 1;
        EndpointBox.Header = pair ? "连接地址（无线调试页面）" : "设备地址";
        PairConnectionFields.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
        WirelessConnectionStatus.Text = string.Empty;
        if (_workspaceDialog is { } dialog) dialog.PrimaryButtonText = pair ? "配对并连接" : "连接";
    }

    private async void WirelessConnection_Submit(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            bool pair = ConnectionMode.SelectedIndex == 1;
            args.Cancel = true;
            if (ViewModel is not { } model || model.IsBusy) return;
            if (string.IsNullOrWhiteSpace(EndpointBox.Text) || pair && string.IsNullOrWhiteSpace(PairEndpointBox.Text))
            {
                bool missingAddress = string.IsNullOrWhiteSpace(EndpointBox.Text);
                WirelessConnectionStatus.Text = missingAddress ? "请填写连接地址和端口。" : "请填写配对地址和端口。";
                (missingAddress ? EndpointBox : PairEndpointBox).Focus(FocusState.Programmatic);
                return;
            }
            if (pair && (PairingCodeBox.Password.Length != 6 || !PairingCodeBox.Password.All(char.IsAsciiDigit)))
            {
                WirelessConnectionStatus.Text = "请输入设备显示的 6 位数字配对码。";
                PairingCodeBox.Focus(FocusState.Programmatic);
                return;
            }
            ConnectionMode.IsEnabled = EndpointBox.IsEnabled = PairEndpointBox.IsEnabled = PairingCodeBox.IsEnabled = false;
            model.Endpoint = EndpointBox.Text?.Trim() ?? string.Empty;
            if (pair)
            {
                model.PairEndpoint = PairEndpointBox.Text?.Trim() ?? string.Empty;
                WirelessConnectionStatus.Text = "正在配对…";
                bool paired = await model.PairAsync();
                PairingCodeBox.Password = string.Empty;
                if (!paired || _shutdown)
                {
                    WirelessConnectionStatus.Text = model.StatusText;
                    return;
                }
                // Pairing is complete. A connection retry must not reuse the one-time code.
                ConnectionMode.SelectedIndex = 0;
            }
            WirelessConnectionStatus.Text = pair ? "配对成功，正在连接…" : "正在连接…";
            args.Cancel = !await model.ConnectAsync();
            WirelessConnectionStatus.Text = (pair && args.Cancel ? "已配对。 " : "") + model.StatusText;
        }
        finally
        {
            ConnectionMode.IsEnabled = EndpointBox.IsEnabled = PairEndpointBox.IsEnabled = PairingCodeBox.IsEnabled = true;
            deferral.Complete();
        }
    }

    private void OpenTasks_Click(object sender, RoutedEventArgs e)
    {
        MirrorSettingsButton.Flyout?.Hide();
        _workspaceDialog?.Hide();
        SelectSection("tasks");
        TasksNavigationItem.Focus(FocusState.Programmatic);
    }

    private void OpenTerminal_Click(object sender, RoutedEventArgs e)
    {
        SelectSection("terminal");
        TerminalNavigationItem.Focus(FocusState.Programmatic);
    }

    private async void OpenDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        SelectSection("settings");
        SettingsView.UpdateLayout();
        DiagnosticsCard.StartBringIntoView();
        SettingsNavigationItem.Focus(FocusState.Programmatic);
        if (ViewModel is not null && ViewModel.Diagnostics.Count == 0)
        {
            await ViewModel.RunDiagnosticsAsync();
        }
    }

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel is null || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            var files = await picker.PickMultipleFilesAsync();
            if (_shutdown || files.Count == 0) return;
            ViewModel.AppendTransferFiles(files.Select(file => file.Path));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法选择发送文件：{error.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ChooseAndInstallApk_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel is not { CanUseSelectedDevice: true, SelectedDeviceSerial: { } serial } model
                || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads
            };
            picker.FileTypeFilter.Add(".apk");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            var file = await picker.PickSingleFileAsync();
            if (file is null || _shutdown || model.SelectedDeviceSerial != serial) return;
            var confirm = new StudioDialog
            {
                XamlRoot = XamlRoot, Title = "安装 APK",
                Content = $"将在 {model.GetDeviceLabel(serial)} 上安装 {file.Name}。",
                PrimaryButtonText = "安装", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || _shutdown ||
                model.SelectedDeviceSerial != serial || !model.CanUseSelectedDevice) return;
            model.ApkFilePath = file.Path;
            await model.InstallApkAsync(serial);
            if (!_shutdown && model.SelectedDeviceSerial == serial && model.StatusSeverity == InfoBarSeverity.Success)
                await model.RefreshInstalledAppsAsync(includeSystemApps: IncludeSystemApps.IsChecked == true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法选择或安装 APK：{error.Message}", InfoBarSeverity.Error);
        }
    }

    private async void PushFile_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.PushFileAsync(ViewModel.SelectedDeviceSerial);
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e) => ViewModel?.CancelTransfer();

    private async void DeviceDetails_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        // The busy state can disable the invoking button while ADB reads the device.
        var returnFocus = sender as Button ?? DevicePickerButton;
        var serial = GetCommandSerial(sender) ?? ViewModel.SelectedDeviceSerial;
        var details = await ViewModel.GetDeviceDetailsAsync(serial);
        if (details is null || _shutdown || details.Serial != ViewModel.SelectedDeviceSerial) return;

        var battery = details.BatteryLevel is null
            ? details.BatteryStatus
            : $"{details.BatteryLevel}%（{details.BatteryStatus}）";
        var device = ViewModel.Devices.FirstOrDefault(item => item.Serial == details.Serial);
        if (device is null) return;
        var lines = new (string Label, string Value)[]
        {
            ("设备", ViewModel.GetDeviceLabel(details.Serial)),
            ("Android", $"{details.AndroidVersion}（API {details.ApiLevel}）"),
            ("连接方式", device.ConnectionLabel),
            ("序列号", details.Serial),
            ("状态", device.StateLabel),
            ("分辨率", details.Resolution),
            ("电池", battery),
            ("存储", details.StorageSummary)
        };
        DeviceDetailsRows.ItemsSource = lines.Select(item => new DeviceDetailLine(item.Label, item.Value)).ToArray();
        bool wireless = device.IsWireless;
        UsbDisconnectHint.Visibility = wireless ? Visibility.Collapsed : Visibility.Visible;
        bool disconnect = false;
        await ShowWorkspaceDialogAsync(DeviceDetailsContent, "设备详情", dialog =>
        {
            dialog.DefaultButton = ContentDialogButton.Close;
            if (!wireless || !device.IsOnline) return;
            dialog.PrimaryButtonText = "断开连接";
            dialog.PrimaryButtonClick += (_, _) => disconnect = true;
        }, returnFocus);
        if (disconnect) await ConfirmDisconnectAsync(details.Serial);
    }

    private sealed record DeviceDetailLine(string Label, string Value);

    private async void RefreshApps_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.RefreshInstalledAppsAsync(includeSystemApps: IncludeSystemApps.IsChecked == true);
    }

    private async void AppAction_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanUseSelectedDevice: true } || sender is not FrameworkElement { Tag: string action } control) return;
        var serial = ViewModel.SelectedDeviceSerial;
        var packageName = control.DataContext is InstalledAppViewModel row ? row.PackageName : GetCommandSerial(control);
        if (string.IsNullOrWhiteSpace(packageName)) return;
        if (action == "uninstall")
        {
            var target = ViewModel.GetDeviceLabel(serial);
            var dialog = new StudioDialog
            {
                XamlRoot = XamlRoot,
                Title = "确认卸载应用",
                Content = $"将从设备 {target} 卸载 {packageName} 并删除其应用数据。",
                PrimaryButtonText = "卸载",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        if (!_shutdown && ViewModel.SelectedDeviceSerial == serial && ViewModel.CanUseSelectedDevice) await ViewModel.RunAppActionAsync(action, serial, packageName);
    }

    private async void UninstallPackage_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var packageName = ViewModel.PackageNameInput.Trim();
        var serial = ViewModel.SelectedDeviceSerial;
        if (string.IsNullOrWhiteSpace(packageName) || string.IsNullOrWhiteSpace(serial))
        {
            await ViewModel.UninstallPackageByNameAsync(serial, packageName);
            return;
        }

        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "确认按包名卸载",
            Content = $"将从设备 {ViewModel.GetDeviceLabel(serial)} 卸载 {packageName}，并删除该应用的设备数据。",
            PrimaryButtonText = "卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown && ViewModel.SelectedDeviceSerial == serial && ViewModel.CanUseSelectedDevice)
        {
            await ViewModel.UninstallPackageByNameAsync(serial, packageName);
        }
    }

    private async void RunShellCommand_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.IsBusy) return;
        var serial = ViewModel.SelectedDeviceSerial;
        var command = ViewModel.ShellCommand.Trim();
        if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(command))
        {
            await ViewModel.RunDeviceShellCommandAsync(serial, command);
            return;
        }
        if (!ViewModel.TryValidateDeviceShellCommand(command)) return;

        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "确认执行 ADB Shell",
            Content = $"目标设备：{ViewModel.GetDeviceLabel(serial)}\n\n命令：{command}\n\n设备端 sh 将解释此命令，可能修改或删除设备数据。",
            PrimaryButtonText = "执行",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && DeviceTargetReady(serial))
        {
            await ViewModel.RunDeviceShellCommandAsync(serial, command);
        }
    }

    private void CancelShellCommand_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.CancelDeviceShellCommand();

    private void ClearShellOutput_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.ClearShellOutput();

    private void ShellCommandBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down)
            || IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu)) return;

        if (ViewModel?.BrowseShellCommandHistory(e.Key == VirtualKey.Up) != true) return;
        ShellCommandBox.Select(ShellCommandBox.Text.Length, 0);
        e.Handled = true;

        static bool IsKeyDown(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
    }

    private void ShellCommandOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not { } model || sender is not ComboBox selector) return;
        var item = selector.SelectedItem;
        if (item is not (ShellPreset or string)) return;
        selector.SelectedIndex = -1;
        if (item is ShellPreset preset) Guard(() => model.SelectShellPresetAsync(preset));
        else model.ShellCommand = (string)item;
        ShellCommandBox.Focus(FocusState.Programmatic);
        ShellCommandBox.Select(ShellCommandBox.Text.Length, 0);
    }

    private async void ClearShellHistory_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) await ViewModel.ClearShellCommandHistoryAsync(sender is MenuFlyoutItem { Tag: "all" });
    }

    private void CopyStatus_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || string.IsNullOrWhiteSpace(ViewModel.StatusText)) return;
        var data = new DataPackage();
        data.SetText(ViewModel.StatusText);
        Clipboard.SetContent(data);
        Clipboard.Flush();
    }

    private async void SaveScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
        var serial = model.SelectedDeviceSerial;
        var file = await PickScreenshotPathAsync(WindowNative.GetWindowHandle(app.MainWindow));
        if (file is not null && DeviceTargetReady(serial)) await model.CaptureScreenshotAsync(serial, file.Path);
    }

    private void RunMirrorToolbarAction(MirrorSession session, nint toolbarWindow, int? keyCode) => Guard(async () =>
    {
        if (_shutdown || ViewModel is not { } model) return;
        if (keyCode is { } key)
        {
            await model.SendMirrorKeyAsync(session, key);
        }
        else if (model.CanUseMirrorSession(session))
        {
            var file = await PickScreenshotPathAsync(toolbarWindow);
            if (file is not null && !_shutdown) await model.CaptureMirrorScreenshotAsync(session, file.Path);
        }
    });

    private async Task<StorageFile?> PickScreenshotPathAsync(nint ownerWindow)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = $"android-screen-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("PNG 图片", [".png"]);
            InitializeWithWindow.Initialize(picker, ownerWindow);
            return await picker.PickSaveFileAsync();
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法选择截图位置：{error.Message}", InfoBarSeverity.Error);
            return null;
        }
    }

    private async void ExportLogcat_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel is null || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
            var serial = ViewModel.SelectedDeviceSerial;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"android-logcat-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("文本日志", [".txt"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            var file = await picker.PickSaveFileAsync();
            if (file is not null && DeviceTargetReady(serial))
            {
                await ViewModel.ExportLogcatAsync(serial, file.Path);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法导出日志：{error.Message}", InfoBarSeverity.Error);
        }
    }

    private async void PullRemoteFile_Click(object sender, RoutedEventArgs e)
    {
        if (_choosingDownloadDirectory || ViewModel is not { CanPullRemoteFile: true, SelectedDeviceSerial: { } serial } model ||
            Microsoft.UI.Xaml.Application.Current is not App { MainWindow: { } window }) return;

        var remotePath = model.RemoteFilePath;
        _choosingDownloadDirectory = true;
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            var folder = await picker.PickSingleFolderAsync();
            if (_shutdown || folder is null) return;
            model.LocalDownloadDirectory = folder.Path;
            await model.PullRemoteFileAsync(serial, remotePath);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_shutdown) model.SetStatus($"无法选择保存目录：{error.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _choosingDownloadDirectory = false;
        }
    }

    private bool _choosingDownloadDirectory;

    private void ClearTransferFiles_Click(object sender, RoutedEventArgs e) => ViewModel?.ClearTransferFiles();

    private void RemoveTransferFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransferItemViewModel item }) ViewModel?.RemoveTransferFile(item);
    }

    private void FileDrop_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "添加到传输队列";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void FileDrop_Drop(object sender, DragEventArgs e)
    {
        if (ViewModel is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        ViewModel.AppendTransferFiles(items.OfType<StorageFile>().Select(file => file.Path));
    }

    private void ScreenDrop_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "直接安装 APK 或发送文件到设备";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void ScreenDrop_Drop(object sender, DragEventArgs e)
    {
        var model = ViewModel;
        if (_shutdown || model is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        // Resolving a drop can yield while the user selects another device.
        var targetSerial = model.SelectedDeviceSerial;
        string[] paths;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            paths = items.OfType<StorageFile>().Select(file => file.Path).ToArray();
        }
        catch (Exception exception)
        {
            if (!_shutdown) model.SetStatus($"读取拖入文件失败：{exception.Message}", InfoBarSeverity.Error);
            return;
        }
        if (_shutdown) return;
        if (paths.Length == 0)
        {
            model.SetStatus("请拖入 APK 或普通文件。", InfoBarSeverity.Warning);
            return;
        }

        await model.RunScreenDropAsync(targetSerial, paths);
    }

    private async void MirrorProfileSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializingSettings || ViewModel is null || sender is not Selector selector) return;
        if (selector.SelectedValue is not string profileId)
        {
            selector.SelectedValue = ViewModel.SelectedMirrorProfileId;
            return;
        }
        if (ViewModel.SavedMirrorProfileId != profileId)
            await ViewModel.SetMirrorProfileAsync(profileId);
    }

    private async void ChooseRecordingPath_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedDeviceSerial: { } serial } model) return;
        try
        {
            var file = await PickRecordingFileAsync();
            if (file is not null && DeviceTargetReady(serial)) model.RecordingPath = file.Path;
        }
        catch (Exception error)
        {
            if (!_shutdown) model.SetStatus($"无法选择录制文件：{error.Message}", InfoBarSeverity.Error);
        }
    }

    private async Task<StorageFile?> PickRecordingFileAsync()
    {
        try
        {
            if (Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return null;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
                SuggestedFileName = $"adb-mirror-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("Matroska 视频", [".mkv"]);
            picker.FileTypeChoices.Add("MP4 视频", [".mp4"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            return await picker.PickSaveFileAsync();
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法选择录制文件：{error.Message}", InfoBarSeverity.Error);
            return null;
        }
    }

    private void ClearRecordingPath_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null) ViewModel.RecordingPath = string.Empty;
    }

    private void OpenRecordingDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
    }

    private async void AutoRefreshToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingSettings || ViewModel is null || sender is not CheckBox toggle) return;
        await ViewModel.SetAutoRefreshAsync(toggle.IsChecked == true);
    }

    private async void MirrorAudioToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingSettings || ViewModel is not { } model) return;
        await model.SetMirrorAudioEnabledAsync(MirrorAudioToggle.IsChecked == true);
    }

    private void AutoRefreshTimer_Tick(object? sender, object e)
    {
        if (!_shutdown && ViewModel is { AutoRefresh: true, IsBusy: false })
            Guard(() => ViewModel.RefreshAsync(silent: true));
    }

    private void PerformanceTimer_Tick(object? sender, object e)
    {
        if (ShouldPollQuickMetrics()) Guard(() => ViewModel!.RefreshPerformanceAsync());
    }

    private async void PerformanceMonitoringToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_shutdown || _initializingSettings || ViewModel is null || sender is not ToggleSwitch toggle) return;
        var save = ViewModel.SetPerformanceMonitoringAsync(toggle.IsOn);
        UpdatePerformanceMonitoring();
        await save;
    }

    private bool ShouldPollQuickMetrics() =>
        !_shutdown && !_initializingSettings && _selectedSection == "performance"
        && !PerformanceWorkspace.IsShowingReport && ReferenceEquals(_workspaceDialog?.Content, QuickMonitoring)
        && ViewModel is { HasSelectedDevice: true, PerformanceMonitoringEnabled: true, IsPerformanceTestRunning: false };

    private void UpdatePerformanceMonitoring()
    {
        if (PerformanceMetricsPanel is null || QuickMonitoring is null) return;
        bool showLive = !PerformanceWorkspace.IsShowingReport;
        QuickMetricsAction.Visibility = showLive ? Visibility.Visible : Visibility.Collapsed;
        QuickMonitoring.Visibility = showLive ? Visibility.Visible : Visibility.Collapsed;
        var enabled = !_shutdown && ViewModel is { PerformanceMonitoringEnabled: true };
        PerformanceMetricsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        PerformanceDisabledHint.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (ShouldPollQuickMetrics())
        {
            if (_performanceTimer.IsEnabled) return;
            _performanceTimer.Start();
            Guard(() => ViewModel!.RefreshPerformanceAsync());
        }
        else
        {
            _performanceTimer.Stop();
        }
    }

    private async void ShowPerformanceMonitoring_Click(object sender, RoutedEventArgs args)
    {
        if (_workspaceDialog is not null || PerformanceWorkspace.IsShowingReport) return;
        try
        {
            await ShowWorkspaceDialogAsync(QuickMonitoring, "即时设备指标", dialog =>
            {
                dialog.DefaultButton = ContentDialogButton.Close;
                dialog.Opened += (_, _) => UpdatePerformanceMonitoring();
            }, PerformanceWorkspace.LiveViewButton);
        }
        finally
        {
            UpdatePerformanceMonitoring();
        }
    }

    private async Task ShowFirstRunDialogAsync()
    {
        if (ViewModel is null) return;
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "开始前请确认以下事项：",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = "• 本应用通过 ADB 控制你主动授权的 Android 设备。\n• 首次连接必须在手机上确认 USB 调试授权。\n• 文件传输、APK 安装、重启和关闭屏幕只会在你点击相应操作后执行。\n• 设置和崩溃日志仅保存在本机，不会自动上传。",
            TextWrapping = TextWrapping.Wrap
        });
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = "欢迎使用 Mirror Studio",
            Content = content,
            PrimaryButtonText = "同意并开始",
            CloseButtonText = "退出",
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        if (_shutdown) return;
        if (result != ContentDialogResult.Primary)
        {
            (Microsoft.UI.Xaml.Application.Current as App)?.MainWindow?.Close();
            return;
        }
        await ViewModel.CompleteFirstRunAsync();
        if (!_shutdown) DevicePickerButton.Focus(FocusState.Programmatic);
    }

    private void OpenDataDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        Directory.CreateDirectory(ViewModel.DataDirectory);
        Process.Start(new ProcessStartInfo(ViewModel.DataDirectory) { UseShellExecute = true });
    }

    private string? _verifiedUpdatePath;
    private bool _useFullUpdate;

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.IsUpdateDownloading) return;
        _verifiedUpdatePath = null;
        _useFullUpdate = false;
        UpdateAction.Content = "下载更新";
        UpdateAction.IsEnabled = false;
        FullUpdateAction.IsEnabled = false;
        CheckUpdateAction.IsEnabled = false;
        try { await ViewModel.CheckForUpdatesAsync(); }
        finally
        {
            UpdateAction.IsEnabled = true;
            FullUpdateAction.IsEnabled = true;
            CheckUpdateAction.IsEnabled = true;
        }
    }

    private async void DownloadAndInstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || !ViewModel.CanDownloadAndInstallUpdate) return;
        var update = ViewModel.AvailableUpdate;
        if (update is null) return;
        if (_verifiedUpdatePath is null)
        {
            await DownloadUpdateAsync(update);
            return;
        }

        var installerPath = _verifiedUpdatePath;
        var result = await new StudioDialog
        {
            XamlRoot = XamlRoot,
            Title = $"安装 {update.LatestVersion}",
            Content = "安装包已通过大小和 SHA256 校验。确认后将启动安装程序并退出 Mirror Studio。Windows 可能显示“未知发布者”。",
            PrimaryButtonText = "确认安装",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Close
        }.ShowAsync();
        if (result != ContentDialogResult.Primary || _shutdown || installerPath != _verifiedUpdatePath) return;
        CheckUpdateAction.IsEnabled = UpdateAction.IsEnabled = FullUpdateAction.IsEnabled = false;
        try
        {
            using var verifiedInstaller = await ViewModel.AcquireVerifiedInstallerAsync(update, installerPath);
            if (_shutdown || installerPath != _verifiedUpdatePath || !ReferenceEquals(update, ViewModel.AvailableUpdate)) return;
            using var installer = Process.Start(new ProcessStartInfo(installerPath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(installerPath)
            });
            if (installer is null) throw new InvalidOperationException("Windows 未能启动安装程序。");
            if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: not null } app)
            {
                await app.ShutdownAsync();
            }
        }
        catch (Exception exception)
        {
            if (_shutdown) return;
            _verifiedUpdatePath = null;
            UpdateAction.Content = "重新下载";
            CrashLog.Write(exception);
            await new StudioDialog
            {
                XamlRoot = XamlRoot,
                Title = "无法启动安装程序",
                Content = new ScrollViewer
                {
                    MaxHeight = 300,
                    Content = new TextBlock { Text = exception.Message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
                },
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Close
            }.ShowAsync();
        }
        finally
        {
            if (!_shutdown)
            {
                CheckUpdateAction.IsEnabled = UpdateAction.IsEnabled = FullUpdateAction.IsEnabled = true;
                if (_verifiedUpdatePath is null && _selectedSection == "settings")
                    UpdateAction.Focus(FocusState.Programmatic);
            }
        }
    }

    private async void DownloadFullUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { CanDownloadFullUpdate: true, AvailableUpdate: { } update })
        {
            _useFullUpdate = true;
            await DownloadUpdateAsync(update);
        }
    }

    private async Task DownloadUpdateAsync(AppUpdateInfo update)
    {
        CheckUpdateAction.IsEnabled = false;
        try
        {
            _verifiedUpdatePath = await ViewModel!.DownloadAndVerifyUpdateAsync(update, _useFullUpdate);
            if (_shutdown) return;
            UpdateAction.Content = _verifiedUpdatePath is null ? "继续下载" : "立即安装";
        }
        finally { CheckUpdateAction.IsEnabled = true; }
    }

    private void CancelUpdateDownload_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.CancelUpdateDownload();

    private async void ThemeOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializingSettings || ViewModel is null || sender is not RadioButton { Tag: string theme }) return;
        if (theme == "Glass") theme = _glassTheme;
        ApplyTheme(theme, updateSelector: false);
        await ViewModel.SetThemeAsync(theme);
    }

    private async void GlassTone_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: string theme }) return;
        ApplyTheme(theme, updateSelector: false);
        await ViewModel.SetThemeAsync(theme);
    }

    private readonly Windows.UI.ViewManagement.UISettings _systemEffects = new();

    private void SystemToneChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_shutdown && ViewModel?.Theme == "GlassSystem") ApplyTheme("GlassSystem", false);
        });

    private void SystemEffectsChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_shutdown) UpdateGlassNotice();
        });

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _glassSaveTimer;

    private bool _glassContact;

    private void GlassPointerChanged(object sender, PointerRoutedEventArgs args)
    {
        _glassContact = args.Pointer.IsInContact;
    }

    private void GlassPointerEnded(object sender, PointerRoutedEventArgs args) => _glassContact = false;

    private int GlassPercent => (int)Math.Round(GlassAmount.Value, MidpointRounding.AwayFromZero);
    private bool _glassFramePending;

    private void RenderGlassAmount(object? sender, object args)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= RenderGlassAmount;
        _glassFramePending = false;
        PreviewGlassAmount();
    }

    private void PreviewGlassAmount()
    {
        int value = GlassPercent;
        GlassAmountLabel.Text = $"{value}%";
        if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: { } window })
        {
            bool changedEndpoint = window.ReduceGlassTransparency != (value == 0);
            window.PreviewTransparency(value);
            if (changedEndpoint) UpdateGlassNotice();
        }
    }

    private void GlassAmount_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (!_glassFramePending)
        {
            _glassFramePending = true;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += RenderGlassAmount;
        }
        if (ReferenceEquals(sender, GlassAmount) && Math.Round(args.OldValue, MidpointRounding.AwayFromZero) == GlassPercent) return;
        if (_glassSaveTimer is null)
        {
            _glassSaveTimer = DispatcherQueue.CreateTimer();
            _glassSaveTimer.IsRepeating = false;
            _glassSaveTimer.Interval = TimeSpan.FromMilliseconds(300);
            _glassSaveTimer.Tick += async (_, _) =>
            {
                if (_shutdown || ViewModel is not { } model) return;
                if (_glassContact)
                {
                    _glassSaveTimer.Start();
                    return;
                }
                await model.SetGlassTransparencyAsync(GlassPercent);
            };
        }
        _glassSaveTimer.Stop();
        _glassSaveTimer.Start();
    }

    private void UpdateGlassNotice()
    {
        if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: { } window })
            window.SetSystemEffectsEnabled(_systemEffects.AdvancedEffectsEnabled);
        string message = GlassPercent == 0 ? string.Empty
            : !Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()
                ? "当前系统不支持窗后模糊，已使用实色背景。"
            : !_systemEffects.AdvancedEffectsEnabled
                ? "系统已停用透明效果，当前使用实色背景。可在 Windows 设置 › 辅助功能 › 视觉效果中检查透明效果。"
                : string.Empty;
        OpenTransparencySettings.Visibility = message.Length > 0 && !_systemEffects.AdvancedEffectsEnabled
            ? Visibility.Visible : Visibility.Collapsed;
        GlassFallbackNotice.Text = message;
        GlassFallbackNotice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyTheme(string theme, bool updateSelector)
    {
        bool system = theme == "GlassSystem";
        if (system)
        {
            var color = _systemEffects.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            theme = color.R * 299 + color.G * 587 + color.B * 114 < 128000 ? "GlassDark" : "Glass";
        }
        bool glass = theme is "Glass" or "GlassDark";
        bool darkGlass = theme == "GlassDark";
        if (glass) _glassTheme = system ? "GlassSystem" : theme;
        bool reduceTransparency = GlassPercent == 0;
        if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: not null } app)
        {
            app.MainWindow.ApplyTheme(theme, reduceTransparency);
        }
        else
        {
            RequestedTheme = theme switch
            {
                "Light" => ElementTheme.Light,
                "Dark" or "GlassDark" => ElementTheme.Dark,
                _ => ElementTheme.Light
            };
        }

        if (updateSelector)
        {
            var option = theme switch
            {
                "Glass" or "GlassDark" => GlassThemeOption,
                "Dark" => DarkThemeOption,
                _ => WarmThemeOption
            };
            option.IsChecked = true;
        }
        CommandPaletteOverlay.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            glass
                ? Microsoft.UI.ColorHelper.FromArgb(52, darkGlass ? (byte)23 : (byte)246,
                    darkGlass ? (byte)24 : (byte)243, darkGlass ? (byte)26 : (byte)237)
                : Microsoft.UI.ColorHelper.FromArgb(127, 0, 0, 0));
        UpdateGlassNotice();
        GlassAmountSetting.Visibility = GlassToneSetting.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        if (glass)
        {
            var resources = Microsoft.UI.Xaml.Application.Current.Resources;
            GlassSystemTone.Style = (Style)resources[system ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];
            GlassLightTone.Style = (Style)resources[system || darkGlass ? "StudioSegmentStyle" : "StudioSelectedSegmentStyle"];
            GlassDarkTone.Style = (Style)resources[!system && darkGlass ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];
            var sheet = new Microsoft.UI.Xaml.Media.SolidColorBrush(darkGlass
                ? Microsoft.UI.ColorHelper.FromArgb(16, 194, 229, 251)
                : Microsoft.UI.ColorHelper.FromArgb(36, 246, 252, 255));
            var controls = new Microsoft.UI.Xaml.Media.SolidColorBrush(darkGlass
                ? Microsoft.UI.ColorHelper.FromArgb(24, 218, 238, 250)
                : Microsoft.UI.ColorHelper.FromArgb(21, 32, 52, 68));
            DevicePickerButton.Background = sheet;
            MirrorLaunchCard.Background = sheet;
            SettingsSheet.Background = sheet;
            FileTransferSheet.Background = sheet;
            TaskSheet.Background = sheet;
            AppsListSheet.Background = sheet;
            TerminalSheet.Background = sheet;
            UiTestWorkspace.SetGlassSurface(sheet);
            PerformanceWorkspace.SetGlassSurface(sheet);
            GlassThemeOption.Background = WarmThemeOption.Background = DarkThemeOption.Background = controls;
            if (_mirrorFullscreen && Microsoft.UI.Xaml.Application.Current is App { MainWindow: { } main })
                ApplyFullscreenMaterial(main);
            else
                MirrorViewerToolbar.Background = sheet;
        }
        else
        {
            DevicePickerButton.ClearValue(Button.BackgroundProperty);
            MirrorLaunchCard.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Microsoft.UI.ColorHelper.FromArgb(255, 17, 19, 22));
            SettingsSheet.ClearValue(Border.BackgroundProperty);
            FileTransferSheet.ClearValue(Border.BackgroundProperty);
            TaskSheet.ClearValue(Border.BackgroundProperty);
            AppsListSheet.ClearValue(Border.BackgroundProperty);
            TerminalSheet.ClearValue(Border.BackgroundProperty);
            UiTestWorkspace.SetGlassSurface(null);
            PerformanceWorkspace.SetGlassSurface(null);
            GlassThemeOption.ClearValue(RadioButton.BackgroundProperty);
            WarmThemeOption.ClearValue(RadioButton.BackgroundProperty);
            DarkThemeOption.ClearValue(RadioButton.BackgroundProperty);
            MirrorViewerToolbar.ClearValue(Grid.BackgroundProperty);
        }
    }

    private void QuickCommand_Click(object sender, RoutedEventArgs e) =>
        ShowCommandPalette();

    private void MainPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (_mirrorFullscreen && e.Key == VirtualKey.Escape && !e.Handled && !e.KeyStatus.WasKeyDown
            && CommandPaletteOverlay.Visibility != Visibility.Visible)
        {
            SetMirrorFullscreen(false);
            e.Handled = true;
        }
        else if (ctrlDown && e.Key == VirtualKey.K)
        {
            ToggleCommandPalette();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && CommandPaletteOverlay.Visibility == Visibility.Visible)
        {
            HideCommandPalette();
            e.Handled = true;
        }
    }

    private void ToggleCommandPalette()
    {
        if (CommandPaletteOverlay.Visibility == Visibility.Visible)
            HideCommandPalette();
        else
            ShowCommandPalette();
    }

    private string? _paletteDevice;
    private UIElement? _paletteReturnFocus;

    private void ClosePalette_Click(object sender, RoutedEventArgs args) => HideCommandPalette();

    private void ShowCommandPalette()
    {
        if (_shutdown || _initializingSettings || _workspaceDialog is not null || XamlRoot is null || StudioDialog.IsActive(XamlRoot)) return;
        _paletteReturnFocus = FocusManager.GetFocusedElement(XamlRoot) as UIElement;
        DevicePickerButton.ContextFlyout?.Hide();
        _paletteDevice = ViewModel?.SelectedDeviceSerial;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        CommandSearchBox.Text = string.Empty;
        FilterCommands(string.Empty);
        CommandSearchBox.Focus(FocusState.Programmatic);
    }

    private void HideCommandPalette()
    {
        if (CommandPaletteOverlay.Visibility != Visibility.Visible) return;
        CommandPaletteOverlay.Visibility = Visibility.Collapsed;
        var target = _paletteReturnFocus;
        _paletteReturnFocus = null;
        if (!_shutdown && (target is null || target.XamlRoot != XamlRoot || !target.Focus(FocusState.Programmatic)))
        {
            UIElement fallback = !_mirrorFullscreen ? DevicePickerButton
                : MirrorInput.IsTabStop ? MirrorInput : MirrorFullscreenButton;
            fallback.Focus(FocusState.Programmatic);
        }
    }

    private void CommandPaletteOverlay_Tapped(object sender, TappedRoutedEventArgs e) =>
        HideCommandPalette();

    private void CommandPaletteCard_Tapped(object sender, TappedRoutedEventArgs e) =>
        e.Handled = true;

    private void CommandSearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        FilterCommands(CommandSearchBox.Text);

    private void CommandSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            HideCommandPalette();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter)
        {
            if (CommandListView.SelectedItem is CommandPaletteItem selected)
            {
                ExecuteCommand(selected);
            }
            else if (CommandListView.Items.Count > 0 && CommandListView.Items[0] is CommandPaletteItem first)
            {
                ExecuteCommand(first);
            }
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Down)
        {
            if (CommandListView.SelectedIndex < CommandListView.Items.Count - 1)
            {
                CommandListView.SelectedIndex++;
                CommandListView.ScrollIntoView(CommandListView.SelectedItem);
            }
            else if (CommandListView.SelectedIndex < 0 && CommandListView.Items.Count > 0)
            {
                CommandListView.SelectedIndex = 0;
                CommandListView.ScrollIntoView(CommandListView.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Up)
        {
            if (CommandListView.SelectedIndex > 0)
            {
                CommandListView.SelectedIndex--;
                CommandListView.ScrollIntoView(CommandListView.SelectedItem);
            }
            e.Handled = true;
        }
    }

    private void CommandListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CommandPaletteItem item)
        {
            ExecuteCommand(item);
        }
    }

    private readonly List<CommandPaletteItem> _allCommands =
    [
        new() { Id = "screenshot", Title = "捕获屏幕截图", Subtitle = "截取当前设备屏幕并保存为图片文件", Glyph = "\uE722", Shortcut = "工具栏" },
        new() { Id = "mirror", Title = "启动 / 停止屏幕镜像", Subtitle = "在 Studio 中控制当前设备画面", Glyph = "\uE7F4" },
        new() { Id = "back", Title = "发送返回按键 (Back)", Subtitle = "模拟 Android 物理返回键 (KeyCode 4)", Glyph = "\uE72B", Shortcut = "伴随栏" },
        new() { Id = "home", Title = "发送主屏按键 (Home)", Subtitle = "返回 Android 设备主屏幕 (KeyCode 3)", Glyph = "\uE80F", Shortcut = "伴随栏" },
        new() { Id = "recents", Title = "发送多任务按键 (Recents)", Subtitle = "打开最近运行应用列表 (KeyCode 187)", Glyph = "\uE7C4", Shortcut = "伴随栏" },
        new() { Id = "power", Title = "电源键 / 息屏唤醒", Subtitle = "熄灭或唤醒设备屏幕 (KeyCode 26)", Glyph = "\uE7E8", Shortcut = "伴随栏" },
        new() { Id = "vol_up", Title = "增加音量 (Volume+)", Subtitle = "调高设备媒体音量 (KeyCode 24)", Glyph = "\uE767" },
        new() { Id = "vol_down", Title = "减少音量 (Volume-)", Subtitle = "降低设备媒体音量 (KeyCode 25)", Glyph = "\uE74F" },
        new() { Id = "refresh", Title = "刷新设备列表", Subtitle = "重新扫描 USB 与网络 ADB 连接", Glyph = "\uE72C" },
        new() { Id = "export_logcat", Title = "导出 Logcat 日志", Subtitle = "抓取当前设备运行日志快照", Glyph = "\uE8A5" },
        new() { Id = "tasks", Title = "打开任务中心", Subtitle = "查看后台传输队列与录屏会话", Glyph = "\uE9D9" },
        new() { Id = "settings", Title = "打开设置与诊断", Subtitle = "系统健康检查、更新与外观配置", Glyph = "\uE713" },
        new() { Id = "terminal", Title = "打开终端命令行", Subtitle = "向当前设备发送交互式 Shell 指令", Glyph = "\uE756" },
        new() { Id = "files", Title = "打开文件管理", Subtitle = "在电脑与设备间互传文件", Glyph = "\uE8B7" },
        new() { Id = "performance", Title = "打开性能检测", Subtitle = "采集设备指标并生成报告", Glyph = "\uE9D9" },
        new() { Id = "apps", Title = "打开应用管理", Subtitle = "安装 APK 或管理已安装应用", Glyph = "\uE74C" }
    ];

    private void FilterCommands(string query)
    {
        var trimmed = query.Trim();
        var filtered = string.IsNullOrEmpty(trimmed)
            ? _allCommands
            : _allCommands.Where(cmd =>
                cmd.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                cmd.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                cmd.Id.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

        CommandListView.ItemsSource = filtered;
        CommandEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CommandListView.Visibility = filtered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (filtered.Count > 0)
        {
            CommandListView.SelectedIndex = 0;
            CommandListView.ScrollIntoView(filtered[0]);
        }
    }

    private async void ExecuteCommand(CommandPaletteItem item)
    {
        HideCommandPalette();
        if (item.Id is "screenshot" or "mirror" or "back" or "home" or "recents" or "power" or "vol_up" or "vol_down" or "export_logcat")
        {
            if (!DeviceTargetReady(_paletteDevice)) return;
        }
        switch (item.Id)
        {
            case "screenshot":
                SaveScreenshot_Click(this, new RoutedEventArgs());
                break;
            case "mirror":
                if (ViewModel?.SelectedDeviceSerial is not { } serial) break;
                SelectSection("screen");
                if (_embeddedMirrors.TryGetValue(serial, out var mirror) && !mirror.Ended)
                    await mirror.StopAsync();
                else StartEmbeddedMirror();
                break;
            case "back":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(4);
                break;
            case "home":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(3);
                break;
            case "recents":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(187);
                break;
            case "power":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(26);
                break;
            case "vol_up":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(24);
                break;
            case "vol_down":
                if (ViewModel is not null) await ViewModel.SendDeviceKeyAsync(25);
                break;
            case "refresh":
                Refresh_Click(this, new RoutedEventArgs());
                break;
            case "export_logcat":
                ExportLogcat_Click(this, new RoutedEventArgs());
                break;
            case "tasks":
                SelectSection("tasks");
                TasksNavigationItem.Focus(FocusState.Programmatic);
                break;
            case "settings":
                SelectSection("settings");
                SettingsNavigationItem.Focus(FocusState.Programmatic);
                break;
            case "terminal":
                SelectSection("terminal");
                TerminalNavigationItem.Focus(FocusState.Programmatic);
                break;
            case "files":
                SelectSection("files");
                FilesNavigationItem.Focus(FocusState.Programmatic);
                break;
            case "performance":
                SelectSection("performance");
                PerformanceNavigationItem.Focus(FocusState.Programmatic);
                break;
            case "apps":
                SelectSection("apps");
                AppsNavigationItem.Focus(FocusState.Programmatic);
                break;
        }
    }
}

public sealed class CommandPaletteItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Glyph { get; init; }
    public string? Shortcut { get; init; }
    public bool HasShortcut => !string.IsNullOrEmpty(Shortcut);
}
