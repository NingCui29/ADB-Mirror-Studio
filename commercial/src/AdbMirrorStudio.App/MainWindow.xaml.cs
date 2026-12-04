using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using WinRT.Interop;

namespace AdbMirrorStudio.App;

public sealed partial class MainWindow : Window
{
    private bool _isClosing;
    private bool _drawGlass;
    private bool _glassRenderQueued;
    private AppWindowPresenterKind _previousPresenter;
    internal string Appearance { get; private set; } = "Light";
    internal bool ReduceGlassTransparency { get; private set; }
    internal event Action? AppearanceChanged;
    public MainWindow(AppServices services)
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Title = "Mirror Studio";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        UpdateTitleBarColors();
        SizeAndCenterWindow();
        RootFrame.Navigate(typeof(MainPage), services);
    }

    internal void ApplyTheme(string theme, bool reduceGlassTransparency)
    {
        if (_isClosing) return;
        Appearance = theme is "Glass" or "Dark" ? theme : "Light";
        ReduceGlassTransparency = reduceGlassTransparency;
        RootLayout.RequestedTheme = theme switch
        {
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Light
        };
        bool glass = theme == "Glass";
        GlassBackdrop.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        _drawGlass = glass && !reduceGlassTransparency;
        UpdateGlassVisibility();
        QueueGlassRender();
        UpdateTitleBarColors();
        AppearanceChanged?.Invoke();
    }

    private void UpdateGlassVisibility()
    {
        bool glass = _drawGlass && AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        var visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        GlassBackdropImage.Visibility = visibility;
        GlassLight.Visibility = visibility;
        GlassEdge.Visibility = visibility;
        GlassReducedFill.Visibility = glass ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RootLayout_SizeChanged(object sender, SizeChangedEventArgs args) => QueueGlassRender();

    private void QueueGlassRender()
    {
        if (_isClosing || !_drawGlass || _glassRenderQueued) return;
        _glassRenderQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _glassRenderQueued = false;
            if (_isClosing || !_drawGlass || RootLayout.ActualWidth < 2 || RootLayout.ActualHeight < 2) return;
            GlassBackdropImage.Source = GlassBackdropRenderer.Render(RootLayout.ActualWidth, RootLayout.ActualHeight);
        });
    }

    private void RootLayout_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (GlassEdge.Visibility != Visibility.Visible || RootLayout.ActualWidth <= 0 || RootLayout.ActualHeight <= 0) return;
        var point = args.GetCurrentPoint(RootLayout).Position;
        var origin = new Windows.Foundation.Point(Math.Clamp(point.X / RootLayout.ActualWidth, 0, 1),
            Math.Clamp(point.Y / RootLayout.ActualHeight, 0, 1));
        GlassGlint.Center = origin;
        GlassGlint.GradientOrigin = origin;
        GlassSheen.Center = origin;
        GlassSheen.GradientOrigin = origin;
    }

    internal void SetMirrorFullscreen(bool enable)
    {
        if (enable) _previousPresenter = AppWindow.Presenter.Kind;
        AppWindow.SetPresenter(enable ? AppWindowPresenterKind.FullScreen : _previousPresenter);
        AppTitleBar.Visibility = enable ? Visibility.Collapsed : Visibility.Visible;
        TitleBarRow.Height = new GridLength(enable ? 0 : 56);
        UpdateGlassVisibility();
        QueueGlassRender();
    }

    internal async Task PrepareForShutdownAsync()
    {
        _isClosing = true;
        if (RootFrame.Content is MainPage page) await page.ShutdownAsync();
    }

    private void RootLayout_ActualThemeChanged(FrameworkElement sender, object args) => UpdateTitleBarColors();

    private void UpdateTitleBarColors()
    {
        if (_isClosing) return;
        var isDark = RootLayout.ActualTheme == ElementTheme.Dark;
        var foreground = isDark ? Colors.White : Colors.Black;
        var inactive = isDark
            ? ColorHelper.FromArgb(150, 255, 255, 255)
            : ColorHelper.FromArgb(150, 0, 0, 0);
        var hover = isDark
            ? ColorHelper.FromArgb(28, 255, 255, 255)
            : ColorHelper.FromArgb(18, 0, 0, 0);
        var pressed = isDark
            ? ColorHelper.FromArgb(45, 255, 255, 255)
            : ColorHelper.FromArgb(32, 0, 0, 0);

        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = inactive;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = hover;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
        AppWindow.TitleBar.ButtonPressedBackgroundColor = pressed;
        AppWindow.TitleBar.ButtonPressedForegroundColor = foreground;
    }

    private void SizeAndCenterWindow()
    {
        const double desiredWidthDip = 1180;
        const double desiredHeightDip = 780;

        var windowHandle = WindowNative.GetWindowHandle(this);
        var scale = Math.Max(1.0, NativeMethods.GetDpiForWindow(windowHandle) / 96.0);
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var workArea = displayArea.WorkArea;

        var desiredWidth = (int)Math.Round(desiredWidthDip * scale);
        var desiredHeight = (int)Math.Round(desiredHeightDip * scale);
        var width = Math.Min(desiredWidth, (int)Math.Round(workArea.Width * 0.92));
        var height = Math.Min(desiredHeight, (int)Math.Round(workArea.Height * 0.88));
        var x = workArea.X + Math.Max(0, (workArea.Width - width) / 2);
        var y = workArea.Y + Math.Max(0, (workArea.Height - height) / 2);

        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(nint windowHandle);
    }
}
