using AdbMirrorStudio.Domain.Devices;

namespace AdbMirrorStudio.Application.Devices;

public sealed record DevicePerformanceReading(
    double? CpuUsagePercent,
    double? CpuAveragePercent,
    double? GpuUsagePercent,
    double? GpuAveragePercent,
    double? MemoryUsagePercent,
    double? MemoryAveragePercent,
    double? DdrUsagePercent,
    double? DdrAveragePercent,
    int CpuSampleCount,
    int GpuSampleCount,
    int MemorySampleCount,
    int DdrSampleCount,
    DateTimeOffset SampledAt,
    string? GpuSource,
    string? DdrSource);

public sealed class DevicePerformanceWindow(TimeSpan window)
{
    private readonly Queue<(DateTimeOffset Time, double? Cpu, double? Gpu, double? Memory, double? Ddr)> _samples = new();
    private DevicePerformanceCounters? _previous;

    public DevicePerformanceReading Add(DevicePerformanceCounters counters, DateTimeOffset sampledAt)
    {
        double? cpu = null;
        if (counters.CpuAvailable && _previous is not null)
        {
            var totalDelta = counters.CpuTotalTicks - _previous.CpuTotalTicks;
            var idleDelta = counters.CpuIdleTicks - _previous.CpuIdleTicks;
            if (totalDelta > 0 && idleDelta >= 0 && idleDelta <= totalDelta)
            {
                cpu = Math.Clamp(100d * (totalDelta - idleDelta) / totalDelta, 0d, 100d);
            }
        }
        _previous = counters.CpuAvailable ? counters : null;

        double? memory = null;
        if (counters.MemoryTotalKilobytes is { } total && total > 0
            && counters.MemoryAvailableKilobytes is { } available
            && available >= 0 && available <= total)
        {
            memory = 100d * (total - available) / total;
        }

        _samples.Enqueue((sampledAt, cpu, counters.GpuUsagePercent, memory, counters.DdrUsagePercent));
        while (_samples.Count > 0 && sampledAt - _samples.Peek().Time > window)
            _samples.Dequeue();

        var cpuSamples = _samples.Where(sample => sample.Cpu.HasValue).Select(sample => sample.Cpu!.Value).ToArray();
        var gpuSamples = _samples.Where(sample => sample.Gpu.HasValue).Select(sample => sample.Gpu!.Value).ToArray();
        var memorySamples = _samples.Where(sample => sample.Memory.HasValue).Select(sample => sample.Memory!.Value).ToArray();
        var ddrSamples = _samples.Where(sample => sample.Ddr.HasValue).Select(sample => sample.Ddr!.Value).ToArray();
        return new DevicePerformanceReading(
            cpu,
            cpuSamples.Length == 0 ? null : cpuSamples.Average(),
            counters.GpuUsagePercent,
            gpuSamples.Length == 0 ? null : gpuSamples.Average(),
            memory,
            memorySamples.Length == 0 ? null : memorySamples.Average(),
            counters.DdrUsagePercent,
            ddrSamples.Length == 0 ? null : ddrSamples.Average(),
            cpuSamples.Length,
            gpuSamples.Length,
            memorySamples.Length,
            ddrSamples.Length,
            sampledAt,
            counters.GpuSource,
            counters.DdrSource);
    }
}
