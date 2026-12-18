using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Encoder;
using WiredScreen.Encoder.Streaming;
using WiredScreen.Input;
using WiredScreen.Transport.Usb;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class Task06BRegressionTests
{
    private sealed class MockTouchInjectionService : ITouchInjectionService
    {
        public bool ShouldFailNext { get; set; }
        public int NextWin32Error { get; set; } = 87;
        public List<ResolvedTouchInjectionItem[]> InjectedBatches { get; } = [];
        public int ReinitializeCalls { get; private set; }

        public bool IsInitialized { get; private set; } = true;
        public bool EnsureInitialized(out int win32Error) { win32Error = 0; IsInitialized = true; return true; }
        public bool TryReinitialize(out int win32Error) { ReinitializeCalls++; win32Error = 0; IsInitialized = true; return true; }
        public string GetNativeStructDiagnostics() => "mock-touch-service";

        public bool TryInjectContacts(ReadOnlySpan<ResolvedTouchInjectionItem> contacts, out int win32Error)
        {
            InjectedBatches.Add(contacts.ToArray());
            if (ShouldFailNext)
            {
                win32Error = NextWin32Error;
                return false;
            }

            win32Error = 0;
            return true;
        }

        public void Dispose() { }
    }

    private sealed class StaticDesktopOnceCapture : IScreenCapture
    {
        private readonly byte[] _bgra;
        private int _returnedCount;

        public StaticDesktopOnceCapture(int width, int height)
        {
            SourceWidth = width;
            SourceHeight = height;
            _bgra = new byte[width * height * 4];
            for (int i = 0; i < _bgra.Length; i += 4)
            {
                _bgra[i] = 64;
                _bgra[i + 1] = 128;
                _bgra[i + 2] = 192;
                _bgra[i + 3] = 255;
            }
        }

        public string EngineName => "MockStaticDesktopOnceCapture";
        public int SourceWidth { get; }
        public int SourceHeight { get; }

        public bool TryCaptureNextFrame(int timeoutMs, out CapturedBgraFrame? frame)
        {
            if (Interlocked.Increment(ref _returnedCount) == 1)
            {
                frame = new CapturedBgraFrame
                {
                    Buffer = _bgra,
                    Width = SourceWidth,
                    Height = SourceHeight,
                    RowPitch = SourceWidth * 4,
                    TimestampUs = 16_667,
                    FrameIndex = 1,
                    CaptureDurationMs = 1.0,
                    HasDesktopPixelUpdate = true
                };
                return true;
            }

            Thread.Sleep(Math.Clamp(timeoutMs, 1, 20));
            frame = null;
            return false;
        }

        public void Dispose() { }
    }

    [Fact]
    public void BuildPointerFlags_NeverIncludesForbiddenConfidenceFlag()
    {
        const uint POINTER_FLAG_CONFIDENCE = 0x00004000;
        const uint POINTER_FLAG_DOWN = 0x00010000;
        const uint POINTER_FLAG_UPDATE = 0x00020000;
        const uint POINTER_FLAG_UP = 0x00040000;
        const uint POINTER_FLAG_INRANGE = 0x00000002;
        const uint POINTER_FLAG_INCONTACT = 0x00000004;

        uint down = TouchInjectionService.BuildPointerFlags(TouchInjectionPhase.Down);
        uint move = TouchInjectionService.BuildPointerFlags(TouchInjectionPhase.UpdateInContact);
        uint up = TouchInjectionService.BuildPointerFlags(TouchInjectionPhase.Up);
        uint cancel = TouchInjectionService.BuildPointerFlags(TouchInjectionPhase.Cancel);

        Assert.Equal(POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT, down);
        Assert.Equal(POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT, move);
        Assert.Equal(POINTER_FLAG_UP, up);
        Assert.Equal(0u, down & POINTER_FLAG_CONFIDENCE);
        Assert.Equal(0u, move & POINTER_FLAG_CONFIDENCE);
        Assert.Equal(0u, up & POINTER_FLAG_CONFIDENCE);
        Assert.Equal(0u, cancel & POINTER_FLAG_CONFIDENCE);
    }

    [Fact]
    public void SingleFingerDownMoveUp_PreservesLastAcceptedCoordinatesOnUp()
    {
        // Dummy Plug positioned below primary monitor: origin (312, 1080), 1280x800
        var geom = new DisplayInputGeometry(
            DisplayGeneration: 1,
            SourceId: "MONITOR:0:2:\\\\.\\DISPLAY2",
            SourceName: "Dummy Plug",
            SourceKind: DisplaySourceKind.PhysicalMonitor,
            VirtualDesktopLeft: 312,
            VirtualDesktopTop: 1080,
            SourceWidth: 1280,
            SourceHeight: 800,
            StreamWidth: 1280,
            StreamHeight: 800,
            CodedWidth: 1280,
            CodedHeight: 800,
            DpiScalePercent: 100,
            Orientation: DisplayOrientationKind.Landscape);

        var tracker = new InputStateTracker();

        // DOWN at center
        var downPlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(1, 1, 1000, [
            new TouchContactSample(0, TouchContactAction.Down, TouchToolKind.Finger, 50_000, 50_000, 512, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(downPlan, injectionSucceeded: true);
        Assert.Single(downPlan.Batch);
        Assert.Equal(TouchInjectionPhase.Down, downPlan.Batch[0].Phase);
        Assert.Equal(1, tracker.ActiveContactCount);

        // MOVE to (60%, 60%)
        var movePlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(2, 1, 2000, [
            new TouchContactSample(0, TouchContactAction.Move, TouchToolKind.Finger, 60_000, 60_000, 512, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(movePlan, injectionSucceeded: true);
        int lastAcceptedX = movePlan.Batch[0].DesktopX;
        int lastAcceptedY = movePlan.Batch[0].DesktopY;

        // UP reported at slightly shifted coordinates (65%, 65%) -> Win32 requires UP to match last accepted MOVE coords!
        var upPlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(3, 1, 3000, [
            new TouchContactSample(0, TouchContactAction.Up, TouchToolKind.Finger, 65_000, 65_000, 0, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(upPlan, injectionSucceeded: true);

        Assert.Single(upPlan.Batch);
        Assert.Equal(TouchInjectionPhase.Up, upPlan.Batch[0].Phase);
        Assert.Equal(lastAcceptedX, upPlan.Batch[0].DesktopX);
        Assert.Equal(lastAcceptedY, upPlan.Batch[0].DesktopY);
        Assert.Equal(0, tracker.ActiveContactCount);
    }

    [Fact]
    public void NativeInjectionFailure_RollsBackDownContact_AndDoesNotSendMoveOrUp()
    {
        var geom = new DisplayInputGeometry(
            1, "MONITOR:0:2:\\\\.\\DISPLAY2", "Dummy Plug", DisplaySourceKind.PhysicalMonitor,
            312, 1080, 1280, 800, 1280, 800, 1280, 800, 100, DisplayOrientationKind.Landscape);

        var tracker = new InputStateTracker();

        // DOWN fails natively (e.g. Win32=87)
        var downPlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(1, 1, 1000, [
            new TouchContactSample(0, TouchContactAction.Down, TouchToolKind.Finger, 50_000, 50_000, 512, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(downPlan, injectionSucceeded: false);

        Assert.Equal(0, tracker.ActiveContactCount);

        // Subsequent MOVE and UP must produce empty batch!
        var movePlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(2, 1, 2000, [
            new TouchContactSample(0, TouchContactAction.Move, TouchToolKind.Finger, 55_000, 55_000, 512, 100, 1)
        ]));
        Assert.Empty(movePlan.Batch);

        var upPlan = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(3, 1, 3000, [
            new TouchContactSample(0, TouchContactAction.Up, TouchToolKind.Finger, 55_000, 55_000, 0, 100, 1)
        ]));
        Assert.Empty(upPlan.Batch);
    }

    [Fact]
    public void MultipleContactLifecycle_IncludesAllActiveContactsPerWin32Batch()
    {
        var geom = new DisplayInputGeometry(
            1, "MONITOR:0:2:\\\\.\\DISPLAY2", "Dummy Plug", DisplaySourceKind.PhysicalMonitor,
            312, 1080, 1280, 800, 1280, 800, 1280, 800, 100, DisplayOrientationKind.Landscape);

        var tracker = new InputStateTracker();

        // Finger 1 DOWN
        var p1 = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(1, 1, 1000, [
            new TouchContactSample(10, TouchContactAction.Down, TouchToolKind.Finger, 25_000, 50_000, 512, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(p1, true);
        Assert.Single(p1.Batch);
        Assert.Equal(1, tracker.ActiveContactCount);

        // Finger 2 DOWN -> batch must include Finger 2 (Down) + Finger 1 (UpdateInContact)
        var p2 = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(2, 1, 2000, [
            new TouchContactSample(11, TouchContactAction.Down, TouchToolKind.Finger, 75_000, 50_000, 512, 100, 0)
        ]));
        tracker.CommitTouchInjectionResult(p2, true);
        Assert.Equal(2, p2.Batch.Length);
        Assert.Equal(2, tracker.ActiveContactCount);
        Assert.Contains(p2.Batch, x => x.Phase == TouchInjectionPhase.Down);
        Assert.Contains(p2.Batch, x => x.Phase == TouchInjectionPhase.UpdateInContact);

        // Finger 1 UP -> batch must include Finger 1 (Up) + Finger 2 (UpdateInContact)
        var p3 = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(3, 1, 3000, [
            new TouchContactSample(10, TouchContactAction.Up, TouchToolKind.Finger, 25_000, 50_000, 0, 100, 1)
        ]));
        tracker.CommitTouchInjectionResult(p3, true);
        Assert.Equal(2, p3.Batch.Length);
        Assert.Equal(1, tracker.ActiveContactCount);

        // Finger 2 UP -> 0 active contacts
        var p4 = tracker.PrepareTouchInjectionBatch(geom, new TouchFramePacket(4, 1, 4000, [
            new TouchContactSample(11, TouchContactAction.Up, TouchToolKind.Finger, 75_000, 50_000, 0, 100, 0)
        ]));
        tracker.CommitTouchInjectionResult(p4, true);
        Assert.Single(p4.Batch);
        Assert.Equal(0, tracker.ActiveContactCount);
    }

    [Theory]
    [InlineData(-1920, 0, 1920, 1080, 100, -1920, 0, -1, 1079)]      // Left monitor (negative X)
    [InlineData(0, -1080, 1920, 1080, 125, 0, -1080, 1919, -1)]     // Top monitor (negative Y, 125% DPI)
    [InlineData(312, 1080, 1280, 800, 100, 312, 1080, 1591, 1879)]  // Dummy Plug below primary (100% DPI)
    [InlineData(1920, 0, 2560, 1440, 150, 1920, 0, 4479, 1439)]     // Right monitor (150% DPI, no double-scaling)
    public void MultiMonitorTopology_MapsPhysicalPixelsWithoutDoubleDpiScaling(
        int left, int top, int width, int height, int dpiPercent,
        int expectedMinX, int expectedMinY, int expectedMaxX, int expectedMaxY)
    {
        var geom = new DisplayInputGeometry(
            1, "MON", "Monitor", DisplaySourceKind.PhysicalMonitor,
            left, top, width, height, width, height, width, height, dpiPercent, DisplayOrientationKind.Landscape);

        Assert.True(CoordinateMapper.TryMapNormalizedToDesktopPixel(geom, 0, 0, 0, out var topLeft));
        Assert.Equal(expectedMinX, topLeft.DesktopX);
        Assert.Equal(expectedMinY, topLeft.DesktopY);

        Assert.True(CoordinateMapper.TryMapNormalizedToDesktopPixel(geom, 100_000, 100_000, 0, out var bottomRight));
        Assert.Equal(expectedMaxX, bottomRight.DesktopX);
        Assert.Equal(expectedMaxY, bottomRight.DesktopY);
    }

    [Fact]
    public void LetterboxMapping_1280x800StreamOn2304x1440Tablet_MapsCornersWithin1Px()
    {
        // Tab S9 FE is 2304x1440 (16:10), Dummy Plug is 1280x800 (16:10)
        Assert.True(CoordinateMapper.TryNormalizeAndroidTouchPoint(
            0f, 0f, 2304f, 1440f, 1280, 800, 1280, 800, false, out int nx0, out int ny0));
        Assert.Equal(0, nx0);
        Assert.Equal(0, ny0);

        Assert.True(CoordinateMapper.TryNormalizeAndroidTouchPoint(
            2304f, 1440f, 2304f, 1440f, 1280, 800, 1280, 800, false, out int nx1, out int ny1));
        Assert.Equal(100_000, nx1);
        Assert.Equal(100_000, ny1);

        // 1920x1080 source inside 1340x800 stream -> letterbox top/bottom must reject initial DOWN in black bars
        Assert.False(CoordinateMapper.TryNormalizeAndroidTouchPoint(
            500f, 2f, 2304f, 1440f, 1340, 800, 1920, 1080, clampOutsideToEdge: false, out _, out _));
    }

    [Fact]
    public void DeviceProfileRecommendation_MatchesTabS9FeAndTabA9()
    {
        StreamProfile s9fe = StreamProfile.RecommendForDevice("SM-X510", 2304, 1440);
        Assert.Equal("TAB_S9_FE_RECOMMENDED", s9fe.Id);
        Assert.Equal(2304, s9fe.Width);
        Assert.Equal(1440, s9fe.Height);
        Assert.Equal(25_000_000, s9fe.InitialBitrateBps);

        StreamProfile a9 = StreamProfile.RecommendForDevice("SM-X110", 1340, 800);
        Assert.Equal("TAB_A9_TARGET", a9.Id);
        Assert.Equal(1340, a9.Width);
        Assert.Equal(800, a9.Height);

        StreamProfile generic = StreamProfile.RecommendForDevice("Unknown Tablet", 1600, 900);
        Assert.Equal("AUTO_NATIVE", generic.Id);
    }

    [Fact]
    public async Task DisplayResolutionChange_RefreshesGeometry_CancelsContacts_AndReinitializesTouch()
    {
        await using var transport = new AdbReverseLoopbackTransport(new WiredScreen.Transport.Adb.AdbClient(), 0);
        var mockTouch = new MockTouchInjectionService();
        using var controller = new InputController(transport, mockTouch);

        var geom1 = new DisplayInputGeometry(
            1, "MONITOR:0:2:\\\\.\\DISPLAY2", "Dummy Plug", DisplaySourceKind.PhysicalMonitor,
            312, 1080, 1280, 800, 1280, 800, 1280, 800, 100, DisplayOrientationKind.Landscape);
        await controller.NotifyStreamStartedAsync(geom1, "SM-X510");

        var geom2 = geom1 with { SourceWidth = 1920, SourceHeight = 1200, VirtualDesktopLeft = 0, VirtualDesktopTop = 1080 };
        await controller.NotifyDisplayGeometryChangedAsync(geom2, "WM_DISPLAYCHANGE");

        Assert.Equal(1, mockTouch.ReinitializeCalls);
        Assert.Equal(0, controller.GetSnapshot().ActiveTouchContacts);
    }

    [Fact]
    public void HardwareEncoder_ForceKeyframeOnSubsequentFrame_AlwaysEmitsIdr()
    {
        using var encoder = MediaFoundationH264VideoEncoder.Create(1280, 800, 60, 15_000_000, "AUTO", 0);
        byte[] bgra = new byte[1280 * 800 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 40;
            bgra[i + 1] = 100;
            bgra[i + 2] = 180;
            bgra[i + 3] = 255;
        }

        var frame = new CapturedBgraFrame
        {
            Buffer = bgra,
            Width = 1280,
            Height = 800,
            RowPitch = 1280 * 4,
            TimestampUs = 16_667,
            FrameIndex = 1,
            CaptureDurationMs = 0
        };

        var u1 = encoder.EncodeBgraFrame(frame, 1, forceKeyframe: true);
        Assert.NotEmpty(u1);
        Assert.Contains(u1, u => u.IsKeyframe);
        foreach (var u in u1) u.ReturnBufferCallback?.Invoke();

        var u2 = encoder.EncodeBgraFrame(frame, 2, forceKeyframe: false);
        foreach (var u in u2) u.ReturnBufferCallback?.Invoke();

        // Critical regression test for NVIDIA H.264 Encoder MFT:
        // Frame #3 with forceKeyframe=true MUST emit a real IDR keyframe (not a 45-byte P-frame)!
        var u3 = encoder.EncodeBgraFrame(frame, 3, forceKeyframe: true);
        Assert.NotEmpty(u3);
        Assert.Contains(u3, u => u.IsKeyframe);
        Assert.NotNull(encoder.GetCachedSpsPpsAnnexB());
        foreach (var u in u3) u.ReturnBufferCallback?.Invoke();
    }

    [Fact]
    public async Task DuplicateLoopbackListener_ThrowsClearVietnamesePortConflictError()
    {
        await using var first = new AdbReverseLoopbackTransport(null, remoteAndroidPort: 0, localWindowsPort: 0);
        await first.StartSessionAsync(string.Empty, StreamProfile.TabS9FeRecommended);
        int occupiedPort = first.BoundLoopbackPort;
        Assert.True(occupiedPort > 0);

        await using var second = new AdbReverseLoopbackTransport(null, remoteAndroidPort: occupiedPort, localWindowsPort: occupiedPort);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            second.StartSessionAsync(string.Empty, StreamProfile.TabS9FeRecommended));
        Assert.Contains("đang bị chiếm bởi một tiến trình WiredScreen Host khác", ex.Message);
    }

    [Fact]
    public void InputDiagnostics_TracksLastNativeError_WithoutDoubleCountingDropped()
    {
        var diag = new InputDiagnostics();
        diag.RecordTouchReceived(1);
        diag.RecordFailedInjection(87);
        Assert.Equal(1, diag.TouchEventsReceived);
        Assert.Equal(0, diag.TouchEventsInjected);
        Assert.Equal(1, diag.FailedInjectionCount);
        Assert.Equal(87, diag.LastNativeWin32Error);
        Assert.Equal(1, diag.ConsecutiveNativeFailures);
        Assert.Equal(0, diag.DroppedCriticalEvents);

        // Next injection succeeds -> resets ConsecutiveNativeFailures and LastNativeWin32Error to 0
        diag.RecordTouchReceived(1);
        diag.RecordTouchInjected(1);
        Assert.Equal(1, diag.TouchEventsInjected);
        Assert.Equal(0, diag.LastNativeWin32Error);
        Assert.Equal(0, diag.ConsecutiveNativeFailures);
    }
}
