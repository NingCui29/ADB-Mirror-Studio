using System.Collections.Specialized;
using System.ComponentModel;
using AdbMirrorStudio.App.Mirroring;
using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.Application.Devices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdbMirrorStudio.App;

public sealed partial class MainPage
{
    private readonly HashSet<INotifyPropertyChanged> _observedTasks = [];
    private bool _taskRefreshQueued;
    private int _taskFilter;

    private void ObserveTasks(MainViewModel model, bool observe)
    {
        INotifyCollectionChanged[] collections = [model.Sessions, model.ScreenDropBatches, model.TransferQueue, model.Recordings];
        foreach (var collection in collections)
        {
            if (observe) collection.CollectionChanged += TasksChanged;
            else collection.CollectionChanged -= TasksChanged;
        }
        if (!observe)
        {
            foreach (var item in _observedTasks) item.PropertyChanged -= TaskChanged;
            _observedTasks.Clear();
        }
    }

    private void TaskColumns_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid grid) return;
        bool compact = args.NewSize.Width <= 560;
        var columns = grid.ColumnDefinitions;
        columns[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        columns[2].Width = new GridLength(compact ? 86 : 107);
        columns[3].Width = new GridLength(compact ? 68 : 82);
        grid.ColumnSpacing = compact ? 6 : 12;
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetColumn(child) == 1)
                child.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            if (Grid.GetColumn(child) == 0 && child is StackPanel summary)
                foreach (var label in summary.Children.OfType<TextBlock>().Where(text => text.Tag as string == "InlineDevice"))
                    label.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void TaskFilter_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string value } || !int.TryParse(value, out _taskFilter)) return;
        var tabs = new[] { AllTasksTab, ActiveTasksTab, CompletedTasksTab };
        for (int index = 0; index < tabs.Length; index++)
        {
            tabs[index].Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                index == _taskFilter ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];
        }
        RefreshTaskRows();
    }
    private void TaskChanged(object? sender, PropertyChangedEventArgs args) => ScheduleTaskRefresh();
    private void TasksChanged(object? sender, NotifyCollectionChangedEventArgs args) => ScheduleTaskRefresh();

    private void ScheduleTaskRefresh()
    {
        if (_taskRefreshQueued || _shutdown || _selectedSection != "tasks") return;
        _taskRefreshQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _taskRefreshQueued = false;
            RefreshTaskRows();
        });
    }

    private void RefreshTaskRows()
    {
        if (_shutdown || _selectedSection != "tasks" || TaskRows is null || ViewModel is not { } model) return;
        var observed = model.ScreenDropBatches.Cast<INotifyPropertyChanged>()
            .Concat(model.TransferQueue).Concat(model.Recordings).ToHashSet();
        foreach (var item in _observedTasks.Except(observed).ToArray())
        {
            item.PropertyChanged -= TaskChanged;
            _observedTasks.Remove(item);
        }
        foreach (var item in observed.Where(_observedTasks.Add)) item.PropertyChanged += TaskChanged;

        var rows = new List<StudioTaskRow>();
        foreach (var mirror in _embeddedMirrors.Values.Where(item => !item.Ended))
            rows.Add(new StudioTaskRow(mirror.IsRecording ? "镜像与录屏" : "屏幕镜像",
                mirror.Ready ? $"{mirror.Size.Width} × {mirror.Size.Height}" : "内嵌画面", model.GetDeviceLabel(mirror.Serial),
                mirror.IsRecording ? "录像中" : mirror.Ready ? "镜像中" : "正在连接", true, mirror));
        rows.AddRange(model.Sessions.Select(item => new StudioTaskRow("独立镜像窗口", item.PerformanceLabel, item.DeviceDisplayName, item.StateLabel, true, item)));
        rows.AddRange(model.ScreenDropBatches.Select(item => new StudioTaskRow("镜像页拖放", $"{item.Items.Count} 项", item.DeviceLabel,
            item.Status, item.IsActive, item, item.EndedAt)));
        IEnumerable<DeviceDownloadTask> downloads = model.DownloadHistory;
        if (model.LatestDownload is { } latest) downloads = downloads.Append(latest);
        foreach (var download in downloads)
            rows.Add(new StudioTaskRow("从设备获取", download.RemotePath, model.GetDeviceLabel(download.Serial),
                download.Status, download.Active, download, download.EndedAt));
        if (model.IsPerformanceTestRunning && model.PerformanceTestDeviceSerial is { } testSerial)
            rows.Add(new StudioTaskRow("性能检测", $"检测时长 {PerformanceMetrics.DurationLabel(model.PerformanceTestDuration)}",
                model.GetDeviceLabel(testSerial), model.PerformanceTestStatus, true, model));
        if (model.IsUpdateDownloading)
            rows.Add(new StudioTaskRow("下载更新", model.UpdateStatusText, "Mirror Studio", "下载中", true, TaskDestination.Update));
        if (model.IsShellCommandRunning && model.ShellTargetSerial is { } shellSerial)
            rows.Add(new StudioTaskRow("ADB Shell", "运行设备命令", model.GetDeviceLabel(shellSerial), "执行中", true, TaskDestination.Shell));
        foreach (var report in model.PerformanceReports)
            rows.Add(new StudioTaskRow("性能检测报告", report.Target.Scenario, model.GetDeviceLabel(report.Target.Serial),
                "已完成", false, report, report.EndedAt));
        rows.AddRange(model.TransferQueue.Where(item => item.TargetSerial is not null).Concat(model.TransferHistory).Select(item => new StudioTaskRow(item.FileName, $"发送到设备 · {item.SizeLabel}", model.GetDeviceLabel(item.TargetSerial),
            item.Status, item.IsActive, item, item.EndedAt)));
        // A live recording belongs to its mirror row, not a second active task.
        rows.AddRange(model.Recordings.Where(item => item.Status is not ("录制中" or "准备中" or "正在结束"))
            .Select(item => new StudioTaskRow(item.FileName, "录像", model.GetDeviceLabel(item.DeviceSerial),
                item.Status, false, item, item.EndedAt)));

        int filter = _taskFilter;
        var visible = rows.Where(row => filter == 0 || row.Active == (filter == 1))
            .OrderByDescending(row => row.Active).ThenByDescending(row => row.EndedAt).ToArray();
        TaskRows.ItemsSource = visible;
        TaskCount.Text = $"{visible.Length} 项任务";
        TaskEmpty.Text = filter == 0 ? "暂无任务" : filter == 1 ? "暂无进行中的任务" : "暂无已完成的任务";
        TaskEmpty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void TaskRow_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is StudioTaskRow { Active: false } row) await ShowTaskDetailsAsync(row);
    }

    private async void TaskDetails_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: StudioTaskRow row }) await ShowTaskDetailsAsync(row);
    }

    private enum TaskDestination { Update, Shell }

    private async Task ShowTaskDetailsAsync(StudioTaskRow row)
    {
        if (ViewModel is not { } model || XamlRoot is null) return;
        if (row.Source is EmbeddedMirrorPlayback mirror)
        {
            model.SelectedDeviceSerial = mirror.Serial;
            SelectSection("screen");
            return;
        }
        if (row.Source is DevicePerformanceReport report)
        {
            SelectSection("performance");
            PerformanceWorkspace.ShowTaskReport(report.Id);
            return;
        }
        if (row.Source is TaskDestination destination)
        {
            if (destination == TaskDestination.Update) SelectSection("settings");
            else if (model.ShellTargetSerial is { } target)
            {
                if (model.SelectedDeviceSerial != target) model.SelectedDeviceSerial = target;
                SelectSection("terminal");
            }
            return;
        }
        if (row.Source is MainViewModel)
        {
            SelectSection("performance");
            PerformanceWorkspace.ShowLive();
            return;
        }
        var description = new StackPanel { Spacing = 8 };
        description.Children.Add(new TextBlock { Text = row.Detail, TextWrapping = TextWrapping.Wrap });
        description.Children.Add(new TextBlock { Text = row.Status, TextWrapping = TextWrapping.Wrap });
        var dialog = new StudioDialog
        {
            XamlRoot = XamlRoot, Title = row.Name, CloseButtonText = "关闭", DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer { Content = description, MaxHeight = 360 }
        };
        switch (row.Source)
        {
            case MirrorSessionCardViewModel session:
                description.Children.Add(new TextBlock { Text = session.PerformanceLabel, TextWrapping = TextWrapping.Wrap });
                description.Children.Add(new TextBlock { Text = session.RecordingLabel, TextWrapping = TextWrapping.Wrap });
                dialog.PrimaryButtonText = "停止镜像";
                dialog.SecondaryButtonText = session.RecordingButtonText;
                var sessionId = session.Session.Id;
                var mirrorResult = await dialog.ShowAsync();
                if (!_shutdown && model.Sessions.Any(current => current.Session.Id == sessionId) && session.Session.Id == sessionId)
                {
                    if (mirrorResult == ContentDialogResult.Primary) await model.StopMirrorAsync(session.DeviceSerial);
                    if (mirrorResult == ContentDialogResult.Secondary) await ToggleStandaloneRecordingAsync(session);
                }
                break;
            case ScreenDropBatchViewModel batch:
                foreach (var item in batch.Items)
                    description.Children.Add(new TextBlock { Text = $"{item.FileName} · {item.ActionLabel} · {item.Status}", TextWrapping = TextWrapping.Wrap });
                var targetSerial = model.SelectedDeviceSerial;
                var runBatch = batch.CanRun;
                dialog.PrimaryButtonText = runBatch ? (string.IsNullOrEmpty(targetSerial) ? string.Empty : $"在 {model.GetDeviceLabel(targetSerial)} 执行") : batch.CanCancel ? "取消批次" : string.Empty;
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
                {
                    if (runBatch)
                    {
                        if (batch.CanRun && targetSerial == model.SelectedDeviceSerial && !string.IsNullOrEmpty(targetSerial))
                            await model.RunPendingScreenDropAsync(batch, targetSerial);
                    }
                    else if (batch.CanCancel) model.CancelScreenDrop(batch);
                }
                break;
            case RecordingItemViewModel recording:
                description.Children.Add(new TextBlock { Text = recording.Path, TextWrapping = TextWrapping.Wrap });
                dialog.PrimaryButtonText = "打开目录";
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
                    OpenRecordingDirectory(recording.Path);
                break;
            case TransferItemViewModel transfer:
                description.Children.Add(new TextBlock { Text = transfer.Path, TextWrapping = TextWrapping.Wrap });
                var operation = model.ActiveTransferIdentity;
                if (operation is not null && transfer.IsActive && model.TransferQueue.Contains(transfer))
                    dialog.PrimaryButtonText = "取消整批发送";
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown && transfer.IsActive
                    && operation is not null && ReferenceEquals(operation, model.ActiveTransferIdentity)
                    && model.TransferQueue.Contains(transfer)) model.CancelTransfer();
                break;
            case DeviceDownloadTask download:
                description.Children.Add(new TextBlock { Text = $"保存到 {download.DirectoryPath}", TextWrapping = TextWrapping.Wrap });
                if (download.Error is { } error)
                    description.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap });
                if (download.Active) dialog.PrimaryButtonText = "取消获取";
                else if (download.Status is "失败" or "已取消") dialog.PrimaryButtonText = "在原设备重试";
                else if (!string.IsNullOrWhiteSpace(download.Destination)) dialog.PrimaryButtonText = "打开目录";
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
                {
                    if (download.Active)
                    {
                        if (ReferenceEquals(model.LatestDownload, download)) model.CancelTransfer();
                    }
                    else if (download.Destination is { } folder)
                    {
                        try
                        {
                            if (await Windows.System.Launcher.LaunchFolderPathAsync(folder)) break;
                        }
                        catch (Exception errorOpeningFolder)
                        {
                            System.Diagnostics.Debug.WriteLine(errorOpeningFolder);
                        }
                        if (!_shutdown) model.SetStatus("无法打开保存目录，请检查目录是否存在", InfoBarSeverity.Warning);
                    }
                    else await model.RetryDownloadAsync(download);
                }
                break;
            default:
                await dialog.ShowAsync();
                break;
        }
    }

}

public sealed record StudioTaskRow(string Name, string Detail, string Device, string Status, bool Active, object Source, DateTimeOffset? EndedAt = null)
{
    public bool HasTime => EndedAt.HasValue;
    public string TimeLabel => EndedAt?.ToLocalTime().ToString("HH:mm") ?? string.Empty;
}
