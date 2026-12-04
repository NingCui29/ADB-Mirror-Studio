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

    private void TaskFilter_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string value } || !int.TryParse(value, out _taskFilter)) return;
        var tabs = new[] { AllTasksTab, ActiveTasksTab, CompletedTasksTab };
        for (int index = 0; index < tabs.Length; index++)
        {
            tabs[index].Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                index == _taskFilter ? "MaterialTonalButtonStyle" : "MaterialTextButtonStyle"];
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
            item.Status, item.CanRun || item.CanCancel || item.Status == "等待执行", item)));
        if (model.LatestDownload is { } download)
            rows.Add(new StudioTaskRow("从设备获取", download.RemotePath, model.GetDeviceLabel(download.Serial),
                download.Status, download.Active, download));
        if (model.IsPerformanceTestRunning && model.PerformanceTestDeviceSerial is { } testSerial)
            rows.Add(new StudioTaskRow("性能检测", $"检测时长 {PerformanceMetrics.TimeLabel(model.PerformanceTestDuration)}",
                model.GetDeviceLabel(testSerial), model.PerformanceTestStatus, true, model));
        if (model.LastPerformanceReport is { } report)
            rows.Add(new StudioTaskRow("性能检测报告", report.Target.Scenario, model.GetDeviceLabel(report.Target.Serial),
                "已完成", false, report));
        rows.AddRange(model.TransferQueue.Select(item => new StudioTaskRow(item.FileName, $"发送到设备 · {item.SizeLabel}", model.GetDeviceLabel(item.TargetSerial),
            item.Status, item.Status is "等待中" or "传输中", item)));
        rows.AddRange(model.Recordings.Select(item => new StudioTaskRow(item.FileName, "录像", model.GetDeviceLabel(item.DeviceSerial),
            item.Status, item.Status is "录制中" or "准备中" or "正在结束", item)));

        int filter = _taskFilter;
        var visible = rows.Where(row => filter == 0 || row.Active == (filter == 1)).ToArray();
        TaskRows.ItemsSource = visible;
        TaskCount.Text = $"{visible.Length} 项任务";
        TaskEmpty.Text = filter == 0 ? "暂无任务" : filter == 1 ? "暂无进行中的任务" : "暂无已完成的任务";
        TaskEmpty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void TaskDetails_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: StudioTaskRow row } || ViewModel is not { } model || XamlRoot is null) return;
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
        if (row.Source is MainViewModel)
        {
            SelectSection("performance");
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
                var mirrorResult = await dialog.ShowAsync();
                if (!_shutdown)
                {
                    if (mirrorResult == ContentDialogResult.Primary) await model.StopMirrorAsync(session.DeviceSerial);
                    if (mirrorResult == ContentDialogResult.Secondary) await ToggleStandaloneRecordingAsync(session);
                }
                break;
            case ScreenDropBatchViewModel batch:
                foreach (var item in batch.Items)
                    description.Children.Add(new TextBlock { Text = $"{item.FileName} · {item.ActionLabel} · {item.Status}", TextWrapping = TextWrapping.Wrap });
                dialog.PrimaryButtonText = batch.CanRun ? "在当前设备执行" : batch.CanCancel ? "取消批次" : string.Empty;
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
                {
                    if (batch.CanRun) await model.RunPendingScreenDropAsync(batch, model.SelectedDeviceSerial);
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
                await dialog.ShowAsync();
                break;
            case DeviceDownloadTask download:
                if (download.Active) dialog.PrimaryButtonText = "取消获取";
                else if (!string.IsNullOrWhiteSpace(download.Destination)) dialog.PrimaryButtonText = "打开目录";
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_shutdown)
                {
                    if (download.Active && model.LatestDownload == download) model.CancelTransfer();
                    else if (download.Destination is { } destination) OpenRecordingDirectory(destination);
                }
                break;
            default:
                await dialog.ShowAsync();
                break;
        }
    }

}

public sealed record StudioTaskRow(string Name, string Detail, string Device, string Status, bool Active, object Source);
