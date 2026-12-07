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
    private int _radius;
    private bool _configured;
    private Windows.UI.Color _color;

    public void Configure(int radius, Windows.UI.Color color)
    {
        _configured = true;
        _radius = radius;
        _color = color;
        if (_tint is not null) _tint.Color = color;
        _effect?.Properties.InsertScalar("Blur.BlurAmount", radius);
        float remaining = 1f - Math.Clamp(radius, 0, 40) / 40f;
        _effect?.Properties.InsertScalar("Strength.Opacity", 1f - remaining * remaining);
        if (CompositionBrush is null) CompositionBrush = _effect;
    }

    protected override void OnConnected()
    {
        if (_tint is not null) return;
        if (!_configured) _color = FallbackColor;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        _source = compositor.CreateBackdropBrush();
        _tint = compositor.CreateColorBrush(_color);
        // XAML panels over a transparent window can contain fractional alpha.
        // Flatten the sampled layer before blurring so the original sharp
        // controls do not show through the blurred result a second time.
        var baseColor = _color;
        baseColor.A = 255;
        var scene = new CompositeEffect
        {
            Sources = { new ColorSourceEffect { Color = baseColor }, new CompositionEffectSourceParameter("Source") }
        };
        var blur = new GaussianBlurEffect
        {
            Name = "Blur", BlurAmount = _radius, BorderMode = EffectBorderMode.Hard,
            Source = scene
        };
        var strength = new OpacityEffect { Name = "Strength", Source = blur };
        var overlay = new CompositeEffect
        {
            Sources = { strength, new CompositionEffectSourceParameter("Tint") }
        };
        using var factory = compositor.CreateEffectFactory(overlay, new[] { "Blur.BlurAmount", "Strength.Opacity" });
        _effect = factory.CreateBrush();
        _effect.SetSourceParameter("Source", _source);
        _effect.SetSourceParameter("Tint", _tint);
        Configure(_radius, _color);
    }

    protected override void OnDisconnected()
    {
        CompositionBrush = null;
        _effect?.Dispose();
        _source?.Dispose();
        _tint?.Dispose();
        _effect = null;
        _source = null;
        _tint = null;
    }
}
