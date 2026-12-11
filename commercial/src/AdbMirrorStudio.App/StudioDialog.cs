using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AdbMirrorStudio.App;

internal sealed class StudioDialog : ContentDialog
{

    public StudioDialog()
    {
        CornerRadius = StudioPopupMaterial.Radius;
        Resources["ContentDialogPadding"] = StudioPopupMaterial.Insets;
        Resources["ContentDialogTitleMargin"] = new Thickness(0, 0, 0, 9);
        Resources["ContentDialogCommandSpaceMargin"] = new Thickness(0, 14, 0, 0);
        if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: { } window })
        {
            bool dark = window.UsesDarkColors;
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            if (window.UsesGlass)
            {
                // Let the backdrop cover both the content and command rows of the WinUI template.
                Resources["ContentDialogSmokeFill"] = new SolidColorBrush(ColorHelper.FromArgb(32, 0, 0, 0));
                Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Colors.Transparent);
                Background = StudioPopupMaterial.Create(dark);
            }
        }
    }
    // Reserve the root before dialog presentation can yield.
    private static readonly Dictionary<XamlRoot, StudioDialog> Active = new();

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // CommandSpace repeats the parent brush at a different scale in the WinUI template.
        if (Background is StudioBlurBrush && GetTemplateChild("CommandSpace") is Grid commands)
            commands.Background = new SolidColorBrush(Colors.Transparent);
    }
    private bool _dismissed;
    private bool _presented;

    internal static bool IsActive(XamlRoot root) => Active.ContainsKey(root);

    internal static void Dismiss(XamlRoot root)
    {
        if (!Active.TryGetValue(root, out var current)) return;
        current._dismissed = true;
        if (current._presented) current.Hide();
    }

    public new async Task<ContentDialogResult> ShowAsync()
    {
        if (XamlRoot is not { } root || !Active.TryAdd(root, this)) return ContentDialogResult.None;
        var picker = Content as FrameworkElement;
        double? pickerWidth = picker switch
        {
            DevicePathPicker => 724d,
            { Name: "DevicePickerContent" } => 640d,
            _ => null
        };
        void FitWidth()
        {
            double width = Math.Min(pickerWidth ?? 405d, Math.Max(1d, root.Size.Width - 25d));
            if (pickerWidth.HasValue) picker!.Width = Math.Max(1d, width - 2 * StudioPopupMaterial.Insets.Left - 2);
            if (picker is DevicePathPicker paths) paths.FitLayout(root.Size.Height);
            if (GetTemplateChild("BackgroundElement") is FrameworkElement surface)
            {
                surface.MinWidth = 0;
                surface.MaxWidth = width;
                surface.MinWidth = width;
            }
            else
            {
                Resources["ContentDialogMinWidth"] = width;
                Resources["ContentDialogMaxWidth"] = width;
            }
        }
        void Resize(XamlRoot sender, XamlRootChangedEventArgs args) => FitWidth();
        try
        {
            FitWidth();
            root.Changed += Resize;
            return await PresentAsync();
        }
        finally
        {
            root.Changed -= Resize;
            _presented = false;
            Active.Remove(root);
        }
    }

    private async Task<ContentDialogResult> PresentAsync()
    {
        if (_dismissed || XamlRoot is null) return ContentDialogResult.None;
        _presented = true;
        return await base.ShowAsync();
    }

}

internal static class StudioPopupMaterial
{
    internal static CornerRadius Radius => new(12);
    internal static Thickness Insets => new(14);
    internal static int Amount(MainWindow window) => window.SystemEffectsEnabled ? window.GlassTransparency : 0;

    internal static Style PresenterStyle(Type presenter, MainWindow window)
    {
        var style = new Style(presenter);
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, Radius));
        if (presenter == typeof(FlyoutPresenter))
            style.Setters.Add(new Setter(Control.PaddingProperty, Insets));
        if (window.UsesGlass)
            style.Setters.Add(new Setter(Control.BackgroundProperty, Create(window.UsesDarkColors)));
        return style;
    }

    internal static byte OverlayAlpha(int transparency) =>
        (byte)Math.Round(255 * (1 - transparency / 100d));

    public static Brush Create(bool dark) =>
        new StudioBlurBrush { FallbackColor = MainWindow.OpaqueCanvas(dark) };
}
