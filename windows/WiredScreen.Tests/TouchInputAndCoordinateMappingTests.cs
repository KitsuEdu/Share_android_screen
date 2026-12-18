using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Input;
using WiredScreen.Transport.Usb;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class TouchInputAndCoordinateMappingTests
{
    [Theory]
    [InlineData(1920, 1080, 1920, 1080, 1920, 1080, 0, 0, 100)]
    [InlineData(1920, 1200, 1920, 1200, 1920, 1200, -1920, 0, 100)] // Màn hình phụ nằm bên trái có tọa độ âm!
    [InlineData(1920, 1080, 1340, 800, 1344, 800, 0, -1080, 125)]   // Màn hình nằm phía trên (Y âm), Fit-Center 16:9 vào 1340x800 + padding 1344x800 + DPI 125%!
    [InlineData(1920, 1080, 1280, 800, 1280, 800, 1920, 0, 150)]    // Màn hình phụ bên phải, DPI 150%, Letterbox 16:9 trong 16:10
    [InlineData(1340, 800, 1340, 800, 1344, 800, 0, 0, 100)]        // Native Galaxy Tab A9 resolution 1340x800 với padding macroblock 1344x800
    [InlineData(1920, 1200, 1280, 720, 1280, 720, -1920, -1200, 125)] // Pillarbox 16:10 bên trong khung 16:9 (1280x720) + cả X và Y đều âm!
    public void CoordinateMapper_MapsCorners_Center_AndFourEdges_WithinOnePixelAccuracy_AndRejectsBlackBars(
        int srcW,
        int srcH,
        int streamW,
        int streamH,
        int codedW,
        int codedH,
        int desktopLeft,
        int desktopTop,
        int dpiPercent)
    {
        // Container tablet mô phỏng màn hình Samsung Galaxy Tab S9 FE (2304 x 1440) và Galaxy Tab A9 (1340 x 800)
        float[] containerPairs = [2304f, 1440f, 1340f, 800f];

        var geom = new DisplayInputGeometry(
            DisplayGeneration: 7,
            SourceId: "MONITOR:TEST",
            SourceName: "Test Monitor",
            SourceKind: DisplaySourceKind.PhysicalMonitor,
            VirtualDesktopLeft: desktopLeft,
            VirtualDesktopTop: desktopTop,
            SourceWidth: srcW,
            SourceHeight: srcH,
            StreamWidth: streamW,
            StreamHeight: streamH,
            CodedWidth: codedW,
            CodedHeight: codedH,
            DpiScalePercent: dpiPercent,
            Orientation: DisplayOrientationKind.Landscape);

        for (int c = 0; c < containerPairs.Length; c += 2)
        {
            float containerW = containerPairs[c];
            float containerH = containerPairs[c + 1];

            SurfaceContentRectF rect = CoordinateMapper.ComputeAndroidViewportContentRect(
                containerW,
                containerH,
                streamW,
                streamH,
                srcW,
                srcH);

            Assert.True(rect.Width > 100f && rect.Height > 100f);

            // 9 điểm chuẩn: 4 góc, chính giữa và trung điểm 4 cạnh của vùng nội dung desktop hữu dụng
            (float U, float V, int ExpectedLocalX, int ExpectedLocalY)[] probePoints =
            [
                (0.0f, 0.0f, 0, 0),                                   // Góc trên trái
                (1.0f, 0.0f, srcW - 1, 0),                            // Góc trên phải
                (0.0f, 1.0f, 0, srcH - 1),                            // Góc dưới trái
                (1.0f, 1.0f, srcW - 1, srcH - 1),                     // Góc dưới phải
                (0.5f, 0.5f, (int)Math.Round(0.5 * (srcW - 1)), (int)Math.Round(0.5 * (srcH - 1))), // Chính giữa
                (0.5f, 0.0f, (int)Math.Round(0.5 * (srcW - 1)), 0),   // Cạnh trên
                (0.5f, 1.0f, (int)Math.Round(0.5 * (srcW - 1)), srcH - 1), // Cạnh dưới
                (0.0f, 0.5f, 0, (int)Math.Round(0.5 * (srcH - 1))),   // Cạnh trái
                (1.0f, 0.5f, srcW - 1, (int)Math.Round(0.5 * (srcH - 1)))  // Cạnh phải
            ];

            foreach (var pt in probePoints)
            {
                float touchX = rect.Left + (pt.U * rect.Width);
                float touchY = rect.Top + (pt.V * rect.Height);

                bool normalizedOk = CoordinateMapper.TryNormalizeAndroidTouchPoint(
                    touchX,
                    touchY,
                    containerW,
                    containerH,
                    streamW,
                    streamH,
                    srcW,
                    srcH,
                    clampOutsideToEdge: false,
                    out int normX,
                    out int normY);

                Assert.True(normalizedOk);

                bool mappedOk = CoordinateMapper.TryMapNormalizedToDesktopPixel(
                    geom,
                    normX,
                    normY,
                    contactRadiusPermille10: 80,
                    out MappedDesktopPoint mapped);

                Assert.True(mappedOk);
                Assert.InRange(Math.Abs(mapped.LocalSourceX - pt.ExpectedLocalX), 0, 1);
                Assert.InRange(Math.Abs(mapped.LocalSourceY - pt.ExpectedLocalY), 0, 1);
                Assert.InRange(Math.Abs(mapped.DesktopX - (desktopLeft + pt.ExpectedLocalX)), 0, 1);
                Assert.InRange(Math.Abs(mapped.DesktopY - (desktopTop + pt.ExpectedLocalY)), 0, 1);

                // Đảm bảo tuyệt đối không bao giờ trỏ sang màn hình lân cận!
                Assert.InRange(mapped.DesktopX, desktopLeft, desktopLeft + srcW - 1);
                Assert.InRange(mapped.DesktopY, desktopTop, desktopTop + srcH - 1);
            }

            // Kiểm tra từ chối thao tác bắt đầu trên dải viền đen (Letterbox top/bottom hoặc Pillarbox left/right)
            if (rect.Top > 4f)
            {
                bool blackBarTop = CoordinateMapper.TryNormalizeAndroidTouchPoint(
                    touchX: containerW * 0.5f,
                    touchY: rect.Top * 0.4f,
                    containerWidth: containerW,
                    containerHeight: containerH,
                    streamWidth: streamW,
                    streamHeight: streamH,
                    sourceWidth: srcW,
                    sourceHeight: srcH,
                    clampOutsideToEdge: false,
                    out _,
                    out _);
                Assert.False(blackBarTop);
            }

            if (rect.Left > 4f)
            {
                bool blackBarLeft = CoordinateMapper.TryNormalizeAndroidTouchPoint(
                    touchX: rect.Left * 0.4f,
                    touchY: containerH * 0.5f,
                    containerWidth: containerW,
                    containerHeight: containerH,
                    streamWidth: streamW,
                    streamHeight: streamH,
                    sourceWidth: srcW,
                    sourceHeight: srcH,
                    clampOutsideToEdge: false,
                    out _,
                    out _);
                Assert.False(blackBarLeft);
            }
        }
    }

    [Fact]
    public void BinaryInputProtocol_RoundTripsMultiTouch_Stylus_AndMousePackets_AndRejectsOutOfBoundsPayloads()
    {
        TouchContactSample[] contacts =
        [
            new(PointerId: 0, Action: TouchContactAction.Down, ToolKind: TouchToolKind.Finger, NormalizedXPermille100: 0, NormalizedYPermille100: 0, PressurePermille: 512, ContactRadiusPermille10: 90, Flags: 0x01),
            new(PointerId: 1, Action: TouchContactAction.Move, ToolKind: TouchToolKind.Stylus, NormalizedXPermille100: 75_432, NormalizedYPermille100: 42_100, PressurePermille: 890, ContactRadiusPermille10: 35, Flags: 0x02)
        ];

        byte[] encoded = WireFraming.EncodeTouchFramePayload(42, 9, 123_456_789L, contacts);
        Assert.True(WireFraming.TryDecodeTouchFramePayload(encoded, out TouchFramePacket? decoded, out string err));
        Assert.Empty(err);
        Assert.NotNull(decoded);
        Assert.Equal(42u, decoded!.SequenceNumber);
        Assert.Equal(9UL, decoded.DisplayGeneration);
        Assert.Equal(2, decoded.Contacts.Length);
        Assert.Equal(TouchToolKind.Stylus, decoded.Contacts[1].ToolKind);
        Assert.Equal((ushort)890, decoded.Contacts[1].PressurePermille);

        // Kiểm tra từ chối payload bị cắt cụt hoặc sai độ dài
        Assert.False(WireFraming.TryDecodeTouchFramePayload(encoded.AsSpan(0, encoded.Length - 3), out _, out string shortErr));
        Assert.NotEmpty(shortErr);

        var moveIn = new MouseMovePacket(15, 9, -512, 1024, 999_000L);
        byte[] moveBytes = WireFraming.EncodeMouseMovePayload(moveIn);
        Assert.True(WireFraming.TryDecodeMouseMovePayload(moveBytes, out MouseMovePacket moveOut));
        Assert.Equal(moveIn, moveOut);

        var btnIn = new MouseButtonPacket(16, 9, RemoteMouseButton.Right, RemoteMouseButtonAction.Click, 1_000_000L);
        byte[] btnBytes = WireFraming.EncodeMouseButtonPayload(btnIn);
        Assert.True(WireFraming.TryDecodeMouseButtonPayload(btnBytes, out MouseButtonPacket btnOut));
        Assert.Equal(btnIn, btnOut);

        var scrollIn = new MouseScrollPacket(17, 9, 0, -240, 1_001_000L);
        byte[] scrollBytes = WireFraming.EncodeMouseScrollPayload(scrollIn);
        Assert.True(WireFraming.TryDecodeMouseScrollPayload(scrollBytes, out MouseScrollPacket scrollOut));
        Assert.Equal(scrollIn, scrollOut);
    }

    [Fact]
    public void InputStateTracker_MaintainsAllActiveMultiTouchContacts_AndCancelsCleanlyOnDisconnect()
    {
        var tracker = new InputStateTracker();
        var geom = new DisplayInputGeometry(
            DisplayGeneration: 3,
            SourceId: "MONITOR:1",
            SourceName: "Secondary Monitor",
            SourceKind: DisplaySourceKind.PhysicalMonitor,
            VirtualDesktopLeft: -1920,
            VirtualDesktopTop: 0,
            SourceWidth: 1920,
            SourceHeight: 1200,
            StreamWidth: 1340,
            StreamHeight: 800,
            CodedWidth: 1344,
            CodedHeight: 800,
            DpiScalePercent: 100,
            Orientation: DisplayOrientationKind.Landscape);

        // Ngón 1 chạm xuống tại góc trên trái màn hình phụ (-1920, 0)
        var p1Down = new TouchFramePacket(1, 3, 100, [
            new TouchContactSample(0, TouchContactAction.Down, TouchToolKind.Finger, 0, 0, 600, 80, 1)
        ]);
        ResolvedTouchInjectionItem[] b1 = tracker.BuildTouchInjectionBatch(geom, p1Down, out _);
        Assert.Single(b1);
        Assert.Equal(TouchInjectionPhase.Down, b1[0].Phase);
        Assert.True(b1[0].IsPrimary);
        Assert.Equal(-1920, b1[0].DesktopX);
        Assert.Equal(0, b1[0].DesktopY);

        // Ngón 2 chạm xuống tại chính giữa màn hình phụ -> batch gửi vào InjectTouchInput PHẢI chứa cả Ngón 2 (Down) lẫn Ngón 1 (UpdateInContact)!
        var p2Down = new TouchFramePacket(2, 3, 200, [
            new TouchContactSample(1, TouchContactAction.Down, TouchToolKind.Finger, 50_000, 50_000, 600, 80, 0)
        ]);
        ResolvedTouchInjectionItem[] b2 = tracker.BuildTouchInjectionBatch(geom, p2Down, out _);
        Assert.Equal(2, b2.Length);
        Assert.Equal(2, tracker.ActiveContactCount);
        Assert.Contains(b2, x => x.Phase == TouchInjectionPhase.Down && !x.IsPrimary);
        Assert.Contains(b2, x => x.Phase == TouchInjectionPhase.UpdateInContact && x.IsPrimary);

        // Mô phỏng đang giữ cả 2 ngón + giữ nút chuột trái kéo thả rồi rút cáp USB -> ConsumeAllContactsForCancel & ConsumeAllHeldMouseButtons giải phóng 100%!
        tracker.MarkMouseButtonDown(RemoteMouseButton.Left);
        Assert.True(tracker.IsMouseButtonHeldByApp(RemoteMouseButton.Left));

        ResolvedTouchInjectionItem[] cancels = tracker.ConsumeAllContactsForCancel();
        IReadOnlyList<RemoteMouseButton> releasedBtns = tracker.ConsumeAllHeldMouseButtons();

        Assert.Equal(2, cancels.Length);
        Assert.All(cancels, c => Assert.Equal(TouchInjectionPhase.Cancel, c.Phase));
        Assert.Equal(0, tracker.ActiveContactCount);
        Assert.Single(releasedBtns);
        Assert.Equal(RemoteMouseButton.Left, releasedBtns[0]);
        Assert.Equal(0, tracker.HeldMouseButtonsMask);
    }

    [Fact]
    public async Task InputController_DefaultsToViewOnlyLocked_RejectsUnauthorizedClientTouch_AndReleasesOnDisconnect()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        using var controller = new InputController(hostTransport);

        // Mặc định bắt buộc khóa điều khiển và ở chế độ ViewOnly
        Assert.False(controller.IsHostInputAllowed);
        Assert.Equal(RemoteInputMode.ViewOnly, controller.ActiveMode);

        using var simAndroid = new TcpClient();
        await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.6.0", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ack = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ack);
        Assert.Equal(WireMessageType.HelloAck, ack!.Type);

        while (!hostTransport.IsClientAuthenticated)
        {
            await Task.Delay(10);
        }

        // Bắt đầu stream giả lập trên SyntheticTestPattern (không bao giờ được phép inject xuống desktop thực) + Host vẫn đang khóa quyền
        var safeGeom = new DisplayInputGeometry(
            DisplayGeneration: 1,
            SourceId: "SYNTHETIC:TEST_PATTERN",
            SourceName: "Test Pattern",
            SourceKind: DisplaySourceKind.SyntheticTestPattern,
            VirtualDesktopLeft: 0,
            VirtualDesktopTop: 0,
            SourceWidth: 1340,
            SourceHeight: 800,
            StreamWidth: 1340,
            StreamHeight: 800,
            CodedWidth: 1344,
            CodedHeight: 800,
            DpiScalePercent: 100,
            Orientation: DisplayOrientationKind.Landscape);

        await controller.NotifyStreamStartedAsync(safeGeom, "SM-X510");

        // Android tự ý gửi gói TOUCH_FRAME khi Host chưa bật "Cho phép điều khiển từ tablet" -> PHẢI bị từ chối hoàn toàn!
        byte[] unauthorizedTouch = WireFraming.EncodeTouchFramePayload(
            1,
            1,
            1000L,
            [new TouchContactSample(0, TouchContactAction.Down, TouchToolKind.Finger, 50_000, 50_000, 512, 80, 1)]);
        await WireFraming.WriteFrameAsync(clientStream, WireMessageType.TouchFrame, 2, unauthorizedTouch);

        await Task.Delay(120);
        InputRuntimeSnapshot snapAfterRejected = controller.GetSnapshot();
        Assert.Equal(0, snapAfterRejected.TotalTouchFramesProcessed);
        Assert.True(snapAfterRejected.DroppedOrRejectedEvents >= 1);
        Assert.Equal(0, snapAfterRejected.ActiveTouchContacts);

        await hostTransport.DisconnectAsync("Unit test finished");
    }

    [Fact]
    public async Task InputController_PreservesStreamingAndAutoResyncsPermission_Across20AndroidBackgroundResumeCycles_AndHonorsBackgroundRevocation()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        using var controller = new InputController(hostTransport);
        controller.IsDiagnosticsEnabled = true;

        var safeGeom = new DisplayInputGeometry(
            DisplayGeneration: 10,
            SourceId: "SYNTHETIC:TEST_PATTERN",
            SourceName: "Test Pattern",
            SourceKind: DisplaySourceKind.SyntheticTestPattern,
            VirtualDesktopLeft: 0,
            VirtualDesktopTop: 0,
            SourceWidth: 1340,
            SourceHeight: 800,
            StreamWidth: 1340,
            StreamHeight: 800,
            CodedWidth: 1344,
            CodedHeight: 800,
            DpiScalePercent: 100,
            Orientation: DisplayOrientationKind.Landscape);

        // Người dùng chọn "Cảm ứng trực tiếp" trên Segmented Control của Windows và đang phát hình liên tục
        await controller.NotifyStreamStartedAsync(safeGeom, "SM-X510");
        await controller.SelectControlModeUnifiedAsync(RemoteInputMode.DirectTouch, "Test grant DirectTouch");
        Assert.True(controller.IsHostInputAllowed);
        Assert.Equal(RemoteInputMode.DirectTouch, controller.ActiveMode);

        // Mô phỏng 20 lần nhấn Home / Recent Apps -> Resume liên tiếp trên Android (mỗi chu kỳ đóng socket ở onStop và mở phiên xác thực mới ở onStart/onResume)
        for (int cycle = 1; cycle <= 20; cycle++)
        {
            using var simAndroid = new TcpClient();
            await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
            NetworkStream stream = simAndroid.GetStream();

            string sessionId = await AuthenticateSimulatedAndroidAsync(stream, hostTransport);

            // Android gửi INPUT_CAPABILITIES ngay sau khi xác thực phiên mới (giống hệt TouchInputController.onSessionAuthenticated)
            await WireFraming.WriteJsonFrameAsync(
                stream,
                WireMessageType.InputCapabilities,
                10,
                new InputCapabilitiesPayload(sessionId, "AndroidClient", 10, false, true, true, ["ViewOnly", "DirectTouch", "Trackpad"]));

            // Đọc các bản tin đồng bộ quyền tự động từ Windows Host gửi xuống -> PHẢI có DISPLAY_GEOMETRY và INPUT_ENABLE!
            bool gotDisplayGeometry = false;
            bool gotInputEnable = false;
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (!(gotDisplayGeometry && gotInputEnable) && !readCts.IsCancellationRequested)
            {
                WireFrame? frame = await WireFraming.ReadFrameAsync(stream, readCts.Token);
                Assert.NotNull(frame);
                if (frame!.Type == WireMessageType.DisplayGeometry)
                {
                    gotDisplayGeometry = true;
                }
                else if (frame.Type == WireMessageType.InputEnable)
                {
                    gotInputEnable = true;
                }
            }

            Assert.True(gotDisplayGeometry, $"Chu kỳ {cycle}: thiếu DISPLAY_GEOMETRY khi resume");
            Assert.True(gotInputEnable, $"Chu kỳ {cycle}: thiếu INPUT_ENABLE khi resume");

            // Ngay khi Android chuyển sang background (đóng socket đột ngột), Windows phải giải phóng toàn bộ contact và sẵn sàng cho chu kỳ resume tiếp theo!
            simAndroid.Close();

            while (hostTransport.IsClientAuthenticated)
            {
                await Task.Delay(5);
            }

            Assert.Equal(0, controller.GetSnapshot().ActiveTouchContacts);
        }

        InputRuntimeSnapshot snapAfter20 = controller.GetSnapshot();
        Assert.True(snapAfter20.ResumeRecoveryCount >= 19);

        // Kịch bản bảo mật P0: khi Android đang ở background, người dùng trên PC chuyển Segmented Control về "Chỉ xem" (thu hồi quyền).
        // Khi Android quay lại foreground (chu kỳ 21), Windows Host PHẢI gửi INPUT_DISABLE và từ chối mọi nỗ lực tự nâng quyền từ Android!
        await controller.SelectControlModeUnifiedAsync(RemoteInputMode.ViewOnly, "Revoked while Android backgrounded");
        Assert.False(controller.IsHostInputAllowed);
        Assert.Equal(RemoteInputMode.ViewOnly, controller.ActiveMode);

        using (var simResumedAfterRevoke = new TcpClient())
        {
            await simResumedAfterRevoke.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
            NetworkStream stream = simResumedAfterRevoke.GetStream();
            string sid = await AuthenticateSimulatedAndroidAsync(stream, hostTransport);

            await WireFraming.WriteJsonFrameAsync(
                stream,
                WireMessageType.InputCapabilities,
                20,
                new InputCapabilitiesPayload(sid, "AndroidClient", 10, false, true, true, ["ViewOnly", "DirectTouch", "Trackpad"]));

            bool gotInputDisable = false;
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (!gotInputDisable && !readCts.IsCancellationRequested)
            {
                WireFrame? frame = await WireFraming.ReadFrameAsync(stream, readCts.Token);
                Assert.NotNull(frame);
                if (frame!.Type == WireMessageType.InputDisable)
                {
                    gotInputDisable = true;
                }
            }
            Assert.True(gotInputDisable);

            // Android cố tình gửi INPUT_MODE_CHANGED đòi tự bật DirectTouch -> Windows Host phải từ chối và giữ nguyên ViewOnly!
            await WireFraming.WriteJsonFrameAsync(
                stream,
                WireMessageType.InputModeChanged,
                21,
                new InputModeChangedPayload(sid, 10, "AndroidClient", "DirectTouch", HostInputAllowed: true));

            await Task.Delay(80);
            Assert.False(controller.IsHostInputAllowed);
            Assert.Equal(RemoteInputMode.ViewOnly, controller.ActiveMode);
        }

        await hostTransport.DisconnectAsync("Lifecycle test finished");
    }

    [Fact]
    public void Controlled100ConsecutiveSwipes_PreserveStrictOrdering_ZeroDroppedCriticalEvents_AndZeroResidualContacts()
    {
        // Bài kiểm thử có kiểm soát 100 lượt vuốt liên tiếp (vuốt nhanh/ngắn kiểu TikTok, vuốt chậm/dài kiểu trang web, đổi hướng liên tục lên/xuống)
        // qua InputStateTracker + CoordinateMapper nhằm xác minh tuyệt đối không mất DOWN/UP, không đảo thứ tự MOVE và không rò rỉ contact!
        var tracker = new InputStateTracker();
        var geom = new DisplayInputGeometry(
            DisplayGeneration: 5,
            SourceId: "SYNTHETIC:WINDOW",
            SourceName: "Controlled Swipe Test Window",
            SourceKind: DisplaySourceKind.SyntheticTestWindow,
            VirtualDesktopLeft: 100,
            VirtualDesktopTop: 100,
            SourceWidth: 1340,
            SourceHeight: 800,
            StreamWidth: 1340,
            StreamHeight: 800,
            CodedWidth: 1344,
            CodedHeight: 800,
            DpiScalePercent: 100,
            Orientation: DisplayOrientationKind.Landscape);

        uint seq = 1;
        int completedSwipes = 0;

        for (int swipeIdx = 0; swipeIdx < 100; swipeIdx++)
        {
            bool swipeUp = (swipeIdx % 2) == 0;
            bool fastFlick = (swipeIdx % 3) != 0;
            int moveSteps = fastFlick ? 6 : 18;

            int startY = swipeUp ? 78_000 : 22_000;
            int endY = swipeUp ? 20_000 : 80_000;
            int xNorm = 50_000 + ((swipeIdx % 5) - 2) * 3_000;

            ushort pointerId = (ushort)(swipeIdx % 4);

            // 1) DOWN
            var downPkt = new TouchFramePacket(seq++, 5, swipeIdx * 10_000L, [
                new TouchContactSample(pointerId, TouchContactAction.Down, TouchToolKind.Finger, xNorm, startY, 560, 80, 1)
            ]);
            ResolvedTouchInjectionItem[] downBatch = tracker.BuildTouchInjectionBatch(geom, downPkt, out _);
            Assert.Single(downBatch);
            Assert.Equal(TouchInjectionPhase.Down, downBatch[0].Phase);
            Assert.Equal(1, tracker.ActiveContactCount);

            int prevDesktopY = downBatch[0].DesktopY;

            // 2) Chuỗi MOVE giữ nguyên hướng đơn điệu của lượt vuốt
            for (int step = 1; step <= moveSteps; step++)
            {
                double t = step / (double)(moveSteps + 1);
                int curY = (int)Math.Round(startY + (endY - startY) * t);

                var movePkt = new TouchFramePacket(seq++, 5, swipeIdx * 10_000L + step * 400L, [
                    new TouchContactSample(pointerId, TouchContactAction.Move, TouchToolKind.Finger, xNorm, curY, 580, 80, 1)
                ]);
                ResolvedTouchInjectionItem[] moveBatch = tracker.BuildTouchInjectionBatch(geom, movePkt, out _);
                Assert.Single(moveBatch);
                Assert.Equal(TouchInjectionPhase.UpdateInContact, moveBatch[0].Phase);

                if (swipeUp)
                {
                    Assert.True(moveBatch[0].DesktopY <= prevDesktopY);
                }
                else
                {
                    Assert.True(moveBatch[0].DesktopY >= prevDesktopY);
                }
                prevDesktopY = moveBatch[0].DesktopY;
            }

            // 3) UP kết thúc lượt vuốt -> contact phải được giải phóng về 0 ngay lập tức
            var upPkt = new TouchFramePacket(seq++, 5, swipeIdx * 10_000L + 9_500L, [
                new TouchContactSample(pointerId, TouchContactAction.Up, TouchToolKind.Finger, xNorm, endY, 0, 80, 1)
            ]);
            ResolvedTouchInjectionItem[] upBatch = tracker.BuildTouchInjectionBatch(geom, upPkt, out _);
            Assert.Single(upBatch);
            Assert.Equal(TouchInjectionPhase.Up, upBatch[0].Phase);
            Assert.Equal(0, tracker.ActiveContactCount);

            // 4) Nếu lỡ có gói MOVE trễ đến sau UP -> tracker phải chặn đứng (trả về mảng rỗng, không phát sinh MOVE sau UP!)
            var staleMoveAfterUp = new TouchFramePacket(seq++, 5, swipeIdx * 10_000L + 9_900L, [
                new TouchContactSample(pointerId, TouchContactAction.Move, TouchToolKind.Finger, xNorm, endY, 500, 80, 1)
            ]);
            ResolvedTouchInjectionItem[] staleBatch = tracker.BuildTouchInjectionBatch(geom, staleMoveAfterUp, out _);
            Assert.Empty(staleBatch);
            Assert.Equal(0, tracker.ActiveContactCount);

            completedSwipes++;
        }

        Assert.Equal(100, completedSwipes);
        Assert.Equal(0, tracker.ActiveContactCount);
    }

    private static async Task<string> AuthenticateSimulatedAndroidAsync(NetworkStream clientStream, AdbReverseLoopbackTransport hostTransport)
    {
        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.6.1", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ackFrame = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ackFrame);
        Assert.Equal(WireMessageType.HelloAck, ackFrame!.Type);
        HelloAckPayload? ack = ackFrame.DeserializeJson<HelloAckPayload>();
        Assert.NotNull(ack);
        Assert.True(ack!.Accepted);

        while (!hostTransport.IsClientAuthenticated)
        {
            await Task.Delay(5);
        }

        return ack.SessionId;
    }
}
