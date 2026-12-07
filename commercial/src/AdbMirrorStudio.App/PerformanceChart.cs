using AdbMirrorStudio.Application.Devices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace AdbMirrorStudio.App;

public sealed class PerformanceChart : Grid
{
    private readonly Canvas _canvas = new();
    private IReadOnlyList<PerformanceSample> _samples = [];
    private PerformanceMetric _metric;
    private TimeSpan _duration;
    private TimeSpan _start;
    private PerformanceSample? _selected;
    private PerformanceSample? _extreme;
    private bool _timeAxis = true;

    public PerformanceChart()
    {
        Children.Add(_canvas);
        SizeChanged += (_, _) => Draw();
        ActualThemeChanged += (_, _) => Draw();
    }

    public void Show(IReadOnlyList<PerformanceSample> samples, PerformanceMetric metric, TimeSpan duration,
        PerformanceSample? selected = null, PerformanceSample? extreme = null, bool timeAxis = true, TimeSpan start = default)
    {
        _samples = samples;
        _metric = metric;
        _duration = duration;
        _start = start;
        _selected = selected;
        _extreme = extreme;
        _timeAxis = timeAxis;
        Draw();
    }

    private void Draw()
    {
        _canvas.Children.Clear();
        if (ActualWidth <= 75 || ActualHeight <= 30) return;

        var dark = ActualTheme == ElementTheme.Dark;
        var secondary = Brush(dark ? ColorHelper.FromArgb(255, 165, 182, 199) : ColorHelper.FromArgb(255, 83, 103, 121));
        var grid = Brush(dark ? ColorHelper.FromArgb(255, 59, 75, 91) : ColorHelper.FromArgb(255, 205, 218, 230));
        var accent = Brush(SignalColor(_metric, dark));
        const double left = 40, top = 10;
        var width = ActualWidth - left - 12;
        var height = ActualHeight - top - (_timeAxis ? 23 : 9);
        var seconds = Math.Max(1, _duration.TotalSeconds);
        var peak = _samples.MaxBy(sample => sample.Value(_metric))?.Value(_metric) ?? 0;
        var max = _metric == PerformanceMetric.Fps ? Math.Max(60, Math.Ceiling(peak / 30) * 30) : 100;

        var hasReadings = _samples.Any(sample => sample.Value(_metric).HasValue);
        for (var index = 0; index < 3; index++)
        {
            if (index == 1 && !hasReadings) continue;
            var y = top + height * index / 2;
            AddLine(left, y, left + width, y, grid);
            var suffix = index == 0 ? (_metric == PerformanceMetric.Fps ? " FPS" : "%") : string.Empty;
            AddLabel($"{max * (2 - index) / 2:0}{suffix}", 0, y - 8, secondary);
        }
        if (_timeAxis)
        {
            var divisions = width >= 370 && seconds >= 4 ? 4 : seconds >= 2 && width >= 115 ? 2 : 1;
            for (var index = 0; index <= divisions; index++)
            {
                var label = PerformanceMetrics.TimeLabel(_start + TimeSpan.FromSeconds(seconds * index / divisions));
                AddLabel(label, Math.Clamp(left + width * index / divisions - 12, 0, ActualWidth - 34), top + height + 4, secondary);
            }
        }

        PointCollection? points = null;
        foreach (var sample in _samples)
        {
            if (sample.Value(_metric) is not { } value)
            {
                Flush();
                continue;
            }
            points ??= new PointCollection();
            points.Add(Position(sample, value));
        }
        Flush();

        if (_selected is { } selection)
        {
            var x = Position(selection, 0).X;
            AddLine(x, top, x, top + height, secondary);
            if (selection.Value(_metric) is { } value) Mark(Position(selection, value), secondary, 6);
        }
        if (_extreme is { } extreme && extreme.Value(_metric) is { } extremeValue)
            Mark(Position(extreme, extremeValue), accent, 7);

        if (!hasReadings)
        {
            var message = _samples.LastOrDefault()?.MissingReason(_metric) ?? "开始检测后查看趋势";
            AddLabel(message, left + 5, top + height / 2 - 8, secondary, width - 10);
        }
        var detail = _selected is null ? string.Empty : $"，{PerformanceMetrics.TimeLabel(_selected.Elapsed)}，" +
            (_selected.Value(_metric) is { } selectedValue ? _metric.Format(selectedValue) : _selected.MissingReason(_metric));
        AutomationProperties.SetName(this, $"{_metric.Label()}全程趋势{detail}");

        Point Position(PerformanceSample sample, double value) => new(left + width * Math.Clamp((sample.Elapsed - _start).TotalSeconds / seconds, 0, 1),
            top + height * (1 - Math.Clamp(value / max, 0, 1)));

        void Flush()
        {
            if (points is { Count: 1 }) Mark(points[0], accent, 4);
            else if (points is { Count: > 1 }) _canvas.Children.Add(new Polyline { Points = points, Stroke = accent, StrokeThickness = 2 });
            points = null;
        }
    }

    internal static Windows.UI.Color SignalColor(PerformanceMetric metric, bool dark, byte alpha = 255)
    {
        var rgb = metric switch
        {
            PerformanceMetric.Cpu => dark ? 0x89DABE : 0x147A64,
            PerformanceMetric.Gpu => dark ? 0xB8ABFA : 0x5F53B7,
            PerformanceMetric.Ddr => dark ? 0xE4BD6E : 0x886018,
            PerformanceMetric.Memory => dark ? 0x8CBDF6 : 0x2B66AD,
            PerformanceMetric.Fps => dark ? 0xEFA4C7 : 0xA54069,
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
        return ColorHelper.FromArgb(alpha, (byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255));
    }

    private static SolidColorBrush Brush(Windows.UI.Color color) => new(color);

    private void AddLine(double x1, double y1, double x2, double y2, Brush color) => _canvas.Children.Add(new Line
    {
        X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = color, StrokeThickness = 1
    });

    private void AddLabel(string text, double x, double y, Brush color, double maxWidth = double.PositiveInfinity)
    {
        var label = new TextBlock { Text = text, Foreground = color, FontSize = 11, MaxWidth = maxWidth, TextTrimming = TextTrimming.CharacterEllipsis };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        _canvas.Children.Add(label);
    }

    private void Mark(Point point, Brush color, double size)
    {
        var marker = new Ellipse { Width = size, Height = size, Fill = color };
        Canvas.SetLeft(marker, point.X - size / 2);
        Canvas.SetTop(marker, point.Y - size / 2);
        _canvas.Children.Add(marker);
    }
}
