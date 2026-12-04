using System.ComponentModel;
using AdbMirrorStudio.App.Mirroring;
using AdbMirrorStudio.Domain.Mirroring;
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
    private bool _mirrorFullscreen;
    private bool _pickingMirrorRecording;
    private Microsoft.UI.Xaml.Media.Brush? _normalMirrorToolbar;

    private void MirrorSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is "SelectedDeviceSerial" or "CanUseSelectedDevice" or "MirrorAudioEnabled")
            UpdateEmbeddedMirror();
        if (args.PropertyName is "ActiveTaskCount" or "LatestDownload" or "IsPerformanceTestRunning" or "LastPerformanceReport")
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
        if (_shownMirror != shown)
        {
            ReleaseMirrorInput();
            _shownMirror = shown;
        }
        var player = shown?.Player;
        if (MirrorVideo.MediaPlayer != player) MirrorVideo.SetMediaPlayer(player);
        var ready = shown?.Ready == true && player is not null;
        if (!ready && _mirrorFullscreen) SetMirrorFullscreen(false);
        MirrorEmpty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        MirrorInput.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        MirrorInput.IsTabStop = ready;
        EmbeddedMirrorTools.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AndroidMirrorTools.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        StopEmbeddedMirror.Visibility = session is not null && !session.Ended ? Visibility.Visible : Visibility.Collapsed;
        MirrorActionButton.Visibility = session is null || session.Ended ? Visibility.Visible : Visibility.Collapsed;
        MirrorActionButton.IsEnabled = !_shutdown && ViewModel?.CanUseSelectedDevice == true;
        MirrorRecordButton.Content = shown?.IsRecording == true ? "停止录屏" : "开始录屏";
        MirrorStatus.Text = ready ? "镜像中" : session is { Ended: false } ? "正在连接" : string.Empty;
        MirrorEmptyText.Text = session?.Error ?? (session is { Ended: false } ? "正在连接设备画面…"
            : serial is null ? "选择设备以开始投屏" : ViewModel?.HasSelectedDeviceWarning == true
            ? ViewModel.SelectedDeviceWarningMessage : "等待启动镜像");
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
            current.RecordingSaved -= EmbeddedRecordingSaved;
        }
        var profile = model.MirrorProfiles.FirstOrDefault(item => item.Id == model.SelectedMirrorProfileId) ?? MirrorProfile.Balanced;
        var session = new EmbeddedMirrorPlayback(serial);
        _embeddedMirrors[serial] = session;
        session.Changed += EmbeddedMirrorChanged;
        session.RecordingSaved += EmbeddedRecordingSaved;
        session.Start(profile with { AudioEnabled = model.MirrorAudioEnabled });
        UpdateEmbeddedMirrorTaskCount();
        UpdateEmbeddedMirror();
    }

    private void EmbeddedMirrorChanged(EmbeddedMirrorPlayback session)
    {
        UpdateEmbeddedMirrorTaskCount();
        ScheduleTaskRefresh();
        if (ViewModel?.SelectedDeviceSerial == session.Serial) UpdateEmbeddedMirror();
    }

    private void UpdateEmbeddedMirrorTaskCount() =>
        ViewModel?.SetEmbeddedMirrorCount(_embeddedMirrors.Values.Count(item => !item.Ended));

    private void EmbeddedRecordingSaved(string serial, string path) => ViewModel?.AddEmbeddedRecording(serial, path);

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
        finally { _pickingMirrorRecording = false; }
    }

    private void MirrorFullscreen_Click(object sender, RoutedEventArgs e) => SetMirrorFullscreen(!_mirrorFullscreen);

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
        bool glassOverlay = enabled && app.MainWindow.Appearance == "Glass" && !app.MainWindow.ReduceGlassTransparency;
        if (glassOverlay)
        {
            _normalMirrorToolbar = MirrorViewerToolbar.Background;
            MirrorViewerToolbar.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Microsoft.UI.ColorHelper.FromArgb(224, 238, 244, 250));
        }
        else if (_normalMirrorToolbar is { } brush)
        {
            MirrorViewerToolbar.Background = brush;
            _normalMirrorToolbar = null;
        }
        Grid.SetRow(MirrorViewerToolbar, glassOverlay ? 1 : 2);
        MirrorViewerToolbar.VerticalAlignment = glassOverlay ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        MirrorViewerToolbar.Margin = glassOverlay ? new Thickness(12, 0, 12, 12) : new Thickness(0);
        MirrorViewerToolbar.CornerRadius = glassOverlay ? new CornerRadius(12) : new CornerRadius(0, 0, 11, 11);
        MirrorViewerToolRow.Height = new GridLength(glassOverlay ? 0 : 44);
        FullScreenViewer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        MirrorFullscreenButton.Content = enabled ? "退出全屏" : "全屏";
        app.MainWindow.SetMirrorFullscreen(enabled);
        if (MirrorInput.IsTabStop) MirrorInput.Focus(FocusState.Programmatic);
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
        _lastMirrorPoint = point;
        args.Handled = true;
        _ = mirror.TouchAsync(0, point.X, point.Y);
    }

    private void MirrorInput_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerMirror is not { } mirror || _mirrorPointerId != args.Pointer.PointerId) return;
        if (!TryMirrorPoint(mirror, args.GetCurrentPoint(MirrorInput).Position, out var point, clamp: true)
            || point == _lastMirrorPoint) return;
        _lastMirrorPoint = point;
        args.Handled = true;
        _ = mirror.TouchAsync(2, point.X, point.Y);
    }

    private void MirrorInput_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_pointerMirror is not { } mirror || _mirrorPointerId != args.Pointer.PointerId) return;
        if (TryMirrorPoint(mirror, args.GetCurrentPoint(MirrorInput).Position, out var point, clamp: true))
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
        _ = mirror.TouchAsync(1, _lastMirrorPoint.X, _lastMirrorPoint.Y);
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
        pixel = default;
        var (width, height) = mirror.Size;
        if (width <= 0 || height <= 0) return false;
        double scale = Math.Min(MirrorInput.ActualWidth / width, MirrorInput.ActualHeight / height);
        if (scale <= 0) return false;
        double x = (point.X - (MirrorInput.ActualWidth - width * scale) / 2) / scale;
        double y = (point.Y - (MirrorInput.ActualHeight - height * scale) / 2) / scale;
        if (!clamp && (x < 0 || y < 0 || x >= width || y >= height)) return false;
        pixel = (Math.Clamp((int)x, 0, width - 1), Math.Clamp((int)y, 0, height - 1));
        return true;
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

    private void ReleaseMirrorInput()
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
