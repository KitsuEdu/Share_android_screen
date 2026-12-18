using System.Diagnostics;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Core.Services;

public sealed class PerformanceMonitor : IPerformanceMonitor
{
    public double CurrentProcessMemoryMb
    {
        get
        {
            using Process proc = Process.GetCurrentProcess();
            return Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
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
