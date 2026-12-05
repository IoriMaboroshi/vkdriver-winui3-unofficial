using System.Diagnostics;

namespace VkDriver.App.Services;

/// <summary>
/// Lightweight CPU / memory sampler for the receiver screen. GPU load is left
/// at zero unless a provider is registered, to avoid pulling in a heavy
/// hardware library by default.
/// </summary>
public sealed class SystemMonitor
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private TimeSpan _lastCpu;
    private int _cpu;
    private int _mem;

    public Func<int>? GpuProvider { get; set; }

    public int Cpu => _cpu;
    public int Gpu => GpuProvider?.Invoke() ?? 0;
    public int Memory => _mem;

    public void Sample()
    {
        var proc = Process.GetCurrentProcess();
        var cpu = new TimeSpan(0, 0, 0, 0, (int)proc.TotalProcessorTime.TotalMilliseconds);
        var elapsed = _sw.Elapsed;
        var delta = (cpu - _lastCpu).TotalMilliseconds;
        _lastCpu = cpu;
        _sw.Restart();

        _cpu = (int)Math.Clamp(delta / (elapsed.TotalMilliseconds * Environment.ProcessorCount) * 100, 0, 100);

        proc.Refresh();
        var totalMb = GetTotalMemoryMb();
        var usedMb = GetUsedMemoryMb();
        _mem = totalMb > 0 ? (int)Math.Clamp((double)usedMb / totalMb * 100, 0, 100) : 0;
    }

    private static long GetTotalMemoryMb()
    {
        try
        {
            using var gc = Process.GetCurrentProcess();
            // Use the performance counter-free GC approach for a stable number.
            return (long)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024);
        }
        catch { return 0; }
    }

    private static long GetUsedMemoryMb()
    {
        try { return (long)(Process.GetCurrentProcess().WorkingSet64 / 1024 / 1024); }
        catch { return 0; }
    }
}
