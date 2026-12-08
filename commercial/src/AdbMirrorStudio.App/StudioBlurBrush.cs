using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;

namespace AdbMirrorStudio.App;

// Apply the same per-pixel transfer to both composition APIs. The RGB
// channels share one slope, preserving hue. Alpha and user tint stay separate.
internal static class GlassToneMap
{
    internal static LinearTransferEffect Protect(Windows.Graphics.Effects.IGraphicsEffectSource source, bool dark)
    {
        const float slope = 0.34f;
        float offset = dark ? 0f : 0.66f;
        return new LinearTransferEffect
        {
            Source = new SaturationEffect { Source = source, Saturation = 1.35f },
            RedSlope = slope, GreenSlope = slope, BlueSlope = slope,
            RedOffset = offset, GreenOffset = offset, BlueOffset = offset,
            AlphaDisable = true, ClampOutput = true
        };
    }
}

public sealed partial class StudioBlurBrush : XamlCompositionBrushBase
{
    private CompositionEffectBrush? _effect;
    private CompositionBackdropBrush? _source;
    private CompositionColorBrush? _tint;
    private float _radius;
    private MainWindow? _window;
    private Windows.UI.Color _color;

    private void RefreshMaterial()
    {
        var window = _window;
        _color = FallbackColor;
        _radius = 0;
        if (window is { UsesGlass: true, SystemEffectsEnabled: true })
        {
            _color = MainWindow.OpaqueCanvas(window.UsesDarkColors);
            _color.A = StudioPopupMaterial.OverlayAlpha(window.GlassTransparency);
            _radius = window.GlassBlur;
        }
        if (_tint is not null) _tint.Color = _color;
        _effect?.Properties.InsertScalar("Blur.BlurAmount", _radius);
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
        // a partially transparent blur. Only the blurred result is tone mapped.
        bool dark = FallbackColor.R < 128;
        var backing = MainWindow.OpaqueCanvas(dark);
        var sample = new CompositionEffectSourceParameter("Source");
        var blur = new GaussianBlurEffect
        {
            Name = "Blur", BlurAmount = _radius, BorderMode = EffectBorderMode.Hard,
            Source = new CompositeEffect
            {
                Sources = { new ColorSourceEffect { Color = backing }, sample }
            }
        };
        var overlay = new CompositeEffect
        {
            Sources = { GlassToneMap.Protect(blur, dark), new CompositionEffectSourceParameter("Tint") }
        };
        using var factory = compositor.CreateEffectFactory(overlay, new[] { "Blur.BlurAmount" });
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
