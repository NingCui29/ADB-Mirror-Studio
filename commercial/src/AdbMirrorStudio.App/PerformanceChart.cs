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
    private readonly Canvas _cursor = new() { IsHitTestVisible = false };
    private IReadOnlyList<PerformanceSample> _samples = [];
    private IReadOnlyList<PerformanceMetric> _metrics = [];
    private TimeSpan _start;
    private double _seconds;
    private double _fpsMax;
    private Rect _plot;
    private PerformanceSample? _selected;
    private IReadOnlyDictionary<PerformanceMetric, PerformanceSample?>? _extremes;
    private double? _pointerX;
    private PerformanceSample? _hovered;

    public PerformanceChart()
    {
        Background = Brush(Colors.Transparent);
        Children.Add(_canvas);
        Children.Add(_cursor);
        SizeChanged += (_, _) => Draw();
        ActualThemeChanged += (_, _) => Draw();
        PointerMoved += (_, e) =>
        {
            var point = e.GetCurrentPoint(this).Position;
            UpdatePointer(_plot.Contains(point) ? point.X : null);
        };
        PointerExited += (_, _) => UpdatePointer(null);
        PointerCanceled += (_, _) => UpdatePointer(null);
        Unloaded += (_, _) => UpdatePointer(null);
    }

    public void Show(IReadOnlyList<PerformanceSample> samples, IReadOnlyList<PerformanceMetric> metrics,
        TimeSpan duration, PerformanceSample? selected, TimeSpan start = default,
        IReadOnlyDictionary<PerformanceMetric, PerformanceSample?>? extremes = null)
    {
        _samples = samples;
        _metrics = metrics;
        _seconds = Math.Max(1, duration.TotalSeconds);
        _start = start;
        _selected = selected;
        _extremes = extremes;
        Draw();
    }

    internal PerformanceSample? InspectSample(int index)
    {
        if (_samples.Count == 0) return null;
        _selected = _samples[Math.Clamp(index, 0, _samples.Count - 1)];
        DrawCursor();
        return _selected;
    }

    private void Draw()
    {
        _canvas.Children.Clear();
        _cursor.Children.Clear();
        _plot = default;
        if (_seconds <= 0 || ActualWidth <= 75 || ActualHeight <= 33) return;

        var dark = ActualTheme == ElementTheme.Dark;
        var secondary = Brush(dark ? ColorHelper.FromArgb(255, 165, 182, 199) : ColorHelper.FromArgb(255, 83, 103, 121));
        var grid = Brush(dark ? ColorHelper.FromArgb(255, 59, 75, 91) : ColorHelper.FromArgb(255, 205, 218, 230));
        var fps = _metrics.Contains(PerformanceMetric.Fps);
        var fpsColor = Brush(SignalColor(PerformanceMetric.Fps, dark));
        _fpsMax = fps ? Math.Max(60, Math.Ceiling((_samples.Max(sample => sample.Fps) ?? 0) / 30) * 30) : 60;
        const double left = 40;
        var width = ActualWidth - left - (fps ? 56 : 12);
        var height = ActualHeight - 33;
        if (width <= 10) return;
        _plot = new Rect(left, 10, width, height);

        var hasReadings = _metrics.Any(metric => _samples.Any(sample => sample.Value(metric).HasValue));
        for (var index = 0; index < 3; index++)
        {
            if (index == 1 && !hasReadings) continue;
            var y = _plot.Top + height * index / 2;
            AddLine(_canvas, left, y, _plot.Right, y, grid);
            var fraction = (2 - index) / 2d;
            if (fps)
                AddLabel($"{_fpsMax * fraction:0}{(index == 0 ? " FPS" : "")}", _plot.Right + 7, y - 8, fpsColor);
            if (!fps || _metrics.Count > 1)
                AddLabel($"{100 * fraction:0}{(index == 0 ? "%" : "")}", 0, y - 8, secondary);
        }
        var divisions = width >= 370 && _seconds >= 4 ? 4 : _seconds >= 2 && width >= 115 ? 2 : 1;
        for (var index = 0; index <= divisions; index++)
        {
            var label = PerformanceMetrics.TimeLabel(_start + TimeSpan.FromSeconds(_seconds * index / divisions));
            AddLabel(label, Math.Clamp(left + width * index / divisions - 12, 0, ActualWidth - 34), _plot.Bottom + 4, secondary);
        }

        foreach (var metric in _metrics) DrawSeries(metric);
        if (_extremes is not null)
        {
            foreach (var metric in _metrics)
                if (_extremes.TryGetValue(metric, out var extreme) && extreme?.Value(metric) is { } value)
                    Mark(_canvas, Position(extreme, metric, value), SeriesBrush(metric), 8);
        }

        if (!hasReadings)
        {
            var message = _metrics.Count switch
            {
                0 => "点击上方指标卡显示曲线",
                _ when _samples.Count == 0 => "开始检测后查看趋势",
                1 => _samples[^1].MissingReason(_metrics[0]),
                _ => "当前时段暂无有效数据"
            };
            AddLabel(message, left + 5, _plot.Top + height / 2 - 8, secondary, width - 10);
        }

        _hovered = HoveredSample();
        DrawCursor();
    }

    private void DrawSeries(PerformanceMetric metric)
    {
        var accent = SeriesBrush(metric);
        PointCollection? points = null;
        foreach (var sample in _samples)
        {
            if (sample.Value(metric) is not { } value)
            {
                Flush();
                continue;
            }
            points ??= new PointCollection();
            points.Add(Position(sample, metric, value));
        }
        Flush();

        void Flush()
        {
            if (points is { Count: 1 }) Mark(_canvas, points[0], accent, 4);
            else if (points is { Count: > 1 }) _canvas.Children.Add(new Polyline { Points = points, Stroke = accent, StrokeThickness = 2 });
            points = null;
        }
    }

    private double X(PerformanceSample sample) =>
        _plot.Left + _plot.Width * Math.Clamp((sample.Elapsed - _start).TotalSeconds / _seconds, 0, 1);

    private Point Position(PerformanceSample sample, PerformanceMetric metric, double value) =>
        new(X(sample), _plot.Bottom - _plot.Height * Math.Clamp(value / (metric == PerformanceMetric.Fps ? _fpsMax : 100), 0, 1));

    private void UpdatePointer(double? x)
    {
        if (_pointerX == x) return;
        _pointerX = x;
        var sample = HoveredSample();
        if (ReferenceEquals(sample, _hovered)) return;
        _hovered = sample;
        DrawCursor();
    }

    private PerformanceSample? HoveredSample()
    {
        if (_pointerX is not { } x || x < _plot.Left || x > _plot.Right || _plot.Width <= 0
            || _metrics.Count == 0 || _samples.Count == 0) return null;

        // Sample intervals can vary. Find the two samples bracketing the pointer in elapsed time.
        var time = _start + TimeSpan.FromSeconds((x - _plot.Left) * _seconds / _plot.Width);
        int low = 0, high = _samples.Count - 1;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_samples[mid].Elapsed < time) low = mid + 1;
            else high = mid;
        }
        if (low > 0 && time - _samples[low - 1].Elapsed <= _samples[low].Elapsed - time) low--;
        return _samples[low];
    }

    private void DrawCursor()
    {
        _cursor.Children.Clear();
        var sample = _hovered ?? _selected;
        if (_metrics.Count == 0)
        {
            AutomationProperties.SetName(this, "性能趋势，点击上方指标卡显示曲线");
            return;
        }
        var name = $"性能趋势，{string.Join("、", _metrics.Select(metric => metric.Label()))}";
        if (sample is null || _plot.Width <= 0)
        {
            AutomationProperties.SetName(this, name);
            return;
        }

        var x = X(sample);
        var dark = ActualTheme == ElementTheme.Dark;
        var guide = Brush(dark ? ColorHelper.FromArgb(255, 165, 182, 199) : ColorHelper.FromArgb(255, 83, 103, 121));
        AddLine(_cursor, x, _plot.Top, x, _plot.Bottom, guide);
        foreach (var metric in _metrics)
        {
            if (sample.Value(metric) is { } value)
                Mark(_cursor, Position(sample, metric, value), SeriesBrush(metric), 6);
        }
        if (_hovered is not null) ShowReadout(sample, x, dark);
        AutomationProperties.SetName(this, $"{name}，{SampleDetail(sample)}");
    }

    private void ShowReadout(PerformanceSample sample, double x, bool dark)
    {
        // Sort by the plotted height on each axis. Keep hidden readings and gaps below visible points.
        double RowPosition(PerformanceMetric metric)
        {
            if (sample.Value(metric) is not { } value) return double.PositiveInfinity;
            return _metrics.Contains(metric) ? Position(sample, metric, value).Y : _plot.Bottom + 1;
        }

        var rows = new StackPanel { Spacing = 3 };
        rows.Children.Add(new TextBlock { Text = PerformanceMetrics.TimeLabel(sample.Elapsed), FontSize = 12, FontFamily = new FontFamily("Consolas") });
        foreach (var metric in PerformanceMetrics.All.OrderBy(RowPosition))
        {
            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = metric.Label(), Foreground = SeriesBrush(metric), FontSize = 12 });
            var reading = new TextBlock { Text = Reading(sample, metric), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(reading, 1);
            row.Children.Add(reading);
            rows.Children.Add(row);
        }
        var tip = new Border
        {
            Background = Brush(dark ? ColorHelper.FromArgb(249, 25, 33, 43) : ColorHelper.FromArgb(249, 250, 252, 255)),
            BorderBrush = Brush(dark ? ColorHelper.FromArgb(255, 85, 101, 119) : ColorHelper.FromArgb(255, 184, 200, 216)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7),
            Child = rows, MaxWidth = ActualWidth
        };
        _cursor.Children.Add(tip);
        tip.Measure(new Size(ActualWidth, ActualHeight));
        var width = tip.DesiredSize.Width;
        var left = x + width + 12 <= ActualWidth ? x + 12 : x - width - 12;
        Canvas.SetLeft(tip, Math.Clamp(left, 0, Math.Max(0, ActualWidth - width)));
        Canvas.SetTop(tip, Math.Max(0, _plot.Top + (_plot.Height - tip.DesiredSize.Height) / 2));
    }

    private static string Reading(PerformanceSample sample, PerformanceMetric metric) =>
        metric == PerformanceMetric.Fps ? sample.Fps?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? "—"
            : metric.Format(sample.Value(metric));

    internal static string SampleDetail(PerformanceSample sample) => PerformanceMetrics.TimeLabel(sample.Elapsed) + " · " +
        string.Join(" · ", PerformanceMetrics.All.Select(metric => $"{metric.Label()} {Reading(sample, metric)}"));

    private SolidColorBrush SeriesBrush(PerformanceMetric metric) =>
        Brush(SignalColor(metric, ActualTheme == ElementTheme.Dark));

    internal static Windows.UI.Color SignalColor(PerformanceMetric metric, bool dark, byte alpha = 255)
    {
        var rgb = metric switch
        {
            PerformanceMetric.Cpu => dark ? 0x8CBDF6 : 0x2B66AD,
            PerformanceMetric.Gpu => dark ? 0xB8ABFA : 0x5F53B7,
            PerformanceMetric.Ddr => dark ? 0xE4BD6E : 0x886018,
            PerformanceMetric.Memory => dark ? 0x89DABE : 0x147A64,
            PerformanceMetric.Fps => dark ? 0xFF8383 : 0xBD3535,
            _ => throw new ArgumentOutOfRangeException(nameof(metric))
        };
        return ColorHelper.FromArgb(alpha, (byte)(rgb >> 16), (byte)((rgb >> 8) & 255), (byte)(rgb & 255));
    }

    private static SolidColorBrush Brush(Windows.UI.Color color) => new(color);

    private static void AddLine(Canvas canvas, double x1, double y1, double x2, double y2, Brush color) => canvas.Children.Add(new Line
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

    private static void Mark(Canvas canvas, Point point, Brush color, double size)
    {
        var marker = new Ellipse { Width = size, Height = size, Fill = color };
        Canvas.SetLeft(marker, point.X - size / 2);
        Canvas.SetTop(marker, point.Y - size / 2);
        canvas.Children.Add(marker);
    }
}
