using System.Diagnostics;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Input;

/// <summary>
/// Bộ điều phối Input trung tâm phía Windows Host (Task 06A — <c>v0.6.1</c>):
/// - UX-01 &amp; Bảo mật Host-Authoritative:
///   + Lựa chọn chế độ thống nhất 3 trạng thái trên Windows (<c>Chỉ xem</c> / <c>Cảm ứng trực tiếp</c> / <c>Bàn di chuột</c>):
///     chọn <c>Chỉ xem</c> đồng nghĩa thu hồi quyền điều khiển (<c>IsHostInputAllowed = false</c>) và giải phóng toàn bộ contact/nút chuột;
///     chọn <c>Cảm ứng trực tiếp</c> hoặc <c>Bàn di chuột</c> trên Windows là hành động cấp quyền tường minh của người dùng cho phiên hiện tại.
///   + Android Client **không bao giờ** có thể tự nâng quyền từ <c>Chỉ xem</c> sang chế độ có điều khiển nếu Windows Host đang ở <c>Chỉ xem</c>;
///     khi Windows đã cấp quyền, Android có thể tạm ngừng về <c>Chỉ xem</c> từ menu ẩn 3 ngón rồi bật lại chế độ điều khiển mà không cần ra PC,
///     nhưng nếu người dùng trên Windows đã chủ động chuyển về <c>Chỉ xem</c> (thu hồi quyền), mọi yêu cầu bật lại từ Android đều bị từ chối!
/// - Khắc phục triệt để BUG-03 (Touch Input Lost After App Resume):
///   + Tách <c>IsHostStreamingActive</c> khỏi kết nối socket tạm thời: khi Android bấm Home / Recent Apps / tắt màn hình rồi quay lại
///     (<c>ConnectionState.Reconnecting -> Connected</c> với xác thực HMAC mới), Host giải phóng sạch contact cũ khi mất kết nối
///     và **tự động đồng bộ lại ngay** <c>INPUT_CAPABILITIES + DISPLAY_GEOMETRY + INPUT_ENABLE/INPUT_DISABLE + INPUT_MODE_CHANGED</c>
///     ngay khi phiên mới xác thực xong (hoặc khi nhận <c>INPUT_CAPABILITIES</c> từ Android sau resume), khôi phục cảm ứng tức thì 100%!
///   + Khi phiên bị ngắt hẳn trên Host (<c>ConnectionState.Disconnected</c>), quyền điều khiển tự động khóa lại về <c>Chỉ xem</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class InputController : IInputController
{
    private readonly ITransport _transport;
    private readonly ITouchInjectionService _touchService;
    private readonly MouseInjectionService _mouseService;
    private readonly InputSessionManager _session;
    private readonly InputStateTracker _tracker;
    private readonly InputDiagnostics _diagnostics;
    private readonly object _gate = new();
    private readonly Timer _silentDisconnectWatchdog;

    // Phân biệt "Windows Host chưa cấp quyền / đã thu hồi quyền" với "Tablet tạm dừng điều khiển từ menu ẩn trong phiên đã được Host cấp quyền"
    private bool _tabletTemporarilyPausedWhileHostAuthorized;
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

    public bool IsDiagnosticsEnabled
    {
        get => _diagnostics.Enabled;
        set
        {
            if (_diagnostics.Enabled != value)
            {
                _diagnostics.Enabled = value;
                EmitLog(value
                    ? "[Input Diagnostics] Đã BẬT chế độ chẩn đoán cảm ứng cục bộ (không ghi nội dung màn hình hay lịch sử tọa độ)."
                    : "[Input Diagnostics] Đã TẮT chế độ chẩn đoán cảm ứng.");
                StateChanged?.Invoke(this, GetSnapshot());
            }
        }
    }

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<InputRuntimeSnapshot>? StateChanged;

    public InputController(
        ITransport transport,
        ITouchInjectionService? touchService = null,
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

    /// <summary>
    /// Phương thức UX-01 thống nhất cho Segmented Control trên Windows Host:
    /// - Chọn <see cref="RemoteInputMode.ViewOnly"/>: Thu hồi hoàn toàn quyền điều khiển (<c>IsHostInputAllowed = false</c>), hủy mọi contact &amp; nhả mọi nút chuột.
    /// - Chọn <see cref="RemoteInputMode.DirectTouch"/> hoặc <see cref="RemoteInputMode.Trackpad"/>: Hành động cấp quyền rõ ràng từ người dùng trên Host.
    /// </summary>
    public async Task SelectControlModeUnifiedAsync(RemoteInputMode mode, string reason = "Người dùng chọn chế độ điều khiển")
    {
        InputRuntimeSnapshot snap;
        ulong gen;
        bool allowed;

        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Windows chọn chế độ {mode} ({reason})");
            _tabletTemporarilyPausedWhileHostAuthorized = false;

            if (mode == RemoteInputMode.ViewOnly)
            {
                _session.IsHostInputAllowed = false;
                _session.ActiveMode = RemoteInputMode.ViewOnly;
            }
            else
            {
                _session.IsHostInputAllowed = true;
                _session.ActiveMode = mode;
                _session.LastGrantedInteractiveMode = mode;
                if (mode == RemoteInputMode.DirectTouch)
                {
                    _diagnostics.NativeTouchInjectionReady = _touchService.EnsureInitialized(out _);
                }
            }

            allowed = _session.IsHostInputAllowed;
            gen = _session.ActiveGeometry?.DisplayGeneration ?? 0;
            snap = BuildSnapshotLocked();
        }

        EmitLog(allowed
            ? $"[Input] Đã chọn chế độ '{FormatModeVi(mode)}' trên Windows (Đã cấp quyền điều khiển | {reason})."
            : $"[Input] Đã chuyển về 'Chỉ xem' trên Windows — Thu hồi quyền điều khiển & giải phóng toàn bộ điểm chạm ({reason}).");
        StateChanged?.Invoke(this, snap);

        await SyncFullInputStateToClientAsync(reason).ConfigureAwait(false);
    }

    public Task SetHostInputPermissionAsync(bool allowed, string reason = "Người dùng thay đổi quyền điều khiển")
    {
        RemoteInputMode targetMode;
        lock (_gate)
        {
            targetMode = allowed
                ? (_session.ActiveMode != RemoteInputMode.ViewOnly ? _session.ActiveMode : _session.LastGrantedInteractiveMode)
                : RemoteInputMode.ViewOnly;
        }

        return SelectControlModeUnifiedAsync(targetMode, reason);
    }

    public async Task SetActiveModeFromHostAsync(RemoteInputMode mode, string reason = "Host cập nhật chế độ")
    {
        InputRuntimeSnapshot snap;
        lock (_gate)
        {
            if (_session.ActiveMode != mode)
            {
                ReleaseAllActiveInputsLocked($"Đổi chế độ sang {mode}");
                _session.ActiveMode = mode;
                if (mode != RemoteInputMode.ViewOnly)
                {
                    _session.LastGrantedInteractiveMode = mode;
                }
            }

            snap = BuildSnapshotLocked();
        }

        EmitLog($"[Input] Chế độ điều khiển cập nhật thành: {FormatModeVi(mode)}.");
        StateChanged?.Invoke(this, snap);
        await SyncFullInputStateToClientAsync(reason).ConfigureAwait(false);
    }

    public async Task NotifyStreamStartedAsync(DisplayInputGeometry geometry, string controllingDeviceName)
    {
        InputRuntimeSnapshot snap;

        lock (_gate)
        {
            ReleaseAllActiveInputsLocked("Chuyển đổi nguồn / thế hệ màn hình phát");

            _session.ActiveSessionId = _transport.CurrentSessionId;
            _session.ControllingDeviceName = string.IsNullOrWhiteSpace(controllingDeviceName) ? "Android Tablet (USB)" : controllingDeviceName;
            _session.ActiveGeometry = geometry;
            _session.IsHostStreamingActive = true;
            _lastTransportTrafficTicks = Stopwatch.GetTimestamp();

            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);
        await SyncFullInputStateToClientAsync("Stream started").ConfigureAwait(false);
    }

    public async Task NotifyDisplayGeometryChangedAsync(DisplayInputGeometry updatedGeometry, string reason)
    {
        InputRuntimeSnapshot snap;
        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Cập nhật hình học màn hình ({reason})");
            _diagnostics.NativeTouchInjectionReady = _touchService.TryReinitialize(out _);
            if (_session.IsHostStreamingActive)
            {
                _session.ActiveGeometry = updatedGeometry;
            }

            snap = BuildSnapshotLocked();
        }

        EmitLog($"[Input] Đã đồng bộ lại tọa độ màn hình đích ({updatedGeometry.SourceName}: origin=({updatedGeometry.VirtualDesktopLeft},{updatedGeometry.VirtualDesktopTop}), size={updatedGeometry.SourceWidth}x{updatedGeometry.SourceHeight}, DPI={updatedGeometry.DpiScalePercent}%, gen={updatedGeometry.DisplayGeneration}).");
        StateChanged?.Invoke(this, snap);
        await SyncFullInputStateToClientAsync($"Display geometry changed ({reason})").ConfigureAwait(false);
    }

    public async Task NotifyStreamStoppedAsync(string reason)
    {
        InputRuntimeSnapshot snap;
        ulong gen;
        lock (_gate)
        {
            gen = _session.ActiveGeometry?.DisplayGeneration ?? 0;
            ReleaseAllActiveInputsLocked($"Dừng phát hình ({reason})");
            _session.IsHostStreamingActive = false;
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
        return SelectControlModeUnifiedAsync(RemoteInputMode.ViewOnly, reason);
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
            bool shouldResyncActiveStream;
            lock (_gate)
            {
                // Kết nối mới hoặc kết nối lại sau App Resume: giải phóng sạch mọi contact cũ, đảm bảo TouchInjection sẵn sàng và cập nhật SessionId mới!
                ReleaseAllActiveInputsLocked("Thiết lập phiên kết nối USB đã xác thực");
                _diagnostics.NativeTouchInjectionReady = _touchService.EnsureInitialized(out _);
                string newSessionId = _transport.CurrentSessionId;
                string prevAuthSessionId = _session.LastAuthenticatedSessionId;
                _session.ActiveSessionId = newSessionId;
                _session.LastAuthenticatedSessionId = newSessionId;

                shouldResyncActiveStream = _session.IsHostStreamingActive && _session.ActiveGeometry is not null;
                if (shouldResyncActiveStream && !string.IsNullOrEmpty(prevAuthSessionId) && prevAuthSessionId != newSessionId)
                {
                    _diagnostics.IncrementResumeRecovery();
                }

                snap = BuildSnapshotLocked();
            }

            StateChanged?.Invoke(this, snap);

            if (shouldResyncActiveStream)
            {
                // BUG-03 FIX: Nếu Windows vẫn đang phát hình khi Android vừa quay lại foreground và xác thực lại thành công,
                // đồng bộ lại ngay DISPLAY_GEOMETRY + quyền điều khiển hiện tại của Host!
                _ = Task.Run(() => SyncFullInputStateToClientAsync("Resync after authenticated Android resume"));
            }
        }
        else if (state is ConnectionState.Reconnecting)
        {
            // Android tạm vào background (Home / Recent Apps / khóa màn hình) hoặc cáp chập chờn:
            // Giải phóng NGAY LẬP TỨC toàn bộ contact & nút chuột trên Windows để không bao giờ kẹt kéo thả,
            // xóa ActiveSessionId cũ để không chấp nhận bất kỳ gói tồn đọng chưa xác thực lại nào,
            // NHƯNG GIỮ NGUYÊN _session.IsHostStreamingActive và cấu hình quyền hiện tại của Host (nếu người dùng không thu hồi)!
            InputRuntimeSnapshot snap;
            lock (_gate)
            {
                ReleaseAllActiveInputsLocked("Android tạm ngắt kết nối / chuyển sang background");
                _session.ActiveSessionId = string.Empty;
                snap = BuildSnapshotLocked();
            }

            StateChanged?.Invoke(this, snap);
        }
        else if (state is ConnectionState.Disconnected or ConnectionState.Error)
        {
            // Ngắt hẳn phiên kết nối trên Host -> khóa hoàn toàn quyền điều khiển về Chỉ xem cho phiên tiếp theo!
            InputRuntimeSnapshot snap;
            lock (_gate)
            {
                ReleaseAllActiveInputsLocked($"Phiên kết nối kết thúc ({state})");
                _session.ActiveSessionId = string.Empty;
                _session.LastAuthenticatedSessionId = string.Empty;
                _session.IsHostStreamingActive = false;
                _session.ActiveGeometry = null;
                _session.IsHostInputAllowed = false;
                _session.ActiveMode = RemoteInputMode.ViewOnly;
                _tabletTemporarilyPausedWhileHostAuthorized = false;
                _diagnostics.ResetSessionCounters();
                snap = BuildSnapshotLocked();
            }

            StateChanged?.Invoke(this, snap);
        }
    }

    private void OnClientInputCapabilitiesReceived(object? sender, InputCapabilitiesPayload caps)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
        EmitLog($"[Input] Tablet kết nối năng lực cảm ứng: tối đa {caps.MaxTouchPoints} điểm chạm, S Pen={caps.SupportsStylusHoverAndPressure}, Trackpad={caps.SupportsTrackpadRelativeMouse}.");

        // BUG-03 FIX (Điểm đồng bộ hai pha chắc chắn 100%):
        // Ngay khi Android gửi INPUT_CAPABILITIES (lúc vừa mở lại app từ Home/Recent Apps hoặc vừa xác thực xong),
        // phản hồi ngay trạng thái DISPLAY_GEOMETRY + quyền điều khiển thực tế hiện hành của Windows Host!
        _ = Task.Run(() => SyncFullInputStateToClientAsync("Client capabilities handshake sync"));
    }

    private void OnClientInputModeChanged(object? sender, InputModeChangedPayload req)
    {
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());

        if (!Enum.TryParse<RemoteInputMode>(req.Mode, ignoreCase: true, out RemoteInputMode requestedMode))
        {
            return;
        }

        InputRuntimeSnapshot snap;
        ulong gen;
        bool rejectedBecauseHostLocked = false;
        bool hostAllowedAfter;
        RemoteInputMode activeModeAfter;

        lock (_gate)
        {
            ReleaseAllActiveInputsLocked($"Tablet yêu cầu chuyển chế độ sang {requestedMode}");
            gen = _session.ActiveGeometry?.DisplayGeneration ?? req.DisplayGeneration;

            if (requestedMode == RemoteInputMode.ViewOnly)
            {
                // Tablet chủ động chọn "Tạm ngừng điều khiển / Chỉ xem" từ menu ẩn 3 ngón:
                // Nếu trước đó Host đang cho phép điều khiển, ghi nhận trạng thái tạm dừng của tablet để tablet có thể tiếp tục lại trong cùng phiên,
                // trừ khi người dùng trên Windows bấm chọn [Chỉ xem] thu hồi hẳn quyền!
                if (_session.IsHostInputAllowed)
                {
                    _tabletTemporarilyPausedWhileHostAuthorized = true;
                }

                _session.ActiveMode = RemoteInputMode.ViewOnly;
            }
            else
            {
                // Tablet yêu cầu Cảm ứng trực tiếp hoặc Bàn di chuột:
                // CHỈ CHẤP NHẬN khi Windows Host đã cấp quyền cho phiên này (_session.IsHostInputAllowed == true)!
                if (!_session.IsHostInputAllowed)
                {
                    rejectedBecauseHostLocked = true;
                    _session.ActiveMode = RemoteInputMode.ViewOnly;
                }
                else
                {
                    _tabletTemporarilyPausedWhileHostAuthorized = false;
                    _session.ActiveMode = requestedMode;
                    _session.LastGrantedInteractiveMode = requestedMode;
                }
            }

            hostAllowedAfter = _session.IsHostInputAllowed;
            activeModeAfter = _session.ActiveMode;
            snap = BuildSnapshotLocked();
        }

        StateChanged?.Invoke(this, snap);

        if (rejectedBecauseHostLocked)
        {
            EmitLog($"[Input Security] Từ chối yêu cầu '{FormatModeVi(requestedMode)}' từ tablet vì Windows Host đang đặt ở chế độ 'Chỉ xem'.");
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
                            Reason: "Hãy chọn 'Cảm ứng trực tiếp' hoặc 'Bàn di chuột' trên ứng dụng Windows trước."));
                }
                catch
                {
                }
            });
        }
        else
        {
            EmitLog($"[Input] Đồng bộ chế độ điều khiển với tablet: {FormatModeVi(activeModeAfter)}.");
            _ = Task.Run(() => SyncFullInputStateToClientAsync("Mode accepted by Host"));
        }
    }

    private void OnClientTouchFrameReceived(object? sender, TouchFramePacket packet)
    {
        long t0 = _diagnostics.Enabled ? Stopwatch.GetTimestamp() : 0;
        Interlocked.Exchange(ref _lastTransportTrafficTicks, Stopwatch.GetTimestamp());
        _diagnostics.RecordTouchReceived(packet.Contacts.Length);

        bool hasCriticalLifecycle = false;
        for (int i = 0; i < packet.Contacts.Length; i++)
        {
            if (packet.Contacts[i].Action is TouchContactAction.Down or TouchContactAction.Up or TouchContactAction.Cancel)
            {
                hasCriticalLifecycle = true;
                break;
            }
        }

        TouchBatchPlan plan;
        DisplayInputGeometry? diagGeom = null;
        string diagSessionState = string.Empty;
        InputRuntimeSnapshot? changedSnap = null;

        lock (_gate)
        {
            if (!_session.CanAcceptTouchEvent(_transport.IsClientAuthenticated, _transport.CurrentSessionId, packet.DisplayGeneration, out _))
            {
                _diagnostics.IncrementRejected();
                if (hasCriticalLifecycle) _diagnostics.IncrementDroppedCritical();
                return;
            }

            DisplayInputGeometry geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                _diagnostics.IncrementRejected();
                if (hasCriticalLifecycle) _diagnostics.IncrementDroppedCritical();
                return;
            }

            int prevCount = _tracker.ActiveContactCount;
            bool prevStylus = _diagnostics.StylusDetectedInSession;
            plan = _tracker.PrepareTouchInjectionBatch(geom, packet);
            if (plan.SawStylus)
            {
                _diagnostics.StylusDetectedInSession = true;
            }

            bool injectedOk = true;
            int win32Err = 0;
            if (plan.Batch.Length > 0)
            {
                injectedOk = _touchService.TryInjectContacts(plan.Batch, out win32Err);

                // Phân biệt ERROR_NOT_READY (21) với ERROR_INVALID_PARAMETER (87):
                // - Lỗi 21 (tạm chưa sẵn sàng sau đổi desktop/display): cho phép tái khởi tạo và thử lại tối đa 1 lần.
                // - Lỗi 87 (tham số không hợp lệ): TUYỆT ĐỐI không retry để tránh vòng lặp lỗi!
                if (!injectedOk && win32Err == 21 /* ERROR_NOT_READY */)
                {
                    if (_touchService.TryReinitialize(out _))
                    {
                        injectedOk = _touchService.TryInjectContacts(plan.Batch, out win32Err);
                    }
                }

                _tracker.CommitTouchInjectionResult(plan, injectedOk);
            }

            int prevConsecutiveFailures = _diagnostics.ConsecutiveNativeFailures;
            _diagnostics.IncrementTouchFrames();
            if (plan.Batch.Length > 0)
            {
                if (injectedOk)
                {
                    _diagnostics.RecordTouchInjected(plan.Batch.Length);
                }
                else
                {
                    // Phase D: Không cộng trùng lỗi native vào DroppedCriticalEvents (Dropped chỉ đếm gói bị cổng phiên/quyền/generation loại bỏ)
                    _diagnostics.RecordFailedInjection(win32Err);
                    if (win32Err != 0)
                    {
                        uint flagsHex = TouchInjectionService.BuildPointerFlags(plan.Batch[0].Phase);
                        string errKind = win32Err == 87 ? "ERROR_INVALID_PARAMETER" : (win32Err == 21 ? "ERROR_NOT_READY" : "WIN32_ERR");
                        EmitLog($"[Input Warning] InjectTouchInput thất bại: Win32={win32Err} ({errKind}) | batch={plan.Batch.Length}, ptr0={plan.Batch[0].Win32PointerId}, phase0={plan.Batch[0].Phase}, flags=0x{flagsHex:X8}.");
                    }
                }
            }

            if (_diagnostics.Enabled && plan.Batch.Length > 0)
            {
                diagGeom = geom;
                diagSessionState = _session.DescribeSessionState(_transport.IsClientAuthenticated);
                uint flagsHex = TouchInjectionService.BuildPointerFlags(plan.Batch[0].Phase);
                ActiveVideoContentRect contentRect = CoordinateMapper.ComputeActiveStreamContentRect(
                    geom.SourceWidth, geom.SourceHeight, geom.StreamWidth, geom.StreamHeight);
                EmitLog(
                    $"[Input Diag] State={diagSessionState} | Target=({geom.VirtualDesktopLeft},{geom.VirtualDesktopTop},{geom.SourceWidth}x{geom.SourceHeight},DPI={geom.DpiScalePercent}%) | " +
                    $"VideoRect=({contentRect.OffsetX},{contentRect.OffsetY},{contentRect.Width}x{contentRect.Height}) | " +
                    $"Ptr0={plan.Batch[0].Win32PointerId}, Phase={plan.Batch[0].Phase}, Flags=0x{flagsHex:X8}, Ok={injectedOk}, Win32Err={win32Err}, ActiveContacts={_tracker.ActiveContactCount} | " +
                    $"{_touchService.GetNativeStructDiagnostics()}");
            }

            if (_tracker.ActiveContactCount != prevCount ||
                _diagnostics.StylusDetectedInSession != prevStylus ||
                _diagnostics.ConsecutiveNativeFailures != prevConsecutiveFailures ||
                _diagnostics.Enabled)
            {
                changedSnap = BuildSnapshotLocked();
            }
        }

        if (t0 != 0)
        {
            _diagnostics.RecordProcessingDurationTicks(Stopwatch.GetTimestamp() - t0);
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
        long t0 = _diagnostics.Enabled ? Stopwatch.GetTimestamp() : 0;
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

        if (t0 != 0)
        {
            _diagnostics.RecordProcessingDurationTicks(Stopwatch.GetTimestamp() - t0);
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
                _diagnostics.IncrementDroppedCritical();
                return;
            }

            geom = _session.ActiveGeometry!;
            if (geom.SourceKind == DisplaySourceKind.SyntheticTestPattern)
            {
                _diagnostics.IncrementRejected();
                _diagnostics.IncrementDroppedCritical();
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

    private async Task SyncFullInputStateToClientAsync(string reason)
    {
        if (!_transport.IsClientAuthenticated)
        {
            return;
        }

        string sessionId;
        bool allowed;
        RemoteInputMode activeMode;
        bool isStreaming;
        DisplayInputGeometry? geom;

        lock (_gate)
        {
            sessionId = _transport.CurrentSessionId;
            _session.ActiveSessionId = sessionId;
            allowed = _session.IsHostInputAllowed;
            activeMode = _session.ActiveMode;
            isStreaming = _session.IsHostStreamingActive;
            geom = _session.ActiveGeometry;
        }

        try
        {
            var hostCaps = new InputCapabilitiesPayload(
                SessionId: sessionId,
                Role: "WindowsHost",
                MaxTouchPoints: WireProtocolConstants.MaxTouchContactsPerFrame,
                SupportsNativeTouchInjection: _diagnostics.NativeTouchInjectionReady,
                SupportsStylusHoverAndPressure: true,
                SupportsTrackpadRelativeMouse: true,
                SupportedModes: [nameof(RemoteInputMode.ViewOnly), nameof(RemoteInputMode.DirectTouch), nameof(RemoteInputMode.Trackpad)]);
            await _transport.SendControlMessageAsync(WireMessageType.InputCapabilities, hostCaps).ConfigureAwait(false);

            if (isStreaming && geom is not null)
            {
                ActiveVideoContentRect activeRect = CoordinateMapper.ComputeActiveStreamContentRect(
                    geom.SourceWidth,
                    geom.SourceHeight,
                    geom.StreamWidth,
                    geom.StreamHeight);

                var geomPayload = new DisplayGeometryPayload(
                    SessionId: sessionId,
                    DisplayGeneration: geom.DisplayGeneration,
                    SourceId: geom.SourceId,
                    SourceName: geom.SourceName,
                    SourceKind: geom.SourceKind.ToString(),
                    VirtualDesktopLeft: geom.VirtualDesktopLeft,
                    VirtualDesktopTop: geom.VirtualDesktopTop,
                    SourceWidth: geom.SourceWidth,
                    SourceHeight: geom.SourceHeight,
                    StreamWidth: geom.StreamWidth,
                    StreamHeight: geom.StreamHeight,
                    CodedWidth: geom.CodedWidth,
                    CodedHeight: geom.CodedHeight,
                    ActiveContentOffsetX: activeRect.OffsetX,
                    ActiveContentOffsetY: activeRect.OffsetY,
                    ActiveContentWidth: activeRect.Width,
                    ActiveContentHeight: activeRect.Height,
                    DpiScalePercent: geom.DpiScalePercent,
                    Orientation: geom.Orientation.ToString());
                await _transport.SendControlMessageAsync(WireMessageType.DisplayGeometry, geomPayload).ConfigureAwait(false);
            }

            ulong genId = geom?.DisplayGeneration ?? 0;
            WireMessageType permMsgType = allowed ? WireMessageType.InputEnable : WireMessageType.InputDisable;
            string clientHintReason = allowed
                ? reason
                : "Chọn 'Cảm ứng trực tiếp' hoặc 'Bàn di chuột' trên máy tính Windows để bật điều khiển.";

            await _transport.SendControlMessageAsync(
                permMsgType,
                new InputPermissionPayload(
                    SessionId: sessionId,
                    DisplayGeneration: genId,
                    Allowed: allowed,
                    ActiveMode: activeMode.ToString(),
                    Reason: clientHintReason)).ConfigureAwait(false);

            await _transport.SendControlMessageAsync(
                WireMessageType.InputModeChanged,
                new InputModeChangedPayload(
                    SessionId: sessionId,
                    DisplayGeneration: genId,
                    RequestedByRole: "WindowsHost",
                    Mode: activeMode.ToString(),
                    HostInputAllowed: allowed)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private InputRuntimeSnapshot BuildSnapshotLocked()
    {
        bool auth = _transport.IsClientAuthenticated;
        string status;
        if (!auth)
        {
            status = _session.IsHostStreamingActive
                ? "Tạm chờ tablet kết nối lại — Đã giải phóng điểm chạm cũ"
                : "Chưa kết nối thiết bị USB";
        }
        else if (!_session.IsHostInputAllowed || _session.ActiveMode == RemoteInputMode.ViewOnly)
        {
            status = _tabletTemporarilyPausedWhileHostAuthorized
                ? "Tạm ngừng điều khiển từ tablet (Chỉ xem)"
                : "Chế độ Chỉ xem (Tablet không điều khiển máy tính)";
        }
        else if (!_session.IsHostStreamingActive)
        {
            status = $"Sẵn sàng: {FormatModeVi(_session.ActiveMode)} — Sẽ kích hoạt ngay khi bắt đầu phát hình";
        }
        else if (_session.ActiveMode == RemoteInputMode.DirectTouch && _diagnostics.ConsecutiveNativeFailures > 0)
        {
            status = $"CẢNH BÁO: Lỗi tiêm cảm ứng Windows (Win32={_diagnostics.LastNativeWin32Error}) — Từ chối {_diagnostics.ConsecutiveNativeFailures} lô liên tiếp";
        }
        else
        {
            string stylusNote = _diagnostics.StylusDetectedInSession ? " | S Pen" : string.Empty;
            status = $"Đang điều khiển: {FormatModeVi(_session.ActiveMode)} | Điểm chạm đang giữ: {_tracker.ActiveContactCount}{stylusNote}";
        }

        if (_diagnostics.Enabled)
        {
            status += $" || [Chẩn đoán] Nhận={_diagnostics.TouchEventsReceived} Tiêm={_diagnostics.TouchEventsInjected} LỗiNative={_diagnostics.FailedInjectionCount}(Win32={_diagnostics.LastNativeWin32Error}) TừChối={_diagnostics.DroppedCriticalEvents} KhôiPhụcResume={_diagnostics.ResumeRecoveryCount} XửLý={_diagnostics.AverageProcessingMicroseconds:0.0}µs";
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
            StylusDetectedInSession: _diagnostics.StylusDetectedInSession,
            DiagnosticsEnabled: _diagnostics.Enabled,
            TouchEventsReceived: _diagnostics.TouchEventsReceived,
            TouchEventsInjected: _diagnostics.TouchEventsInjected,
            FailedInjectionCount: _diagnostics.FailedInjectionCount,
            DroppedCriticalEvents: _diagnostics.DroppedCriticalEvents,
            InputQueueDepth: 0,
            ResumeRecoveryCount: _diagnostics.ResumeRecoveryCount,
            InputSessionState: _session.DescribeSessionState(auth),
            AverageHostProcessingUs: _diagnostics.AverageProcessingMicroseconds,
            LastNativeWin32Error: _diagnostics.LastNativeWin32Error,
            ConsecutiveNativeFailures: _diagnostics.ConsecutiveNativeFailures);
    }

    public static string FormatModeVi(RemoteInputMode mode) => mode switch
    {
        RemoteInputMode.DirectTouch => "Cảm ứng trực tiếp",
        RemoteInputMode.Trackpad => "Bàn di chuột",
        _ => "Chỉ xem"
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
