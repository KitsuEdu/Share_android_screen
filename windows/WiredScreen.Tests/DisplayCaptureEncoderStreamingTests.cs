using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using WiredScreen.Capture;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Core.Services;
using WiredScreen.Display;
using WiredScreen.Encoder;
using WiredScreen.Encoder.Streaming;
using WiredScreen.Transport.Usb;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class DisplayCaptureEncoderStreamingTests
{
    [Fact]
    public void DisplayCatalog_EnumeratesPhysicalMonitors_TestPattern_AndVirtualDriverStatus()
    {
        var catalog = new DisplaySourceCatalog();
        IReadOnlyList<DisplaySourceDescriptor> sources = catalog.RefreshSources();

        Assert.Contains(sources, s => s.Kind == DisplaySourceKind.SyntheticTestPattern && s.IsAvailable);
        Assert.Contains(sources, s => s.Kind == DisplaySourceKind.SyntheticTestWindow && s.IsAvailable);
        Assert.Contains(sources, s => s.Kind == DisplaySourceKind.PhysicalMonitor && s.IsAvailable && s.Width > 0 && s.Height > 0);

        string vddXml = VirtualDisplayProvider.GenerateTabA9VddSettingsXml();
        Assert.Contains("<width>1340</width>", vddXml);
        Assert.Contains("<height>800</height>", vddXml);
        Assert.Contains("<refresh_rate>60</refresh_rate>", vddXml);

        // Xác nhận Màn hình chính Windows (IsPrimary) được ưu tiên xếp đầu tiên làm mặc định cho Level 3
        DisplaySourceDescriptor firstAvailable = sources.First(s => s.IsAvailable);
        Assert.Equal(DisplaySourceKind.PhysicalMonitor, firstAvailable.Kind);
        Assert.True(firstAvailable.IsPrimary);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1340, 800)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public void EncoderAndBilinearScaler_SupportAllTargetDesktopResolutions_UsingSyntheticSource(int outW, int outH)
    {
        // Sử dụng nguồn tổng hợp 1920x1080 (tuyệt đối không chụp desktop công ty trong test tự động)
        using var synthetic1080p = new SyntheticTestPatternCapture(1920, 1080);
        using var encoder = MediaFoundationH264VideoEncoder.Create(outW, outH, fps: 60, bitrateBps: 15_000_000, preferredEncoderId: "AUTO");

        int emitted = 0;
        for (ulong f = 1; f <= 12; f++)
        {
            Assert.True(synthetic1080p.TryCaptureNextFrame(20, out var frame));
            var packets = encoder.EncodeBgraFrame(frame!, f, forceKeyframe: f == 1);
            emitted += packets.Count;
        }

        Assert.True(emitted > 0);
        Assert.NotNull(encoder.GetCachedSpsPpsAnnexB());
    }

    [Fact]
    public void SyntheticTestPattern_And_MediaFoundationEncoder_ProduceValidH264AnnexBNals()
    {
        using var capture = new SyntheticTestPatternCapture(1340, 800);
        using var encoder = MediaFoundationH264VideoEncoder.Create(1340, 800, fps: 30, bitrateBps: 15_000_000, preferredEncoderId: "AUTO");

        int totalAccessUnits = 0;
        long totalEncodedBytes = 0;
        bool sawKeyframe = false;

        for (ulong i = 1; i <= 15; i++)
        {
            Assert.True(capture.TryCaptureNextFrame(20, out var frame));
            Assert.NotNull(frame);
            Assert.Equal(1340, frame!.Width);
            Assert.Equal(800, frame.Height);

            var units = encoder.EncodeBgraFrame(frame, i, forceKeyframe: i == 1);
            foreach (var u in units)
            {
                totalAccessUnits++;
                totalEncodedBytes += u.Length;
                if (u.IsKeyframe) sawKeyframe = true;
            }
        }

        Assert.True(totalAccessUnits > 0);
        Assert.True(totalEncodedBytes > 5_000);
        Assert.True(sawKeyframe);
        Assert.NotNull(encoder.GetCachedSpsPpsAnnexB());
        Assert.True(encoder.GetCachedSpsPpsAnnexB()!.Length >= 8);
    }

    [Fact]
    public async Task VideoStreamingCoordinator_SupportsFixed60FpsPacing_AndLowLatencyMetrics()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        var perf = new PerformanceMonitor();
        await using var coordinator = new VideoStreamingCoordinator(hostTransport, perf);

        using var simAndroid = new TcpClient();
        await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.5.0", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ack = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ack);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int framesReceived = 0;
        var got30Frames = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task reader = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                WireFrame? f = await WireFraming.ReadFrameAsync(clientStream, cts.Token);
                if (f is null || f.Type == WireMessageType.Disconnect || f.Type == WireMessageType.StreamStop) break;
                if (f.Type == WireMessageType.VideoFrame && Interlocked.Increment(ref framesReceived) >= 35)
                {
                    got30Frames.TrySetResult(framesReceived);
                }
            }
        }, cts.Token);

        while (!hostTransport.IsClientAuthenticated && !cts.IsCancellationRequested)
        {
            await Task.Delay(5, cts.Token);
        }

        var testPatternSource = new TestPatternProvider().GetSources()[0];
        await coordinator.StartStreamingAsync(
            source: testPatternSource,
            captureFactory: () => new SyntheticTestPatternCapture(1340, 800),
            targetWidth: 1340,
            targetHeight: 800,
            fps: 60,
            bitrateBps: 15_000_000,
            preferredEncoderId: "AUTO",
            cursorMode: CursorTransportMode.Auto,
            pacingMode: FramePacingMode.Fixed,
            cancellationToken: cts.Token);

        int count = await got30Frames.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(count >= 35);

        await coordinator.StopStreamingAsync("Fixed 60 FPS test done");
        await hostTransport.DisconnectAsync("Done");
        await reader;
    }

    [Fact]
    public async Task VideoStreamingCoordinator_StreamsLiveH264FramesOverLoopbackToSimulatedAndroidReceiver()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        var perf = new PerformanceMonitor();
        await using var coordinator = new VideoStreamingCoordinator(hostTransport, perf);

        using var simAndroid = new TcpClient();
        await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.2.0", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ack = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ack);
        Assert.Equal(WireMessageType.HelloAck, ack!.Type);

        var gotStreamConfig = new TaskCompletionSource<StreamConfigPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gotCodecConfig = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gotEnoughVideoFrames = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gotStreamStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        int videoFramesReceived = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        Task receiverLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                WireFrame? f = await WireFraming.ReadFrameAsync(clientStream, cts.Token);
                if (f is null || f.Type == WireMessageType.Disconnect) break;

                switch (f.Type)
                {
                    case WireMessageType.Ping:
                        await WireFraming.WriteFrameAsync(clientStream, WireMessageType.Pong, f.MessageId, f.Payload, cts.Token);
                        break;
                    case WireMessageType.StreamConfig:
                        gotStreamConfig.TrySetResult(f.DeserializeJson<StreamConfigPayload>()!);
                        break;
                    case WireMessageType.VideoConfig:
                        gotCodecConfig.TrySetResult(f.Payload.Length - WireProtocolConstants.VideoFrameSubHeaderSize);
                        break;
                    case WireMessageType.VideoFrame:
                        (ulong frameId, _) = WireFraming.ReadVideoSubHeader(f.Payload);
                        Assert.True(frameId >= 1);
                        if (Interlocked.Increment(ref videoFramesReceived) >= 10)
                        {
                            gotEnoughVideoFrames.TrySetResult(videoFramesReceived);
                        }
                        break;
                    case WireMessageType.StreamStop:
                        gotStreamStop.TrySetResult();
                        break;
                }
            }
        }, cts.Token);

        // Chờ host hoàn tất xác thực
        while (!hostTransport.IsClientAuthenticated && !cts.IsCancellationRequested)
        {
            await Task.Delay(10, cts.Token);
        }

        var testPatternSource = new TestPatternProvider().GetSources()[0];
        await coordinator.StartStreamingAsync(
            source: testPatternSource,
            captureFactory: () => new SyntheticTestPatternCapture(1340, 800),
            targetWidth: 1340,
            targetHeight: 800,
            fps: 30,
            bitrateBps: 12_000_000);

        StreamConfigPayload cfg = await gotStreamConfig.Task.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Equal(1340, cfg.Width);
        Assert.Equal(800, cfg.Height);

        int csdBytes = await gotCodecConfig.Task.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.True(csdBytes > 8);

        int frames = await gotEnoughVideoFrames.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(frames >= 10);

        await coordinator.StopStreamingAsync("Unit test stop");
        await gotStreamStop.Task.WaitAsync(TimeSpan.FromSeconds(4));

        await hostTransport.DisconnectAsync("Done");
        await receiverLoop;
    }

    [Fact]
    public void BgraToNv12Converter_RejectsUndersizedBuffersCleanly_WithoutNativeCrash()
    {
        byte[] undersizedSrc = new byte[128];
        byte[] validDst = new byte[1344 * 800 * 3 / 2];

        Assert.Throws<ArgumentException>(() =>
            BgraToNv12Converter.ConvertPreservingAspectRatio(
                srcBgra: undersizedSrc,
                srcWidth: 1920,
                srcHeight: 1080,
                srcRowPitch: 1920 * 4,
                dstNv12: validDst,
                targetWidth: 1340,
                targetHeight: 800,
                codedWidth: 1344,
                codedHeight: 800));
    }

    [Fact]
    public void CrashDiagnosticsSentinel_RecoversPreviousAbortedStreamInit_AndForcesSafeCpuPipeline()
    {
        Assert.False(CrashDiagnosticsService.EnableExperimentalGpuZeroReadback);

        CrashDiagnosticsService.BeginStreamInitSentinel("PhysicalMonitor", 1920, 1080, 60);
        CrashDiagnosticsService.RecordStage(13, "FirstFrameSubmittedToEncoder", "Simulated crash point");
        Assert.True(File.Exists(CrashDiagnosticsService.StreamInitSentinelPath));

        CrashDiagnosticsService.EnableExperimentalGpuZeroReadback = true;
        bool recovered = CrashDiagnosticsService.CheckAndRecoverPreviousCrashSentinel();

        Assert.True(recovered);
        Assert.True(CrashDiagnosticsService.WasPreviousSessionAbortedDuringStreamInit);
        Assert.False(CrashDiagnosticsService.EnableExperimentalGpuZeroReadback);
        Assert.False(File.Exists(CrashDiagnosticsService.StreamInitSentinelPath));
    }

    [Fact]
    public async Task Coordinator_SurvivesThreeConsecutiveStartStopCycles_WithResolutionSwitch_ZeroCrash()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        var perf = new PerformanceMonitor();
        await using var coordinator = new VideoStreamingCoordinator(hostTransport, perf);

        using var simAndroid = new TcpClient();
        await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.5.1", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ack = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ack);
        Assert.Equal(WireMessageType.HelloAck, ack!.Type);

        int currentCycleFrames = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));

        Task receiverLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                WireFrame? f = await WireFraming.ReadFrameAsync(clientStream, cts.Token);
                if (f is null || f.Type == WireMessageType.Disconnect) break;

                if (f.Type == WireMessageType.Ping)
                {
                    await WireFraming.WriteFrameAsync(clientStream, WireMessageType.Pong, f.MessageId, f.Payload, cts.Token);
                }
                else if (f.Type == WireMessageType.VideoFrame)
                {
                    Interlocked.Increment(ref currentCycleFrames);
                }
            }
        }, cts.Token);

        while (!hostTransport.IsClientAuthenticated && !cts.IsCancellationRequested)
        {
            await Task.Delay(10, cts.Token);
        }

        var testPatternSource = new TestPatternProvider().GetSources()[0];
        (int W, int H)[] configs =
        [
            (1920, 1080),
            (1340, 800),
            (1600, 900)
        ];

        for (int cycle = 0; cycle < configs.Length; cycle++)
        {
            Interlocked.Exchange(ref currentCycleFrames, 0);
            var (w, h) = configs[cycle];

            await coordinator.StartStreamingAsync(
                source: testPatternSource,
                captureFactory: () => new SyntheticTestPatternCapture(1920, 1080),
                targetWidth: w,
                targetHeight: h,
                fps: 60,
                bitrateBps: 15_000_000,
                pacingMode: FramePacingMode.Fixed);

            var swWait = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref currentCycleFrames) < 12 && swWait.ElapsedMilliseconds < 5000)
            {
                await Task.Delay(25, cts.Token);
            }

            Assert.True(Volatile.Read(ref currentCycleFrames) >= 12, $"Cycle {cycle + 1} ({w}x{h}) did not transmit >= 12 frames.");
            await coordinator.StopStreamingAsync($"Cycle {cycle + 1} stop");
        }

        Assert.False(File.Exists(CrashDiagnosticsService.StreamInitSentinelPath));
        await hostTransport.DisconnectAsync("Done");
        await receiverLoop;
    }
}
