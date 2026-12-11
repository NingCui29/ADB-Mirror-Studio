using System.Globalization;

namespace AdbMirrorStudio.Application.Devices;

public static class PerformanceReportExport
{
    public static string Markdown(DevicePerformanceReport report)
    {
        var device = report.Target;
        var lines = new List<string>
        {
            "# 性能检测报告", "",
            $"- 设备：{device.Model}（{device.Serial}）",
            $"- 系统：Android {report.Platform?.AndroidVersion ?? "—"} / API {report.Platform?.ApiLevel ?? "—"}",
            $"- 场景：{device.Scenario} · {device.Connection} · 开始时镜像{(device.Mirroring ? "开启" : "关闭")}",
            $"- 开始：{report.StartedAt:yyyy-MM-dd HH:mm:ss zzz}",
            $"- 结束：{report.EndedAt:yyyy-MM-dd HH:mm:ss zzz} · {report.EndReason}",
            $"- 实际时长：{PerformanceMetrics.TimeLabel(report.Elapsed)} · {report.Samples.Count} 轮 · 计划间隔约 2 秒",
            $"- FPS 来源：{report.FpsSource()}，使用相邻采样的新增帧数与实际间隔。",
            "", "## 检测总结", "", report.Summary(), report.TemperatureSummary(),
            "", "## 全程统计", "", "| 指标 | 平均 | 最低采样 | 峰值 | 有效 / 总轮次 |", "|---|---:|---:|---:|---:|"
        };
        foreach (var metric in PerformanceMetrics.All.Where(metric => metric != PerformanceMetric.Fps))
            AddRow(metric.Label(), metric, report.Samples);
        var frames = report.ForegroundFrameSegments().ToArray();
        if (frames.Length == 0) AddRow(report.UsesDisplayFps ? "FPS · 主屏" : "FPS", PerformanceMetric.Fps, report.Samples);
        foreach (var segment in frames)
        {
            var first = segment.First();
            AddRow($"FPS · {first.Package} {first.AppVersion} · {PerformanceMetrics.TimeLabel(first.Elapsed)}–{PerformanceMetrics.TimeLabel(segment.Last().Elapsed)}",
                PerformanceMetric.Fps, segment);
        }
        var apps = report.Samples.Where(sample => sample.Package is not null)
            .Select(sample => $"{sample.Package} {sample.AppVersion} · {sample.Activity}").Distinct();
        lines.AddRange(["", "## 前台应用", ""]);
        lines.AddRange(apps.Select(app => $"- {app}"));
        lines.AddRange(["", "## 缺失原因", ""]);
        foreach (var group in report.Samples.SelectMany(sample => sample.Gaps.Select(gap => (sample, gap))).GroupBy(item => item.gap))
            lines.Add($"- {group.Key.Scope}：{group.Key.Reason} · {group.Count()} 轮 · {string.Join("、", group.Select(item => PerformanceMetrics.TimeLabel(item.sample.Elapsed)))}");

        return string.Join(Environment.NewLine, lines);

        void AddRow(string label, PerformanceMetric metric, IEnumerable<PerformanceSample> series)
        {
            var statistics = PerformanceStatistics.Calculate(series, metric);
            lines.Add($"| {label.Replace("|", "\\|").ReplaceLineEndings(" ")} | {metric.Format(statistics.Average)} | {metric.Format(statistics.Minimum?.Value(metric))} | {metric.Format(statistics.Maximum?.Value(metric))} | {statistics.Count} / {series.Count()} |");
        }
    }

    public static string Csv(DevicePerformanceReport report)
    {
        var lines = new List<string>
        {
            "秒,CPU(%),GPU(%),DDR带宽(%),内存(%),FPS,有效帧数,FPS间隔(秒),CPU温度(°C),GPU温度(°C),DDR频率(Hz),前台应用,前台窗口,应用版本,FPS分段,缺失原因,设备,设备标识,Android,API,场景,连接方式,开始时镜像,开始时间,结束时间,结束原因,FPS来源"
        };
        foreach (var sample in report.Samples)
        {
            var values = new List<string> { Number(sample.Elapsed.TotalSeconds) };
            values.AddRange(PerformanceMetrics.All.Select(metric => Number(sample.Value(metric))));
            values.AddRange([
                sample.NewFrames?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Number(sample.FrameIntervalSeconds),
                Number(sample.Counters?.CpuTemperatureCelsius), Number(sample.Counters?.GpuTemperatureCelsius),
                sample.Counters?.DdrFrequencyHertz?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Cell(sample.Package), Cell(sample.Activity), Cell(sample.AppVersion), sample.FrameSegment.ToString(CultureInfo.InvariantCulture),
                Cell(string.Join(" / ", sample.Gaps.Select(gap => $"{gap.Scope} {gap.Reason}"))),
                Cell(report.Target.Model), Cell(report.Target.Serial), Cell(report.Platform?.AndroidVersion), Cell(report.Platform?.ApiLevel),
                Cell(report.Target.Scenario), Cell(report.Target.Connection), report.Target.Mirroring ? "开启" : "关闭",
                Cell(report.StartedAt.ToString("O", CultureInfo.InvariantCulture)), Cell(report.EndedAt.ToString("O", CultureInfo.InvariantCulture)),
                Cell(report.EndReason), Cell(report.FpsSource())
            ]);
            lines.Add(string.Join(',', values));
        }
        return string.Join(Environment.NewLine, lines);

        static string Number(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;

        static string Cell(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.TrimStart() is [('=' or '+' or '-' or '@'), ..]) text = "'" + text;
            return '"' + text.Replace("\"", "\"\"") + '"';
        }
    }
}
