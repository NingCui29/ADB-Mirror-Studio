using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AdbMirrorStudio.App;

internal sealed class StudioDialog : ContentDialog
{
    public StudioDialog()
    {
        CornerRadius = new CornerRadius(14);
        if (Microsoft.UI.Xaml.Application.Current is App { MainWindow: { } window })
        {
            RequestedTheme = window.Appearance == "Dark" ? ElementTheme.Dark : ElementTheme.Light;
            if (window.Appearance == "Glass")
                Background = StudioPopupMaterial.Create(window.ReduceGlassTransparency);
        }
    }
}

internal static class StudioPopupMaterial
{
    private static readonly Windows.UI.Color GlassFill = ColorHelper.FromArgb(255, 245, 248, 252);

    // Regular glass is reserved for transient UI with labels and controls.
    public static Brush Create(bool reduced) => reduced
        ? new SolidColorBrush(GlassFill)
        : new AcrylicBrush
        {
            TintColor = GlassFill,
            TintOpacity = .32,
            TintLuminosityOpacity = .75,
            FallbackColor = GlassFill
        };
}
