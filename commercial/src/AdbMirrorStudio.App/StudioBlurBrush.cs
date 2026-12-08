using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;

namespace AdbMirrorStudio.App;

public sealed partial class StudioBlurBrush : XamlCompositionBrushBase
{
    private CompositionEffectBrush? _effect;
    private CompositionBackdropBrush? _source;
    private CompositionColorBrush? _tint;
    private MainWindow? _window;
    private Windows.UI.Color _color;

    private void RefreshMaterial()
    {
        var window = _window;
        _color = FallbackColor;
        if (window is { UsesGlass: true, SystemEffectsEnabled: true })
        {
            _color = MainWindow.OpaqueCanvas(window.UsesDarkColors);
            _color.A = StudioPopupMaterial.OverlayAlpha(window.GlassTransparency);
        }
        if (_tint is not null) _tint.Color = _color;
    }

    protected override void OnConnected()
    {
        if (_tint is not null) return;
        _window = (Microsoft.UI.Xaml.Application.Current as App)?.MainWindow;
        RefreshMaterial();
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        _source = compositor.CreateBackdropBrush();
        _tint = compositor.CreateColorBrush(_color);
        // An opaque scene prevents the original sharp labels showing through
        // a partially transparent blur. The tint is composited after the blur.
        bool dark = FallbackColor.R < 128;
        var backing = MainWindow.OpaqueCanvas(dark);
        var sample = new CompositionEffectSourceParameter("Source");
        var blur = new GaussianBlurEffect
        {
            BlurAmount = 16, BorderMode = EffectBorderMode.Hard,
            Source = new CompositeEffect
            {
                Sources = { new ColorSourceEffect { Color = backing }, sample }
            }
        };
        var overlay = new CompositeEffect
        {
            Sources = { blur, new CompositionEffectSourceParameter("Tint") }
        };
        using var factory = compositor.CreateEffectFactory(overlay);
        _effect = factory.CreateBrush();
        _effect.SetSourceParameter("Source", _source);
        _effect.SetSourceParameter("Tint", _tint);
        CompositionBrush = _effect;
        if (_window is not null) _window.AppearanceChanged += RefreshMaterial;
    }

    protected override void OnDisconnected()
    {
        if (_window is not null) _window.AppearanceChanged -= RefreshMaterial;
        _window = null;
        CompositionBrush = null;
        _effect?.Dispose();
        _source?.Dispose();
        _tint?.Dispose();
        _effect = null;
        _source = null;
        _tint = null;
    }
}
