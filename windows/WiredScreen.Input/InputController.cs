using System.Diagnostics;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Input;

/// <summary>
/// Bộ điều phối Input trung tâm phía Windows Host (Task 06 — <c>v0.6.0</c>):
/// - Mặc định luôn ở chế độ <see cref="RemoteInputMode.ViewOnly"/> và **TẮT quyền điều khiển** (<c>IsHostInputAllowed = false</c>, không lưu ngầm quyền điều khiển sang lần mở sau).
/// - Khi người dùng chủ động bật "Cho phép điều khiển từ tablet" và chọn chế độ <c>Direct Touch</c> hoặc <c>Trackpad</c> (trên PC hoặc từ menu nổi Android):
///   + <c>Direct Touch</c>: Gọi <see cref="TouchInjectionService"/> (<c>InjectTouchInput</c> đa điểm nguyên bản, không đụng <c>SetCursorPos</c>).
///   + <c>Trackpad</c>: Gọi <see cref="MouseInjectionService"/> (<c>SendInput</c> kẹp chặt trong biên màn hình đang streaming).
/// - Chống kẹt tuyệt đối: tự động hủy mọi touch contact &amp; nhả mọi mouse button do WiredScreen ấn khi ngắt USB, dừng stream, đổi màn hình nguồn,
///   đổi chế độ điều khiển, tắt quyền điều khiển, đóng ứng dụng hoặc khi luồng USB im lặng quá 6 giây (watchdog không ảnh hưởng thao tác nhấn giữ hợp lệ vì Heartbeat chạy mỗi 2.5 giây!).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class InputController : IInputController
{
    private readonly ITransport _transport;
    private readonly TouchInjectionService _touchService;
    private readonly MouseInjectionService _mouseService;
    private readonly InputSessionManager _session;
    private readonly InputStateTracker _tracker;
    private readonly InputDiagnostics _diagnostics;
    private readonly object _gate = new();
    private readonly Timer _silentDisconnectWatchdog;

    private long _lastTransportTrafficTicks;
    private bool _disposed;

    public bool IsHostInputAllowed
    {
        get { lock (_gate) return _session.IsHostInputAllowed; }
    }

    public RemoteInputMode ActiveMode
    {
        get { lock (_gate) return _session.ActiveMode; }
    }

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<InputRuntimeSnapshot>? StateChanged;

    public InputController(
        ITransport transport,
        TouchInjectionService? touchService = null,
        MouseInjectionService? mouseService = null)
    {
        _transport = transport;
        _touchService = touchService ?? new TouchInjectionService();
        _mouseService = mouseService ?? new MouseInjectionService();
        _session = new InputSessionManager();
        _tracker = new InputStateTracker();
        _diagnostics = new InputDiagnostics();
        _lastTransportTrafficTicks = Stopwatch.GetTimestamp();

        _diagnostics.NativeTouchInjectionReady = _touchService.EnsureInitialized(out _);

        _transport.StateChanged += OnTransportStateChanged;
        _transport.PingUpdated += OnTransportPingUpdated;
        _transport.ClientInputCapabilitiesReceived += OnClientInputCapabilitiesReceived;
        _transport.ClientInputModeChanged += OnClientInputModeChanged;
        _transport.ClientTouchFrameReceived += OnClientTouchFrameReceived;
        _transport.ClientTouchCancelAllReceived += OnClientTouchCancelAllReceived;
        _transport.ClientMouseMoveReceived += OnClientMouseMoveReceived;
        _transport.ClientMouseButtonReceived += OnClientMouseButtonReceived;
        _transport.ClientMouseScrollReceived += OnClientMouseScrollReceived;
        _transport.ClientInputStateResetReceived += OnClientInputStateResetReceived;

        _silentDisconnectWatchdog = new Timer(OnWatchdogTick, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public InputRuntimeSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return BuildSnapshotLocked();
        }
    }

    public async Task SetHostInputPermissionAsync(bool allowed, string reason = "Người dùng thay đổi quyền điều khiển")
    {
        InputRuntimeSnapshot snap;
        ulong gen;
        RemoteInputMode syncedMode;

        lock (_gate)
        {
            _session.IsHostInputAllowed = allowed;
            if (!allowed)
            {
                ReleaseAllActiveInputsLocked($"Thu hồi quyền điều khiển ({reason})");
            }
            else if (_session.ActiveMode == RemoteInputMode.ViewOnly)
            {
                // Khi người dùng vừa bật "Cho phép điều khiển từ tablet" lần đầu, chuyển sang Direct Touch làm chế độ điều khiển chính
                _session.ActiveMode = RemoteInputMode.DirectTouch;
            }

            gen = _session.ActiveGeometry?.DisplayGeneration ?? 0;
            syncedMode = _session.EffectiveMode;
            snap = BuildSnapshotLocked();
        }

        EmitLog(allowed
            ? $"[Input] Đã CHO PHÉP điều khiển từ tablet (Chế độ: {FormatModeVi(syncedMode)} | {reason})."
            : $"[Input] Đã TẮT quyền điều khiển từ tablet — Mọi điểm chạm/nút chuột ảo đã được giải phóng ({reason}).");
        StateChanged?.Invoke(this, snap);

        await TrySendInputPermissionAndModeToClientAsync(allowed, syncedMode, gen, reason).ConfigureAwait(false);
    }

    public async Task SetActiveModeFromHostAsync(RemoteInputMode mode, string reason = "Host cập nhật chế độ")
    {
        InputRuntimeSnapshot snap;
        ulong gen;
        bool allowed;

        lock (_gate)
        {
            if (_session.ActiveMode != mode)
            {
                ReleaseAllActiveInputsLocked($"Đổi chế độ điều khiển sang {mode}");
                _session.ActiveMode = mode;
            }

            allowed = _session.IsHostInputAllowed;
            gen = _session.ActiveGeometry?.DisplayGeneration ?? 0;
            snap = BuildSnapshotLocked();
        }

        EmitLog($"[Input] Chế độ điều khiển đặt thành: {FormatModeVi(mode)} ({(allowed ? "Đã cấp quyền" : "Đang khóa quyền trên Host")}).");
        StateChanged?.Invoke(this, snap);

        if (_transport.IsClientAuthenticated)
        {
            try
            {
                var payload = new InputModeChangedPayload(
                    SessionId: _transport.CurrentSessionId,
                    DisplayGeneration: gen,
                    RequestedByRole: "WindowsHost",
                    Mode: mode.ToString(),
                    HostInputAllowed: allowed);
                await _transport.SendControlMessageAsync(WireMessageType.InputModeChanged, payload).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public async Task NotifyStreamStartedAsync(DisplayInputGeometry geometry, string controllingDeviceName)
    {
        InputRuntimeSnapshot snap;
        bool allowed;
        RemoteInputMode effectiveMode;

        lock (_gate)
        {
            // Hủy mọi contact của màn hình/thế hệ trước khi gắn hình học màn hình mới
            ReleaseAllActiveInputsLocked("Chuyển đổi nguồn / thế hệ màn hình phát");

            _session.ActiveSessionId = _transport.CurrentSessionId;
            _session.ControllingDeviceName = string.IsNullOrWhiteSpace(controllingDeviceName) ? "Android Tablet (USB)" : controllingDeviceName;
            _session.ActiveGeometry = geometry;
            _session.IsStreaming = true;
            _lastTransportTrafficTicks = Stopwatch.GetTimestamp();

            allowed = _session.IsHostInputAllowed;
            effectiveMode = _session.EffectiveMode;
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);

        if (_transport.IsClientAuthenticated)
        {
            ActiveVideoContentRect activeRect = CoordinateMapper.ComputeActiveStreamContentRect(
                geometry.SourceWidth,
                geometry.SourceHeight,
                geometry.StreamWidth,
                geometry.StreamHeight);

            try
            {
                var hostCaps = new InputCapabilitiesPayload(
                    SessionId: _transport.CurrentSessionId,
                    Role: "WindowsHost",
                    MaxTouchPoints: WireProtocolConstants.MaxTouchContactsPerFrame,
                    SupportsNativeTouchInjection: _diagnostics.NativeTouchInjectionReady,
                    SupportsStylusHoverAndPressure: true,
                    SupportsTrackpadRelativeMouse: true,
                    SupportedModes: [nameof(RemoteInputMode.ViewOnly), nameof(RemoteInputMode.DirectTouch), nameof(RemoteInputMode.Trackpad)]);
                await _transport.SendControlMessageAsync(WireMessageType.InputCapabilities, hostCaps).ConfigureAwait(false);

                var geomPayload = new DisplayGeometryPayload(
                    SessionId: _transport.CurrentSessionId,
                    DisplayGeneration: geometry.DisplayGeneration,
                    SourceId: geometry.SourceId,
                    SourceName: geometry.SourceName,
                    SourceKind: geometry.SourceKind.ToString(),
                    VirtualDesktopLeft: geometry.VirtualDesktopLeft,
                    VirtualDesktopTop: geometry.VirtualDesktopTop,
                    SourceWidth: geometry.SourceWidth,
                    SourceHeight: geometry.SourceHeight,
                    StreamWidth: geometry.StreamWidth,
                    StreamHeight: geometry.StreamHeight,
                    CodedWidth: geometry.CodedWidth,
                    CodedHeight: geometry.CodedHeight,
                    ActiveContentOffsetX: activeRect.OffsetX,
                    ActiveContentOffsetY: activeRect.OffsetY,
                    ActiveContentWidth: activeRect.Width,
                    ActiveContentHeight: activeRect.Height,
                    DpiScalePercent: geometry.DpiScalePercent,
                    Orientation: geometry.Orientation.ToString());
                await _transport.SendControlMessageAsync(WireMessageType.DisplayGeometry, geomPayload).ConfigureAwait(false);

                await TrySendInputPermissionAndModeToClientAsync(allowed, effectiveMode, geometry.DisplayGeneration, "Stream started").ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public async Task NotifyStreamStoppedAsync(string reason)
    {
        InputRuntimeSnapshot snap;
        ulong gen;
        lock (_gate)
        {
            gen = _session.ActiveGeometry?.DisplayGeneration ?? 0;
            ReleaseAllActiveInputsLocked($"Dừng phát hình ({reason})");
            _session.IsStreaming = false;
            _session.ActiveGeometry = null;
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);

        if (_transport.IsClientAuthenticated)
        {
            try
            {
                await _transport.SendControlMessageAsync(
                    WireMessageType.InputStateReset,
                    new InputStateResetPayload(_transport.CurrentSessionId, gen, reason)).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public Task EmergencyStopInputAsync(string reason)
    {
        return SetHostInputPermissionAsync(allowed: false, reason: reason);
    }

    private void OnTransportPingUpdated(object? sender, double rttMs)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
    }

    private void OnTransportStateChanged(object? sender, ConnectionState state)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        if (state is ConnectionState.Connected)
        {
            InputRuntimeSnapshot snap;
            lock (_gate)
            {
                // Phiên kết nối mới hoặc kết nối lại: reset sạch bộ đếm & contact cũ, KHÔNG tự phát lại input cũ
                ReleaseAllActiveInputsLocked("Thiết lập phiên kết nối USB mới");
                _session.ActiveSessionId = _transport.CurrentSessionId;
                _diagnostics.ResetSessionCounters();
                snap = BuildSnapshotLocked();
            }

            StateChanged?.Invoke(this, snap);
        }
        else if (state is ConnectionState.Reconnecting or ConnectionState.Disconnected or ConnectionState.Error)
        {
            InputRuntimeSnapshot snap;
            lock (_gate)
            {
                ReleaseAllActiveInputsLocked($"Mất kết nối USB ({state})");
                _session.IsStreaming = false;
                snap = BuildSnapshotLocked();
            }

            StateChanged?.Invoke(this, snap);
        }
    }

    private void OnClientInputCapabilitiesReceived(object? sender, InputCapabilitiesPayload caps)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
        EmitLog($"[Input] Năng lực cảm ứng Tablet: tối đa {caps.MaxTouchPoints} điểm chạm, S Pen/Stylus={caps.SupportsStylusHoverAndPressure}, Trackpad={caps.SupportsTrackpadRelativeMouse}.");
    }

    private void OnClientInputModeChanged(object? sender, InputModeChangedPayload req)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        if (!Enum.TryParse<RemoteInputMode>(req.Mode, ignoreCase: true, out RemoteInputMode requestedMode))
        {
            return;
        }

        InputRuntimeSnapshot snap;
        bool allowed;
        ulong gen;
        bool rejectedBecauseLocked = false;

        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Android chuyển chế độ sang {requestedMode}");
            allowed = _session.IsHostInputAllowed;
            gen = _session.ActiveGeometry?.DisplayGeneration ?? req.DisplayGeneration;

            if (!allowed && requestedMode != RemoteInputMode.ViewOnly)
            {
                // Host chưa cấp quyền -> lưu chế độ mong muốn nhưng từ chối kích hoạt, trả thông báo rõ ràng về Android!
                _session.ActiveMode = requestedMode;
                rejectedBecauseLocked = true;
            }
            else
            {
                _session.ActiveMode = requestedMode;
            }

            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);

        if (rejectedBecauseLocked)
        {
            EmitLog($"[Input Security] Tablet yêu cầu chế độ '{FormatModeVi(requestedMode)}' nhưng Windows Host chưa bật 'Cho phép điều khiển từ tablet'. Vẫn giữ Chỉ xem (View Only).");
            _ = Task.Run(async () =>
            {
                try
                {
                    await _transport.SendControlMessageAsync(
                        WireMessageType.InputDisable,
                        new InputPermissionPayload(
                            _transport.CurrentSessionId,
                            gen,
                            Allowed: false,
                            ActiveMode: nameof(RemoteInputMode.ViewOnly),
                            Reason: "Hãy tích bật 'Cho phép điều khiển từ tablet' trên ứng dụng Windows Host trước."));
                }
                catch
                {
                }
            });
        }
        else
        {
            EmitLog($"[Input] Tablet chuyển sang chế độ: {FormatModeVi(requestedMode)}.");
            _ = Task.Run(() => TrySendInputPermissionAndModeToClientAsync(allowed, requestedMode, gen, "Mode accepted by Host"));
        }
    }

    private void OnClientTouchFrameReceived(object? sender, TouchFramePacket packet)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        // Chặn tuyệt đối việc thao tác cảm ứng trên các nguồn thử nghiệm tổng hợp nếu nguồn là màn hình chính công việc chưa được phép,
        // hoặc bất kỳ nguồn nào không được phép điều khiển (Test Pattern nội bộ không có tọa độ desktop thực để inject!)
        ResolvedTouchInjectionItem[] batch;
        InputRuntimeSnapshot? changedSnap = null;

        lock (_gate)
        {
            if (!_session.CanAcceptTouchEvent(_transport.IsClientAuthenticated, _transport.CurrentSessionId, packet.DisplayGeneration, out _))
            {
                _diagnostics.IncrementRejected();
                return;
            }

            DisplayInputGeometry geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                // Nguồn Test Pattern nội bộ không tương ứng với vùng desktop Windows thực tế -> không inject tránh chạm nhầm màn hình nền!
                _diagnostics.IncrementRejected();
                return;
            }

            int prevCount = _tracker.ActiveContactCount;
            bool prevStylus = _diagnostics.StylusDetectedInSession;
            batch = _tracker.BuildTouchInjectionBatch(geom, packet, out bool sawStylus);
            if (sawStylus)
            {
                _diagnostics.StylusDetectedInSession = true;
            }

            _diagnostics.IncrementTouchFrames();
            if (_tracker.ActiveContactCount != prevCount || _diagnostics.StylusDetectedInSession != prevStylus)
            {
                changedSnap = BuildSnapshotLocked();
            }
        }

        if (batch.Length > 0)
        {
            if (!_touchService.TryInjectContacts(batch, out int win32Err) && win32Err != 0)
            {
                EmitLog($"[Input Warning] InjectTouchInput trả về mã lỗi Win32={win32Err} (batch={batch.Length}, ptr0={batch[0].Win32PointerId}, phase0={batch[0].Phase}).");
            }
        }

        if (changedSnap is not null)
        {
            StateChanged?.Invoke(this, changedSnap);
        }
    }

    private void OnClientTouchCancelAllReceived(object? sender, TouchCancelAllPacket cancelPacket)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
        InputRuntimeSnapshot snap;
        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Android gửi TOUCH_CANCEL_ALL (code={cancelPacket.ReasonCode})");
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);
    }

    private void OnClientMouseMoveReceived(object? sender, MouseMovePacket move)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        DisplayInputGeometry geom;
        int moveX;
        int moveY;

        lock (_gate)
        {
            if (!_session.CanAcceptMouseEvent(_transport.IsClientAuthenticated, _transport.CurrentSessionId, move.DisplayGeneration, out _))
            {
                _diagnostics.IncrementRejected();
                return;
            }

            geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                _diagnostics.IncrementRejected();
                return;
            }

            (moveX, moveY) = CoordinateMapper.AccumulateTrackpadRelativeMotion(
                move.DeltaXSubpixel256,
                move.DeltaYSubpixel256,
                geom.DpiScalePercent,
                ref _tracker.TrackpadRemainderX,
                ref _tracker.TrackpadRemainderY);

            _diagnostics.IncrementMouseEvents();
        }

        if (moveX != 0 || moveY != 0)
        {
            _mouseService.MoveRelativeWithinDisplay(geom, moveX, moveY);
        }
    }

    private void OnClientMouseButtonReceived(object? sender, MouseButtonPacket btn)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        DisplayInputGeometry geom;
        InputRuntimeSnapshot snap;

        lock (_gate)
        {
            if (!_session.CanAcceptMouseEvent(_transport.IsClientAuthenticated, _transport.CurrentSessionId, btn.DisplayGeneration, out _))
            {
                _diagnostics.IncrementRejected();
                return;
            }

            geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                _diagnostics.IncrementRejected();
                return;
            }

            _mouseService.EnsureCursorInsideDisplayBeforeButtonOrWheel(geom);

            switch (btn.Action)
            {
                case RemoteMouseButtonAction.Down:
                    if (!_tracker.IsMouseButtonHeldByApp(btn.Button))
                    {
                        _tracker.MarkMouseButtonDown(btn.Button);
                        _mouseService.SendButtonFlag(btn.Button, isDown: true);
                    }
                    break;

                case RemoteMouseButtonAction.Up:
                    if (_tracker.IsMouseButtonHeldByApp(btn.Button))
                    {
                        _tracker.MarkMouseButtonUp(btn.Button);
                        _mouseService.SendButtonFlag(btn.Button, isDown: false);
                    }
                    break;

                case RemoteMouseButtonAction.Click:
                    _mouseService.SendAtomicClick(btn.Button, clickCount: 1);
                    break;

                case RemoteMouseButtonAction.DoubleClick:
                    _mouseService.SendAtomicClick(btn.Button, clickCount: 2);
                    break;
            }

            _diagnostics.IncrementMouseEvents();
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);
    }

    private void OnClientMouseScrollReceived(object? sender, MouseScrollPacket scroll)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        DisplayInputGeometry geom;
        lock (_gate)
        {
            if (!_session.CanAcceptMouseEvent(_transport.IsClientAuthenticated, _transport.CurrentSessionId, scroll.DisplayGeneration, out _))
            {
                _diagnostics.IncrementRejected();
                return;
            }

            geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                _diagnostics.IncrementRejected();
                return;
            }

            _diagnostics.IncrementMouseEvents();
        }

        _mouseService.EnsureCursorInsideDisplayBeforeButtonOrWheel(geom);
        _mouseService.SendWheel(scroll.WheelDeltaX, scroll.WheelDeltaY);
    }

    private void OnClientInputStateResetReceived(object? sender, InputStateResetPayload rst)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
        InputRuntimeSnapshot snap;
        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Client reset input ({rst.Reason})");
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);
    }

    private void OnWatchdogTick(object? state)
    {
        if (_disposed)
        {
            return;
        }

        InputRuntimeSnapshot? snap = null;
        long lastTicks = Interlocked.Read(ref _lastTransportTrafficTicks);

        lock (_gate)
        {
            if (_tracker.HasContactsStalledWithoutTransportTraffic(lastTicks, TimeSpan.FromSeconds(6)))
            {
                ReleaseAllActiveInputsLocked("Watchdog phát hiện luồng USB im lặng > 6s");
                snap = BuildSnapshotLocked();
            }
        }

        if (snap is not null)
        {
            EmitLog("[Input Watchdog] Đã tự động hủy điểm chạm / nhả nút chuột ảo để chống kẹt khi kênh USB phản hồi chậm.");
            StateChanged?.Invoke(this, snap);
        }
    }

    private void ReleaseAllActiveInputsLocked(string reason)
    {
        ResolvedTouchInjectionItem[] cancelTouches = _tracker.ConsumeAllContactsForCancel();
        if (cancelTouches.Length > 0)
        {
            _touchService.TryInjectContacts(cancelTouches, out _);
        }

        IReadOnlyList<RemoteMouseButton> heldButtons = _tracker.ConsumeAllHeldMouseButtons();
        foreach (RemoteMouseButton b in heldButtons)
        {
            _mouseService.SendButtonFlag(b, isDown: false);
        }
    }

    private async Task TrySendInputPermissionAndModeToClientAsync(bool allowed, RemoteInputMode effectiveMode, ulong gen, string reason)
    {
        if (!_transport.IsClientAuthenticated)
        {
            return;
        }

        try
        {
            WireMessageType msgType = allowed ? WireMessageType.InputEnable : WireMessageType.InputDisable;
            var payload = new InputPermissionPayload(
                SessionId: _transport.CurrentSessionId,
                DisplayGeneration: gen,
                Allowed: allowed,
                ActiveMode: effectiveMode.ToString(),
                Reason: reason);
            await _transport.SendControlMessageAsync(msgType, payload).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private InputRuntimeSnapshot BuildSnapshotLocked()
    {
        RemoteInputMode eff = _session.EffectiveMode;
        string status;
        if (!_transport.IsClientAuthenticated)
        {
            status = "Chưa kết nối USB (Khóa điều khiển)";
        }
        else if (!_session.IsHostInputAllowed)
        {
            status = "Đang khóa trên Windows (Chỉ xem — Chưa tích cho phép điều khiển)";
        }
        else if (!_session.IsStreaming)
        {
            status = $"Đã cấp quyền ({FormatModeVi(_session.ActiveMode)}) — Chờ Bắt đầu phát hình";
        }
        else
        {
            string stylusNote = _diagnostics.StylusDetectedInSession ? " | Đã nhận S Pen" : string.Empty;
            status = $"Đang hoạt động: {FormatModeVi(eff)} | Điểm chạm: {_tracker.ActiveContactCount} | Gói Touch/Mouse: {_diagnostics.TotalTouchFramesProcessed}/{_diagnostics.TotalMouseEventsProcessed}{stylusNote}";
        }

        return new InputRuntimeSnapshot(
            IsHostInputAllowed: _session.IsHostInputAllowed,
            ActiveMode: _session.ActiveMode,
            ControllingDeviceName: _session.ControllingDeviceName,
            StatusSummary: status,
            ActiveTouchContacts: _tracker.ActiveContactCount,
            HeldMouseButtonsMask: _tracker.HeldMouseButtonsMask,
            TotalTouchFramesProcessed: _diagnostics.TotalTouchFramesProcessed,
            TotalMouseEventsProcessed: _diagnostics.TotalMouseEventsProcessed,
            DroppedOrRejectedEvents: _diagnostics.DroppedOrRejectedEvents,
            NativeTouchInjectionReady: _diagnostics.NativeTouchInjectionReady,
            StylusDetectedInSession: _diagnostics.StylusDetectedInSession);
    }

    public static string FormatModeVi(RemoteInputMode mode) => mode switch
    {
        RemoteInputMode.DirectTouch => "Cảm ứng trực tiếp (Direct Touch)",
        RemoteInputMode.Trackpad => "Bàn di chuột (Trackpad)",
        _ => "Chỉ xem (View Only)"
    };

    private void EmitLog(string msg) => LogEmitted?.Invoke(this, msg);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _silentDisconnectWatchdog.Dispose();

        _transport.StateChanged -= OnTransportStateChanged;
        _transport.PingUpdated -= OnTransportPingUpdated;
        _transport.ClientInputCapabilitiesReceived -= OnClientInputCapabilitiesReceived;
        _transport.ClientInputModeChanged -= OnClientInputModeChanged;
        _transport.ClientTouchFrameReceived -= OnClientTouchFrameReceived;
        _transport.ClientTouchCancelAllReceived -= OnClientTouchCancelAllReceived;
        _transport.ClientMouseMoveReceived -= OnClientMouseMoveReceived;
        _transport.ClientMouseButtonReceived -= OnClientMouseButtonReceived;
        _transport.ClientMouseScrollReceived -= OnClientMouseScrollReceived;
        _transport.ClientInputStateResetReceived -= OnClientInputStateResetReceived;

        lock (_gate)
        {
            ReleaseAllActiveInputsLocked("InputController Dispose");
        }

        _touchService.Dispose();
    }
}
