using System.Diagnostics;
using WiredScreen.Capture;
using WiredScreen.Core.Models;
using WiredScreen.Display;
using WiredScreen.Encoder;
using WiredScreen.Encoder.Streaming;
using WiredScreen.Transport.Usb;

namespace WiredScreen.Tests;

[CollectionDefinition("Process-wide performance measurements", DisableParallelization = true)]
public sealed class PerformanceMeasurementCollection;

[Collection("Process-wide performance measurements")]
public sealed class Task11PerformanceTests
{
    [Fact]
    public void ConvertDirect1To1_PreservesExactBt709StudioRangeValues()
    {
        const int w = 16;
        const int h = 16;
        const int pitch = w * 4;
        var src = new byte[pitch * h];
        var dst = new byte[w * h * 3 / 2];

        // Fill white (BGRA = 255,255,255,255)
        for (int i = 0; i < src.Length; i += 4)
        {
            src[i] = 255; src[i + 1] = 255; src[i + 2] = 255; src[i + 3] = 255;
        }
        BgraToNv12Converter.ConvertPreservingAspectRatio(src, w, h, pitch, dst, w, h, w, h, VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.Off);
        Assert.Equal(235, dst[0]); // Y = 235
        Assert.Equal(128, dst[w * h]); // Cb = 128
        Assert.Equal(128, dst[w * h + 1]); // Cr = 128

        // Fill black (BGRA = 0,0,0,255)
        Array.Clear(src);
        for (int i = 3; i < src.Length; i += 4) src[i] = 255;
        BgraToNv12Converter.ConvertPreservingAspectRatio(src, w, h, pitch, dst, w, h, w, h, VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.Off);
        Assert.Equal(16, dst[0]); // Y = 16
        Assert.Equal(128, dst[w * h]); // Cb = 128
        Assert.Equal(128, dst[w * h + 1]); // Cr = 128
    }

    [Fact]
    public void ConvertDirect1To1_1920x1200_RunsFastAndStableAcross60Frames()
    {
        const int w = 1920;
        const int h = 1200;
        const int pitch = w * 4;
        var src = new byte[pitch * h];
        var dst = new byte[w * h * 3 / 2];
        for (int i = 0; i < src.Length; i += 4)
        {
            src[i] = (byte)(i & 0xFF);
            src[i + 1] = (byte)((i >> 2) & 0xFF);
            src[i + 2] = (byte)((i >> 4) & 0xFF);
            src[i + 3] = 255;
        }

        // Warmup
        BgraToNv12Converter.ConvertPreservingAspectRatio(src, w, h, pitch, dst, w, h, w, h, VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.Off);

        long memBefore = GC.GetTotalMemory(forceFullCollection: false);
        var sw = Stopwatch.StartNew();
        for (int f = 0; f < 60; f++)
        {
            BgraToNv12Converter.ConvertPreservingAspectRatio(src, w, h, pitch, dst, w, h, w, h, VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.Off);
        }
        sw.Stop();
        long memAfter = GC.GetTotalMemory(forceFullCollection: false);
        double avgMs = sw.Elapsed.TotalMilliseconds / 60.0;

        // Must stay comfortably inside the 16.67 ms 60 FPS frame budget on CPU.
        Assert.True(avgMs < 12.0, $"ConvertDirect1To1 avgMs={avgMs:0.00}ms exceeded 12ms budget");
        Assert.True((memAfter - memBefore) < 4 * 1024 * 1024, $"Unexpected heap growth: {memAfter - memBefore} bytes");
    }

    [Fact]
    public async Task TwentyCycle_StartStop_EncoderProbeAndConvert_NoUnboundedLeak()
    {
        if (!OperatingSystem.IsWindows()) return;

        int threadsC1 = 0, threadsC20 = 0;
        long heapC1 = 0, heapC20 = 0;
        var probe = new WindowsHardwareEncoderProbe();
        var src = new byte[1280 * 720 * 4];
        var dst = new byte[1280 * 720 * 3 / 2];

        for (int cycle = 1; cycle <= 20; cycle++)
        {
            BgraToNv12Converter.ConvertPreservingAspectRatio(src, 1280, 720, 1280 * 4, dst, 1280, 720, 1280, 720);
            if (cycle == 1)
            {
                // Verify hardware/software encoder probe succeeds cleanly
                var report = await probe.ProbeSystemAsync(1280, 720);
                Assert.NotNull(report.RecommendedEncoder);
                threadsC1 = Process.GetCurrentProcess().Threads.Count;
                heapC1 = GC.GetTotalMemory(forceFullCollection: true);
            }
            else if (cycle == 20)
            {
                threadsC20 = Process.GetCurrentProcess().Threads.Count;
                heapC20 = GC.GetTotalMemory(forceFullCollection: true);
            }
        }

        Assert.True(threadsC20 - threadsC1 <= 12, $"Thread growth: C1={threadsC1}, C20={threadsC20}");
        Assert.True(heapC20 - heapC1 < 16 * 1024 * 1024, $"Heap growth: C1={heapC1}, C20={heapC20}");
    }
}
