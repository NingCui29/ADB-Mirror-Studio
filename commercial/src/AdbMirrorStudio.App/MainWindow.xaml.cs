using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;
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
    internal bool SystemEffectsEnabled { get; private set; } = true;

    internal void SetSystemEffectsEnabled(bool enabled)
    {
        if (_isClosing || SystemEffectsEnabled == enabled) return;
        SystemEffectsEnabled = enabled;
        ApplyGlassPalette();
        UpdateGlassVisibility();
        AppearanceChanged?.Invoke();
    }
    private AppWindowPresenter? _previousPresenter;
    internal string Appearance { get; private set; } = "GlassDark";
    internal bool UsesGlass => Appearance is "Glass" or "GlassDark";
    internal bool UsesDarkColors => Appearance is "Dark" or "GlassDark";
    internal int GlassTransparency { get; private set; } = 100;
    internal void PreviewTransparency(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (GlassTransparency == value) return;
        bool changeMode = ReduceGlassTransparency != (value == 0);
        GlassTransparency = value;
        ReduceGlassTransparency = value == 0;
        if (changeMode)
        {
            ApplyGlassPalette();
            UpdateGlassVisibility();
        }

        if (!changeMode && _floatingBrush is not null) UpdateFloatingTint(_floatingBrush);
        if (SystemBackdrop is StudioWindowBackdrop backdrop) backdrop.SetTransparency(GlassTransparency);
        AppearanceChanged?.Invoke();
    }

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
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated && RootFrame.Content is MainPage page)
                page.ReleaseMirrorInput();
        };
        RootFrame.Navigate(typeof(MainPage), services);
    }

    internal void ApplyTheme(string theme, bool reduceGlassTransparency)
    {
        if (_isClosing) return;
        Appearance = theme is "Glass" or "GlassDark" or "Dark" ? theme : "Light";
        ReduceGlassTransparency = reduceGlassTransparency;
        ApplyGlassPalette();
        RootLayout.RequestedTheme = UsesDarkColors ? ElementTheme.Dark : ElementTheme.Light;
        _drawGlass = UsesGlass;
        UpdateGlassVisibility();
        UpdateTitleBarColors();
        AppearanceChanged?.Invoke();
    }

    private readonly Dictionary<SolidColorBrush, Windows.UI.Color> _originalColors = new();

    private StudioBlurBrush? _floatingBrush;

    internal int GlassBlur { get; private set; } = 40;

    internal void PreviewBlur(int value)
    {
        value = Math.Clamp(value, 0, 40);
        if (GlassBlur == value) return;
        GlassBlur = value;
        if (_floatingBrush is not null) UpdateFloatingTint(_floatingBrush);
        UpdateGlassVisibility();
        AppearanceChanged?.Invoke();
    }

    private void UpdateFloatingTint(StudioBlurBrush brush)
    {
        var color = StudioPopupMaterial.Fill(UsesDarkColors);
        // Popup islands may not sample the underlying XAML tree. Keep their labels
        // legible over the parent controls, independently of the window tint.
        color.A = StudioPopupMaterial.OverlayAlpha(GlassTransparency);
        brush.Configure(GlassBlur, color);
    }

    private void ApplyGlassPalette()
    {
        foreach (var (brush, color) in _originalColors) brush.Color = color;
        _originalColors.Clear();
        if (_floatingBrush is not null)
        {
            _floatingBrush.Configure(0, _floatingBrush.FallbackColor);
            _floatingBrush = null;
        }
        if (!UsesGlass || ReduceGlassTransparency || !SystemEffectsEnabled) return;

        // Change shared brushes in place so native control templates and already-open
        // tool windows receive the same palette, without a forced light/dark toggle.
        var dictionaries = Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries;
        string key = UsesDarkColors ? "Default" : "Light";
        foreach (var resources in dictionaries)
        {
            if (!resources.ThemeDictionaries.TryGetValue(key, out var value) ||
                value is not ResourceDictionary theme || !theme.ContainsKey("SkySurfaceBrush")) continue;
            if (theme.TryGetValue("StudioFloatingBrush", out var floating) && floating is StudioBlurBrush acrylic)
            {
                _floatingBrush = acrylic;
                UpdateFloatingTint(acrylic);
            }
            void Set(string name, Windows.UI.Color color)
            {
                if (theme.TryGetValue(name, out var resource) && resource is SolidColorBrush brush)
                {
                    _originalColors.TryAdd(brush, brush.Color);
                    brush.Color = color;
                }
            }

            Windows.UI.Color Tone(uint light, uint dark)
            {
                var argb = UsesDarkColors ? dark : light;
                return ColorHelper.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            }

            // The HTML prototype uses CSS RGBA. These values use WinUI ARGB.
            var raised = Tone(0x15203444, 0x18DAEEFA);
            Set("StudioRailBrush", Tone(0x0D203444, 0x0DDAEEFA));
            Set("StudioButtonFaceBrush", Tone(0x4DF6FCFF, 0x26C2E5FB));
            Set("SkySurfaceContainerLowestBrush", Tone(0x24F6FCFF, 0x10C2E5FB));
            Set("SkySurfaceContainerLowBrush", raised);
            Set("SkySurfaceContainerBrush", raised);
            Set("SkySurfaceContainerHighBrush", Tone(0x25203444, 0x2CDAEEFA));
            Set("SkySecondaryContainerBrush", raised);
            Set("SkyOutlineVariantBrush", Tone(0x421A303D, 0x45CBE1EF));
            Set("StudioPopupBrush", Tone(0xECF6FBFC, 0xEE1D2B31));
            Set("StudioSuccessTintBrush", Tone(0x2110704B, 0x2648CA96));
            Set("SkyOnSurfaceBrush", Tone(0xFF233237, 0xFFF1F7F7));
            Set("SkyOnSurfaceVariantBrush", Tone(0xFF26363E, 0xFFDCE7EB));
            Set("SkyPrimaryContainerBrush", Tone(0x29087BBF, 0x308BCEFF));
            Set("SkySelectionHoverBrush", Tone(0x38087BBF, 0x408BCEFF));
            Set("SkySelectionPressedBrush", Tone(0x48087BBF, 0x528BCEFF));
            Set("SkyControlOutlineBrush", Tone(0x80203444, 0x85DAEEFA));
            Set("StudioDisabledBrush", Tone(0x99233637, 0x99F1F7F7));
        }
    }

    internal static Windows.UI.Color OpaqueCanvas(bool dark) => dark
        ? ColorHelper.FromArgb(255, 23, 24, 26)
        : ColorHelper.FromArgb(255, 246, 243, 237);

    private void UpdateGlassVisibility()
    {
        bool glass = _drawGlass && !ReduceGlassTransparency && SystemEffectsEnabled && AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen
            && DesktopAcrylicController.IsSupported();
        if (glass)
        {
            if (SystemBackdrop is not StudioWindowBackdrop backdrop || backdrop.IsDark != UsesDarkColors)
                SystemBackdrop = new StudioWindowBackdrop(UsesDarkColors, GlassTransparency, GlassBlur, WindowNative.GetWindowHandle(this));
            else backdrop.SetBlur(GlassBlur);
        }
        else if (SystemBackdrop is not null) SystemBackdrop = null;
        if (UsesGlass) WindowSurface.Background = new SolidColorBrush(OpaqueCanvas(UsesDarkColors));
        else WindowSurface.ClearValue(Microsoft.UI.Xaml.Controls.Border.BackgroundProperty);
        WindowSurface.Visibility = glass ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetMirrorFullscreen(bool enable)
    {
        if (enable)
        {
            _previousPresenter = AppWindow.Presenter;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else if (_previousPresenter is { } previous)
        {
            AppWindow.SetPresenter(previous);
            _previousPresenter = null;
        }
        else AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        AppTitleBar.Visibility = enable ? Visibility.Collapsed : Visibility.Visible;
        TitleBarRow.Height = new GridLength(enable ? 0 : 56);
        UpdateGlassVisibility();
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

internal sealed class StudioWindowBackdrop(bool dark, int transparency, int blur, nint hwnd) : SystemBackdrop
{
    public bool IsDark { get; } = dark;
    private static nint _dispatcherController;
    [System.Runtime.InteropServices.DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct QueueOptions { public int Size, ThreadType, Apartment; }
    private int _radius = blur;
    private int _amount = transparency;
    private Windows.UI.Composition.Compositor? _compositor;
    private Windows.UI.Composition.CompositionBackdropBrush? _host;
    private Windows.UI.Composition.CompositionEffectBrush? _effect;
    private Windows.UI.Composition.CompositionColorBrush? _tint;
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    public void SetTransparency(int value)
    {
        _amount = value;
        var color = MainWindow.OpaqueCanvas(IsDark);
        color.A = (byte)Math.Round(255 * (1 - value / 100d));
        if (_tint is not null) _tint.Color = color;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct BlurRegion { public int Flags, Enabled; public nint Region; public int Transition; }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(nint hwnd, ref BlurRegion info);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int x, int y, int right, int bottom);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);
    private void SetTransparentComposition(bool clear)
    {
        int enabled = clear ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 17, ref enabled, sizeof(int));
        var info = new BlurRegion { Flags = clear ? 3 : 1, Enabled = clear ? 1 : 0,
            Region = clear ? CreateRectRgn(-1, -1, 0, 0) : 0 };
        try { DwmEnableBlurBehindWindow(hwnd, ref info); }
        finally { if (info.Region != 0) DeleteObject(info.Region); }
    }

    public void SetBlur(int value)
    {

        _radius = Math.Clamp(value, 0, 40);
        // HostBackdrop is already blurred by DWM. Fade the sampled layer in
        // over the clear window while leaving the tint independent.
        float remaining = 1f - _radius / 40f;
        _effect?.Properties.InsertScalar("Strength.Opacity", 1f - remaining * remaining);
        _effect?.Properties.InsertScalar("Blur.BlurAmount", _radius);
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        int enabled = 1;
        DwmSetWindowAttribute(hwnd, 17, ref enabled, sizeof(int));
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is null)
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(
                new QueueOptions { Size = 12, ThreadType = 2, Apartment = 2 }, out _dispatcherController));
        _compositor = new Windows.UI.Composition.Compositor();
        _host = _compositor.CreateHostBackdropBrush();
        _tint = _compositor.CreateColorBrush();
        var gaussian = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
        {
            Name = "Blur", BlurAmount = _radius, BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard,
            Source = new Windows.UI.Composition.CompositionEffectSourceParameter("Source")
        };
        var strength = new Microsoft.Graphics.Canvas.Effects.OpacityEffect
        {
            Name = "Strength", Source = gaussian
        };
        var blend = new Microsoft.Graphics.Canvas.Effects.CompositeEffect
        {
            Sources = { strength, new Windows.UI.Composition.CompositionEffectSourceParameter("Tint") }
        };
        using var factory = _compositor.CreateEffectFactory(blend, new[] { "Blur.BlurAmount", "Strength.Opacity" });
        _effect = factory.CreateBrush();
        _effect.SetSourceParameter("Source", _host);
        _effect.SetSourceParameter("Tint", _tint);
        SetTransparency(_amount);
        SetTransparentComposition(true);
        SetBlur(_radius);
        target.SystemBackdrop = _effect;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root) { }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        SetTransparentComposition(false);
        target.SystemBackdrop = null;
        _effect?.Dispose();
        _host?.Dispose();
        _tint?.Dispose();
        _compositor?.Dispose();
        _effect = null;
        _host = null;
        _tint = null;
        _compositor = null;
        base.OnTargetDisconnected(target);
    }
}
