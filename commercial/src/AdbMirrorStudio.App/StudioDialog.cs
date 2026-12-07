using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AdbMirrorStudio.App;

internal sealed class StudioDialog : ContentDialog
{
    private readonly Border? _sceneScrim;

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
                Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Colors.Transparent);
                int amount = StudioPopupMaterial.Amount(window);
                Background = StudioPopupMaterial.Create(amount, dark, hasScrim: true);
                // Keep the dialog transparent while controlling contrast on the scene behind it.
                if (amount > 50)
                {
                    var scrim = MainWindow.OpaqueCanvas(dark);
                    scrim.A = (byte)Math.Round((amount - 50) * 4.6);
                    _sceneScrim = new Border { Background = new SolidColorBrush(scrim), IsHitTestVisible = false };
                }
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
        bool isPicker = picker?.Name == "DevicePickerContent";
        void FitWidth()
        {
            double width = Math.Min(isPicker ? 640d : 405d, Math.Max(1d, root.Size.Width - 25d));
            if (isPicker) picker!.Width = Math.Max(1d, width - 2 * StudioPopupMaterial.Insets.Left - 2);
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
        var scene = root.Content as Grid;
        void Resize(XamlRoot sender, XamlRootChangedEventArgs args) => FitWidth();
        try
        {
            FitWidth();
            root.Changed += Resize;
            if (_sceneScrim is not null && scene is not null)
            {
                Grid.SetRowSpan(_sceneScrim, Math.Max(1, scene.RowDefinitions.Count));
                scene.Children.Add(_sceneScrim);
            }
            return await PresentAsync();
        }
        finally
        {
            root.Changed -= Resize;
            if (_sceneScrim is not null) scene?.Children.Remove(_sceneScrim);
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
            style.Setters.Add(new Setter(Control.BackgroundProperty, Create(Amount(window), window.UsesDarkColors)));
        return style;
    }

    public static Windows.UI.Color Fill(bool dark) => dark
        ? ColorHelper.FromArgb(255, 29, 43, 49)
        : ColorHelper.FromArgb(255, 246, 251, 252);

    // Regular glass is reserved for transient UI with labels and controls.
    internal static byte OverlayAlpha(int transparency) =>
        (byte)Math.Round(255 * Math.Max(0.72, 1 - transparency / 100d));

    public static Brush Create(int transparency, bool dark, bool hasScrim = false)
    {
        if (transparency == 0) return new SolidColorBrush(MainWindow.OpaqueCanvas(dark));
        var brush = new StudioBlurBrush { FallbackColor = MainWindow.OpaqueCanvas(dark) };
        var tint = Fill(dark);
        tint.A = hasScrim ? (byte)Math.Round(255 * (1 - transparency / 100d)) : OverlayAlpha(transparency);
        brush.Configure((Microsoft.UI.Xaml.Application.Current as App)?.MainWindow?.GlassBlur ?? 40, tint);
        return brush;
    }
}
