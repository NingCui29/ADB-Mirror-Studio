using System.ComponentModel;
using AdbMirrorStudio.App.Mirroring;
using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Domain.Devices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace AdbMirrorStudio.App;

public sealed partial class MainPage
{
    private readonly Dictionary<string, EmbeddedMirrorPlayback> _embeddedMirrors = new(StringComparer.Ordinal);
    private readonly Dictionary<VirtualKey, int> _pressedMirrorKeys = [];
    private EmbeddedMirrorPlayback? _shownMirror;
    private EmbeddedMirrorPlayback? _pointerMirror;
    private (int X, int Y) _lastMirrorPoint;
    private uint _mirrorPointerId;
    private (int Width, int Height) _gestureSize;
    private bool _mirrorFullscreen;
    private bool _pickingMirrorRecording;


    private void MirrorSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == "SelectedDeviceSerial" && !_shutdown)
        {
            DeviceMoreButton.Flyout?.Hide();
            DevicePickerButton.ContextFlyout?.Hide();
            HideCommandPalette();
        }
        if (args.PropertyName is "SelectedDeviceSerial" or "CanUseSelectedDevice" or "MirrorAudioEnabled")
            UpdateEmbeddedMirror();
        if (args.PropertyName == "IsPerformanceTestRunning") UpdatePerformanceMonitoring();
        if (args.PropertyName is "ActiveTaskCount" or "LatestDownload" or "IsPerformanceTestRunning" or "LastPerformanceReport"
            or "PerformanceReports" or "PerformanceTestStatus" or "UpdateStatusText")
            ScheduleTaskRefresh();
    }

    private void UpdateEmbeddedMirror()
    {
        if (_shutdown || MirrorActionButton is null) return;
        var serial = ViewModel?.SelectedDeviceSerial;
        var session = serial is not null && _embeddedMirrors.TryGetValue(serial, out var mirror) ? mirror : null;
        foreach (var item in _embeddedMirrors.Values)
            item.SetAudioSelected(item == session && ViewModel?.MirrorAudioEnabled == true);
        var shown = _selectedSection == "screen" ? session : null;
        bool returning = shown is not null && _shownMirror != shown;
        if (_shownMirror != shown)
        {
            ReleaseMirrorInput();
            _shownMirror = shown;
        }
        // Navigation hides the parent. Detaching the live player here can
        // suspend Media Foundation and leave a stale frame when returning.
        var player = session?.Player;
        MirrorVideo.Visibility = player is null ? Visibility.Collapsed : Visibility.Visible;
        if (MirrorVideo.MediaPlayer != player) MirrorVideo.SetMediaPlayer(player);
        if (returning && player is not null && shown!.Ready)
        {
            MirrorVideo.DispatcherQueue.TryEnqueue(() =>
            {
                if (!_shutdown && _shownMirror == shown && shown.Player == player && !shown.Ended)
                    shown.ResumeVideo();
            });
        }
        var ready = shown?.Ready == true && player is not null;
        bool interactive = ready && shown is { ReadOnly: false };
        if (!interactive || (_pointerMirror is not null && _pointerMirror.Size != _gestureSize)) ReleaseMirrorInput();
        if (!ready && _mirrorFullscreen) SetMirrorFullscreen(false);
        MirrorEmpty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        MirrorInput.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
        MirrorInput.IsTabStop = interactive;
        EmbeddedMirrorTools.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AndroidMirrorTools.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
        bool online = ViewModel?.IsSelectedDeviceOnline == true;
        bool connecting = session is { Ended: false };
        var unavailable = ViewModel?.SelectedDeviceState switch
        {
            DeviceState.Unauthorized => ("未授权", "设备未授权", "请在设备上允许调试，然后刷新设备列表。"),
            DeviceState.Recovery or DeviceState.Bootloader or DeviceState.Error =>
                ("不可用", ViewModel.SelectedDeviceWarningTitle, ViewModel.SelectedDeviceWarningMessage),
            null when ViewModel?.HasSelectedDevice != true =>
                ("未选择", "未选择设备", "请选择在线设备，或连接新设备。"),
            _ => ("离线", "设备离线", "请选择在线设备，或重新连接当前设备。")
        };
        StopEmbeddedMirror.Visibility = connecting && !_mirrorFullscreen ? Visibility.Visible : Visibility.Collapsed;
        MirrorViewerToolbar.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        MirrorActionButton.Visibility = online && !connecting ? Visibility.Visible : Visibility.Collapsed;
        MirrorActionButton.IsEnabled = !_shutdown && ViewModel?.CanUseSelectedDevice == true;
        bool recording = shown?.IsRecording == true;
        MirrorRecordIcon.Glyph = recording ? "\uE71A" : "\uE7C8";
        MirrorRecordLabel.Text = recording ? "结束录屏" : "开始录屏";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MirrorRecordButton, MirrorRecordLabel.Text);
        MirrorStatus.Text = ready && !interactive
            ? recording ? "只读 · 录制中" : "只读"
            : recording ? "录制中" : ready ? "镜像中" : connecting ? "正在连接" : online ? "待启动" : unavailable.Item1;
        var styles = Microsoft.UI.Xaml.Application.Current.Resources;
        MirrorStatusBadge.Style = (Style)styles[recording ? "StudioRecordingBadgeStyle" : ready ? "StudioOnlineBadgeStyle" : "StudioStatusBadgeStyle"];
        MirrorStatus.Style = (Style)styles[recording ? "StudioRecordingTextStyle" : "StudioBadgeTextStyle"];
        MirrorRecordButton.Style = (Style)styles[recording ? "StudioStopRecordStyle" : "MaterialOutlinedButtonStyle"];
        MirrorEmptyText.Text = !online && !connecting ? unavailable.Item2
            : session?.Error ?? (connecting ? "正在连接设备画面…" : "镜像尚未启动");
        MirrorEmptyHint.Text = unavailable.Item3;
        MirrorEmptyHint.Visibility = !online && !connecting ? Visibility.Visible : Visibility.Collapsed;
        MirrorFrameInfo.Text = ready && shown is not null
            ? shown.Notice ?? $"{shown.Size.Width} × {shown.Size.Height}" : shown?.Notice ?? string.Empty;
    }

    private void StartEmbeddedMirror()
    {
        if (ViewModel is not { CanUseSelectedDevice: true, SelectedDeviceSerial: { } serial } model) return;
        if (_embeddedMirrors.TryGetValue(serial, out var current) && !current.Ended) return;
        if (current is not null)
        {
            current.Changed -= EmbeddedMirrorChanged;
            current.RecordingFinished -= EmbeddedRecordingFinished;
        }
        var profile = model.MirrorProfiles.FirstOrDefault(item => item.Id == model.SelectedMirrorProfileId) ?? MirrorProfile.Balanced;
        var session = new EmbeddedMirrorPlayback(serial);
        _embeddedMirrors[serial] = session;
        session.Changed += EmbeddedMirrorChanged;
        session.RecordingFinished += EmbeddedRecordingFinished;
        session.Start(profile with { AudioEnabled = model.MirrorAudioEnabled });
        UpdateEmbeddedMirrorTaskCount();
        UpdateEmbeddedMirror();
    }

    private void EmbeddedMirrorChanged(EmbeddedMirrorPlayback session)
    {
        if (_shutdown || !_embeddedMirrors.TryGetValue(session.Serial, out var active) || active != session) return;
        UpdateEmbeddedMirrorTaskCount();
        ScheduleTaskRefresh();
        if (ViewModel?.SelectedDeviceSerial == session.Serial) UpdateEmbeddedMirror();
    }

    private void UpdateEmbeddedMirrorTaskCount() =>
        ViewModel?.SetEmbeddedTargets(_embeddedMirrors.Values.Where(item => !item.Ended).Select(item => item.Serial));

    private void EmbeddedRecordingFinished(string serial, string path, DateTimeOffset startedAt, string? error) =>
        ViewModel?.AddEmbeddedRecording(serial, path, startedAt, error);

    private async void EmbeddedMirrorStop_Click(object sender, RoutedEventArgs e)
    {
        if (_shownMirror is not { } session) return;
        ReleaseMirrorInput();
        await session.StopAsync();
        UpdateEmbeddedMirror();
    }

    private async void EmbeddedMirrorRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_shownMirror is not { Ready: true } session || _pickingMirrorRecording
            || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
        try
        {
            if (session.IsRecording)
            {
                session.FinishRecording();
                return;
            }
            _pickingMirrorRecording = true;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
                SuggestedFileName = $"mirror-studio-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("Matroska 视频", [".mkv"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            var file = await picker.PickSaveFileAsync();
            if (file is not null && !_shutdown && _shownMirror == session && session.Ready)
                session.StartRecording(file.Path);
        }
        catch (Exception error)
        {
            if (!_shutdown) ViewModel?.SetStatus($"无法开始录屏：{error.Message}", InfoBarSeverity.Error);
        }
        finally { _pickingMirrorRecording = false; }
    }

    private void MirrorPattern_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (MirrorPattern is null) return;
        // One dashed segment per row keeps the dot grid independent of the video frame rate.
        var rows = new Microsoft.UI.Xaml.Media.GeometryGroup();
        double end = Math.Floor((args.NewSize.Width - 10) / 16) * 16 + 9;
        if (end < 9) return;
        for (int y = 8; y < args.NewSize.Height - 1; y += 16)
            rows.Children.Add(new Microsoft.UI.Xaml.Media.LineGeometry
            {
                StartPoint = new Windows.Foundation.Point(8, y),
                EndPoint = new Windows.Foundation.Point(end, y)
            });
        MirrorPattern.Data = rows;
    }

    private void MirrorFullscreen_Click(object sender, RoutedEventArgs e) => SetMirrorFullscreen(!_mirrorFullscreen);

    private void ReserveFullscreenTools(object sender, SizeChangedEventArgs args)
    {
        if (_mirrorFullscreen) ReserveFullscreenToolsSpace(args.NewSize.Height);
    }

    private void ReserveFullscreenToolsSpace(double height)
    {
        // Keep the video and pointer coordinate system on the same unobscured rectangle.
        MirrorScreen.Padding = new Thickness(0, 0, 0, Math.Max(44, height) + 24);
    }

    private void SetMirrorFullscreen(bool enabled)
    {
        if (_mirrorFullscreen == enabled || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
        ReleaseMirrorInput();
        _mirrorFullscreen = enabled;
        if (enabled)
        {
            MirrorViewport.Children.Remove(MirrorLaunchCard);
            FullScreenViewer.Children.Add(MirrorLaunchCard);
        }
        else
        {
            FullScreenViewer.Children.Remove(MirrorLaunchCard);
            MirrorViewport.Children.Add(MirrorLaunchCard);
        }
        MirrorLaunchCard.CornerRadius = new CornerRadius(enabled ? 0 : 12);
        MirrorLaunchCard.BorderThickness = new Thickness(enabled ? 0 : 1);
        bool glassOverlay = enabled && app.MainWindow.UsesGlass && !app.MainWindow.ReduceGlassTransparency;
        // At high transparency the black video stage determines the foreground contrast.
        var bandTheme = glassOverlay && StudioPopupMaterial.Amount(app.MainWindow) >= 65
            ? ElementTheme.Dark : ElementTheme.Default;
        MirrorViewerHeader.RequestedTheme = bandTheme;
        MirrorViewerToolbar.RequestedTheme = bandTheme;
        if (glassOverlay)
        {
            MirrorViewerToolbar.SizeChanged += ReserveFullscreenTools;
            ReserveFullscreenToolsSpace(MirrorViewerToolbar.ActualHeight);
            MirrorViewerHeader.Background = StudioPopupMaterial.Create(StudioPopupMaterial.Amount(app.MainWindow), app.MainWindow.UsesDarkColors);
            MirrorViewerToolbar.Background = StudioPopupMaterial.Create(StudioPopupMaterial.Amount(app.MainWindow), app.MainWindow.UsesDarkColors);
        }
        else
        {
            MirrorViewerToolbar.SizeChanged -= ReserveFullscreenTools;
            MirrorScreen.Padding = new Thickness(0);
            MirrorViewerHeader.ClearValue(Grid.BackgroundProperty);
            MirrorViewerToolbar.ClearValue(Grid.BackgroundProperty);
        }
        Grid.SetRow(MirrorViewerToolbar, glassOverlay ? 1 : 2);
        MirrorViewerToolbar.VerticalAlignment = glassOverlay ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        MirrorViewerToolbar.Margin = glassOverlay ? new Thickness(12, 0, 12, 11) : new Thickness(0);
        MirrorViewerToolbar.CornerRadius = glassOverlay ? new CornerRadius(13) : new CornerRadius(0, 0, 11, 11);
        MirrorViewerToolbar.BorderThickness = new Thickness(glassOverlay ? 1 : 0);
        MirrorViewerToolbar.Padding = new Thickness(glassOverlay ? 8 : 10, 0, glassOverlay ? 8 : 10, 0);
        MirrorViewerToolRow.Height = glassOverlay ? new GridLength(0) : GridLength.Auto;
        MirrorViewerHeader.CornerRadius = enabled ? new CornerRadius(0) : new CornerRadius(11, 11, 0, 0);
        MirrorViewerTitle.Text = enabled ? "全屏镜像" : "内嵌画面";
        StopEmbeddedMirror.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        FullScreenViewer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        MirrorFullscreenIcon.Glyph = enabled ? "\uE73F" : "\uE740";
        MirrorFullscreenLabel.Text = enabled ? "退出全屏" : "全屏";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MirrorFullscreenButton, MirrorFullscreenLabel.Text);
        app.MainWindow.SetMirrorFullscreen(enabled);
        if (MirrorInput.IsTabStop) MirrorInput.Focus(FocusState.Programmatic);
        else if (enabled) MirrorFullscreenButton.Focus(FocusState.Programmatic);
    }

    private void MirrorInput_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_shownMirror is not { Ready: true } mirror || _pointerMirror is not null) return;
        var pointer = args.GetCurrentPoint(MirrorInput);
        if (!pointer.Properties.IsLeftButtonPressed || !TryMirrorPoint(mirror, pointer.Position, out var point)) return;
        MirrorInput.Focus(FocusState.Pointer);
        if (!MirrorInput.CapturePointer(args.Pointer)) return;
        _pointerMirror = mirror;
        _mirrorPointerId = args.Pointer.PointerId;
        _gestureSize = mirror.Size;
        _lastMirrorPoint = point;
        args.Handled = true;
        _ = mirror.TouchAsync(0, point.X, point.Y);
    }

    private void MirrorInput_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerMirror is not { } mirror || _mirrorPointerId != args.Pointer.PointerId) return;
        if (mirror.Size != _gestureSize)
        {
            ReleaseMirrorPointer();
            return;
        }
        // WinUI may combine several samples into one routed move.
        var samples = args.GetIntermediatePoints(MirrorInput);
        bool newestFirst = samples.Count > 1 && samples[0].Timestamp > samples[^1].Timestamp;
        for (int i = 0; i < samples.Count; i++)
        {
            var sample = samples[newestFirst ? samples.Count - 1 - i : i];
            if (!TryMirrorPoint(mirror, sample.Position, out var point, clamp: true)
                || point == _lastMirrorPoint) continue;
            _lastMirrorPoint = point;
            _ = mirror.TouchAsync(2, point.X, point.Y);
        }
        args.Handled = true;
    }

    private void MirrorInput_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerMirror is not { } mirror || _mirrorPointerId != args.Pointer.PointerId) return;
        if (mirror.Size == _gestureSize && TryMirrorPoint(mirror, args.GetCurrentPoint(MirrorInput).Position, out var point, clamp: true))
            _lastMirrorPoint = point;
        ReleaseMirrorPointer();
        args.Handled = true;
    }

    private void MirrorInput_PointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (_mirrorPointerId == args.Pointer.PointerId) ReleaseMirrorPointer();
    }

    private void ReleaseMirrorPointer()
    {
        var mirror = _pointerMirror;
        _pointerMirror = null;
        if (mirror is null) return;
        var (width, height) = mirror.Size;
        if (width > 0 && height > 0)
            _ = mirror.TouchAsync(1, Math.Clamp(_lastMirrorPoint.X, 0, width - 1), Math.Clamp(_lastMirrorPoint.Y, 0, height - 1));
        MirrorInput.ReleasePointerCaptures();
    }

    private void MirrorInput_PointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (_shownMirror is not { Ready: true } mirror) return;
        var pointer = args.GetCurrentPoint(MirrorInput);
        if (!TryMirrorPoint(mirror, pointer.Position, out var point)) return;
        args.Handled = true;
        _ = mirror.ScrollAsync(point.X, point.Y, pointer.Properties.MouseWheelDelta);
    }

    private bool TryMirrorPoint(EmbeddedMirrorPlayback mirror, Windows.Foundation.Point point,
        out (int X, int Y) pixel, bool clamp = false)
    {
        var (width, height) = mirror.Size;
        return MirrorCoordinates.TryMap(MirrorInput.ActualWidth, MirrorInput.ActualHeight,
            width, height, point.X, point.Y, out pixel, clamp);
    }

    private async void MirrorBack_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(4);
    private async void MirrorHome_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(3);
    private async void MirrorOverview_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(187);
    private async void MirrorVolumeDown_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(25);
    private async void MirrorVolumeUp_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(24);
    private async void MirrorPower_Click(object sender, RoutedEventArgs e) => await TapMirrorKeyAsync(26);

    private async Task TapMirrorKeyAsync(int key)
    {
        if (_shownMirror is not { Ready: true } mirror) return;
        await mirror.KeyAsync(key, true);
        await mirror.KeyAsync(key, false);
    }

    private void MirrorInput_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_shownMirror is not { Ready: true } mirror || args.Key == VirtualKey.Escape
            || (args.Key == VirtualKey.K && KeyIsDown(VirtualKey.Control))) return;
        int key = AndroidKey(args.Key);
        if (key == 0) return;
        _pressedMirrorKeys[args.Key] = key;
        _ = mirror.KeyAsync(key, true, MirrorMetaState());
        args.Handled = true;
    }

    private void MirrorInput_KeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (_shownMirror is not { Ready: true } mirror || !_pressedMirrorKeys.Remove(args.Key, out int key)) return;
        _ = mirror.KeyAsync(key, false, MirrorMetaState());
        args.Handled = true;
    }

    private void MirrorInput_CharacterReceived(object sender, CharacterReceivedRoutedEventArgs args)
    {
        if (_shownMirror is not { Ready: true } mirror || _pressedMirrorKeys.Count > 0
            || args.Character < 32 || args.Character > char.MaxValue) return;
        args.Handled = true;
        _ = mirror.TextAsync(((char)args.Character).ToString());
    }

    private void MirrorInput_LostFocus(object sender, RoutedEventArgs args) => ReleaseMirrorInput();

    internal void ReleaseMirrorInput()
    {
        ReleaseMirrorPointer();
        if (_shownMirror is { } mirror)
            foreach (var key in _pressedMirrorKeys.Values) _ = mirror.KeyAsync(key, false);
        _pressedMirrorKeys.Clear();
    }

    private static bool KeyIsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static int MirrorMetaState() => (KeyIsDown(VirtualKey.Shift) ? 1 : 0)
        | (KeyIsDown(VirtualKey.Control) ? 4096 : 0) | (KeyIsDown(VirtualKey.Menu) ? 2 : 0);

    private static int AndroidKey(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => (int)key - (int)VirtualKey.A + 29,
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => (int)key - (int)VirtualKey.Number0 + 7,
        VirtualKey.Left => 21, VirtualKey.Right => 22, VirtualKey.Up => 19, VirtualKey.Down => 20,
        VirtualKey.Enter => 66, VirtualKey.Back => 67, VirtualKey.Delete => 112,
        VirtualKey.Space => 62, VirtualKey.Tab => 61, VirtualKey.Home => 122, VirtualKey.End => 123,
        VirtualKey.PageUp => 92, VirtualKey.PageDown => 93,
        VirtualKey.Shift or VirtualKey.LeftShift => 59, VirtualKey.RightShift => 60,
        VirtualKey.Control or VirtualKey.LeftControl => 113, VirtualKey.RightControl => 114,
        VirtualKey.Menu or VirtualKey.LeftMenu => 57, VirtualKey.RightMenu => 58,
        _ => 0
    };
}
