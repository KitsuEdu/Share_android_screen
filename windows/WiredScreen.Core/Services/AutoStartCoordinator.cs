namespace WiredScreen.Core.Services;

public enum AutoStartActionKind
{
    None,
    StartNow,
    WaitPending,
    Blocked,
    Failed
}

public sealed record AutoStartInputs(
    bool AutoStartSettingEnabled,
    bool OneClickRequested,
    bool IsDeviceTrusted,
    bool IsManualStopSuppressed,
    bool IsManualDisconnectSuppressed,
    bool IsTransportConnectedAndAuthenticated,
    bool IsDisplaySourceReady,
    bool IsDisplayDiscoveryCompleted,
    bool IsStreamingActive,
    bool IsBusy,
    bool IsShuttingDown,
    bool IsInGracePeriod,
    bool IsStartInFlight,
    string? DisplayUnavailableReason = null);

public sealed record AutoStartDecision(
    AutoStartActionKind Kind,
    string Reason,
    string? StageStatus = null,
    long SessionGeneration = 0);

/// <summary>
/// Thread-safe, pure, event-driven state machine coordinating automatic and one-click streaming startup.
/// Guarantees:
/// - StartStreaming is triggered at most once per connection session (never duplicated).
/// - Respects manual stop, manual disconnect, and untrusted devices.
/// - Holds pending intent cleanly across handshake vs display discovery vs IsBusy races.
/// - Cancels cleanly on disconnect, shutdown, session reset, or timeout.
/// </summary>
public sealed class AutoStartCoordinator
{
    private readonly object _lock = new();
    private long _sessionGeneration = 1;
    private bool _pendingRequested;
    private bool _oneClickRequested;
    private bool _startLaunchedInSession;
    private bool _startInFlight;
    private DateTimeOffset? _pendingDeadlineUtc;
    private string? _lastStatusMessage;
    private string? _lastFailureReason;

    public TimeSpan PendingTimeout { get; }

    public AutoStartCoordinator(TimeSpan? pendingTimeout = null)
    {
        PendingTimeout = pendingTimeout ?? TimeSpan.FromSeconds(20);
    }

    public long CurrentSessionGeneration
    {
        get { lock (_lock) return _sessionGeneration; }
    }

    public bool IsPending
    {
        get { lock (_lock) return _pendingRequested; }
    }

    public bool IsOneClickRequested
    {
        get { lock (_lock) return _oneClickRequested; }
    }

    public bool IsStartInFlight
    {
        get { lock (_lock) return _startInFlight; }
    }

    public string? LastStatusMessage
    {
        get { lock (_lock) return _lastStatusMessage; }
    }

    public string? LastFailureReason
    {
        get { lock (_lock) return _lastFailureReason; }
    }

    public long BeginNewSession()
    {
        lock (_lock)
        {
            _sessionGeneration++;
            _pendingRequested = false;
            _oneClickRequested = false;
            _startLaunchedInSession = false;
            _startInFlight = false;
            _pendingDeadlineUtc = null;
            _lastStatusMessage = null;
            _lastFailureReason = null;
            return _sessionGeneration;
        }
    }

