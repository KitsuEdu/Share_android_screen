using System.Diagnostics;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Core.Services;

public sealed class PerformanceMonitor : IPerformanceMonitor
{
    private readonly object _cpuGate = new();
    private DateTime _lastCpuSampleUtc = DateTime.UtcNow;
    private TimeSpan _lastProcessorTime;
    private double _cachedCpuPercent;

    public PerformanceMonitor()
    {
        using Process proc = Process.GetCurrentProcess();
        _lastProcessorTime = proc.TotalProcessorTime;
    }

    public double CurrentProcessMemoryMb
    {
        get
        {
            using Process proc = Process.GetCurrentProcess();
            return Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
        }
    }

    public double CurrentProcessCpuPercent
    {
        get
        {
            lock (_cpuGate)
            {
                DateTime now = DateTime.UtcNow;
                double elapsedMs = (now - _lastCpuSampleUtc).TotalMilliseconds;
                if (elapsedMs < 350)
                {
                    return _cachedCpuPercent;
                }

                using Process proc = Process.GetCurrentProcess();
                TimeSpan currentProcTime = proc.TotalProcessorTime;
                double cpuDeltaMs = (currentProcTime - _lastProcessorTime).TotalMilliseconds;

                _lastProcessorTime = currentProcTime;
                _lastCpuSampleUtc = now;

                double pct = (cpuDeltaMs / (elapsedMs * Environment.ProcessorCount)) * 100.0;
                _cachedCpuPercent = Math.Round(Math.Clamp(pct, 0.0, 100.0), 1);
                return _cachedCpuPercent;
            }
        }
    }

    public double LastPingRttMs { get; private set; }
    public UsbBenchmarkResult? LastBenchmark { get; private set; }

    public void RecordPing(double rttMs)
    {
        LastPingRttMs = Math.Round(rttMs, 2);
    }

    public void RecordBenchmark(UsbBenchmarkResult result)
    {
        LastBenchmark = result;
    }
}