    public void RequestPending(bool oneClick, DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            if (_startLaunchedInSession || _startInFlight)
                return;
            _pendingRequested = true;
            if (oneClick) _oneClickRequested = true;
            _pendingDeadlineUtc ??= nowUtc + PendingTimeout;
            _lastFailureReason = null;
        }
    }

    public void ClearPending(string? reason = null)
    {
        lock (_lock)
        {
            _pendingRequested = false;
            _oneClickRequested = false;
            _pendingDeadlineUtc = null;
            _lastStatusMessage = null;
            if (reason is not null) _lastFailureReason = reason;
        }
    }

    public void CancelForDisconnectOrShutdown()
    {
        lock (_lock)
        {
            _sessionGeneration++;
            _pendingRequested = false;
            _oneClickRequested = false;
            _startLaunchedInSession = false;
            _startInFlight = false;
            _pendingDeadlineUtc = null;
            _lastStatusMessage = null;
            _lastFailureReason = null;
        }
    }

    public void ResetAfterStreamStopped()
    {
        lock (_lock)
        {
            _pendingRequested = false;
            _oneClickRequested = false;
            _startInFlight = false;
            _pendingDeadlineUtc = null;
            _lastStatusMessage = null;
            // Keep _startLaunchedInSession = true so manual stop in same session does not auto-restart.
        }
    }

    public void MarkStartCompleted(bool succeeded, string? failureReason = null)
    {
        lock (_lock)
        {
            _startInFlight = false;
            _pendingRequested = false;
            _oneClickRequested = false;
            _pendingDeadlineUtc = null;
            _lastStatusMessage = succeeded ? "Đang phát hình" : null;
            _lastFailureReason = succeeded ? null : failureReason;
        }
    }

    /// <summary>
    /// Evaluates whether streaming should start now, remain pending, or fail/block.
    /// When returning StartNow, atomically marks start as in-flight for the current session
    /// so concurrent callers can never start streaming twice.
    /// </summary>
    public AutoStartDecision Evaluate(AutoStartInputs inputs, DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            if (inputs.IsShuttingDown)
            {
                _pendingRequested = false;
                _oneClickRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                return new AutoStartDecision(AutoStartActionKind.None, "Ứng dụng đang đóng.", SessionGeneration: _sessionGeneration);
            }

            if (inputs.IsStreamingActive)
            {
                _pendingRequested = false;
                _oneClickRequested = false;
                _startInFlight = false;
                _startLaunchedInSession = true;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = "Đang phát hình";
                _lastFailureReason = null;
                return new AutoStartDecision(AutoStartActionKind.None, "Đang phát hình.", "Đang phát hình", _sessionGeneration);
            }

            if (_startInFlight || inputs.IsStartInFlight)
            {
                _lastStatusMessage = "Đang bắt đầu phát hình…";
                return new AutoStartDecision(AutoStartActionKind.WaitPending, "Phiên phát hình đang khởi tạo.", "Đang bắt đầu phát hình…", _sessionGeneration);
            }

            bool requested = _pendingRequested || inputs.OneClickRequested || (inputs.AutoStartSettingEnabled && inputs.IsTransportConnectedAndAuthenticated);
            if (!requested)
            {
                _lastStatusMessage = null;
                return new AutoStartDecision(AutoStartActionKind.None, "Chưa yêu cầu tự động phát hình.", SessionGeneration: _sessionGeneration);
            }

            if (inputs.OneClickRequested)
            {
                _oneClickRequested = true;
                _pendingRequested = true;
                _pendingDeadlineUtc ??= nowUtc + PendingTimeout;
            }
            else if (!_pendingRequested)
            {
                _pendingRequested = true;
                _pendingDeadlineUtc ??= nowUtc + PendingTimeout;
            }

            // Respect manual stop / disconnect unless the user explicitly clicked one-click connect again.
            if (!_oneClickRequested && inputs.IsManualDisconnectSuppressed)
            {
                _pendingRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                return new AutoStartDecision(AutoStartActionKind.Blocked, "Đã ngắt kết nối thủ công.", SessionGeneration: _sessionGeneration);
            }

            if (!_oneClickRequested && inputs.IsManualStopSuppressed)
            {
                _pendingRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                return new AutoStartDecision(AutoStartActionKind.Blocked, "Đã dừng phát hình thủ công trong phiên này.", SessionGeneration: _sessionGeneration);
            }

            // Never auto-start unattended for untrusted devices.
            if (!_oneClickRequested && !inputs.IsDeviceTrusted)
            {
                _pendingRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                return new AutoStartDecision(AutoStartActionKind.Blocked, "Thiết bị chưa được tin cậy — nhấn 'Bắt đầu phát hình' để xác nhận.", SessionGeneration: _sessionGeneration);
            }

            if (_startLaunchedInSession && !_oneClickRequested)
            {
                _pendingRequested = false;
                _pendingDeadlineUtc = null;
                return new AutoStartDecision(AutoStartActionKind.None, "Đã tự phát hình một lần trong phiên này.", SessionGeneration: _sessionGeneration);
            }

            if (inputs.IsInGracePeriod)
            {
                _lastStatusMessage = "Đang chờ kết nối lại…";
                return new AutoStartDecision(AutoStartActionKind.WaitPending, "Đang trong thời gian chờ kết nối lại USB.", "Đang chờ kết nối lại…", _sessionGeneration);
            }

            if (_pendingDeadlineUtc is { } deadline && nowUtc >= deadline)
            {
                string reason = !inputs.IsTransportConnectedAndAuthenticated
                    ? "Hết thời gian chờ máy tính bảng kết nối và xác thực USB."
                    : !inputs.IsDisplaySourceReady
                        ? (string.IsNullOrWhiteSpace(inputs.DisplayUnavailableReason)
                            ? "Không tìm thấy màn hình hợp lệ để tự động phát hình."
                            : inputs.DisplayUnavailableReason)
                        : "Hết thời gian chờ tự động phát hình.";
                _pendingRequested = false;
                _oneClickRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                _lastFailureReason = reason;
                return new AutoStartDecision(AutoStartActionKind.Failed, reason, SessionGeneration: _sessionGeneration);
            }

            if (!inputs.IsTransportConnectedAndAuthenticated)
            {
                _lastStatusMessage = "Đang chờ máy tính bảng…";
                return new AutoStartDecision(AutoStartActionKind.WaitPending, "Đang chờ kết nối và xác thực USB/HMAC.", "Đang chờ máy tính bảng…", _sessionGeneration);
            }

            if (!inputs.IsDisplayDiscoveryCompleted)
            {
                _lastStatusMessage = "Đang chuẩn bị màn hình…";
                return new AutoStartDecision(AutoStartActionKind.WaitPending, "Đang hoàn tất nhận diện màn hình.", "Đang chuẩn bị màn hình…", _sessionGeneration);
            }

            if (!inputs.IsDisplaySourceReady)
            {
                string reason = string.IsNullOrWhiteSpace(inputs.DisplayUnavailableReason)
                    ? "Chưa có màn hình hợp lệ để phát hình. Hãy kiểm tra kết nối Dummy Plug hoặc chọn màn hình trong Cài đặt."
                    : inputs.DisplayUnavailableReason;
                _pendingRequested = false;
                _oneClickRequested = false;
                _pendingDeadlineUtc = null;
                _lastStatusMessage = null;
                _lastFailureReason = reason;
                return new AutoStartDecision(AutoStartActionKind.Failed, reason, SessionGeneration: _sessionGeneration);
            }

            if (inputs.IsBusy)
            {
                _lastStatusMessage = "Đang chuẩn bị màn hình…";
                return new AutoStartDecision(AutoStartActionKind.WaitPending, "Đang hoàn tất thao tác kết nối hiện tại.", "Đang chuẩn bị màn hình…", _sessionGeneration);
            }

            // All conditions satisfied -> atomically launch StartStreaming exactly once for this session!
            _pendingRequested = false;
            _oneClickRequested = false;
            _pendingDeadlineUtc = null;
            _startLaunchedInSession = true;
            _startInFlight = true;
            _lastFailureReason = null;
            _lastStatusMessage = "Đang bắt đầu phát hình…";
            return new AutoStartDecision(
                AutoStartActionKind.StartNow,
                "Đủ điều kiện tự động phát hình.",
                "Đang bắt đầu phát hình…",
                _sessionGeneration);
        }
    }
}
