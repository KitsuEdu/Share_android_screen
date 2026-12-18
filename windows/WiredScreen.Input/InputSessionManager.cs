using WiredScreen.Core.Models;

namespace WiredScreen.Input;

/// <summary>
/// Quản lý thông tin quyền hạn điều khiển và hình học phiên truyền màn hình hiện tại (Task 06A — <c>v0.6.1</c>).
/// Windows Host giữ toàn quyền quyết định cuối cùng:
/// - Mặc định luôn tắt quyền điều khiển (<see cref="IsHostInputAllowed"/> = <c>false</c>) và chế độ mặc định là <see cref="RemoteInputMode.ViewOnly"/>.
/// - Tách rạch ròi trạng thái <see cref="IsHostStreamingActive"/> (Windows Host đang thực sự phát hình) khỏi kết nối TCP tạm thời của Android:
///   khi người dùng bấm Home / chuyển app trên tablet rồi quay lại (TCP Reconnect trong cùng phiên cổng lắng nghe đang chạy),
///   sau khi phiên TCP mới hoàn tất xác thực HMAC, Host biết rõ <see cref="IsHostStreamingActive"/> vẫn đang <c>true</c> và tự động đồng bộ lại
///   <c>DISPLAY_GEOMETRY + INPUT_ENABLE/INPUT_DISABLE</c> mà không làm kẹt hay mất cảm ứng!
/// - Khi người dùng ngắt hoàn toàn phiên trên Host (<c>ConnectionState.Disconnected</c>), quyền điều khiển được tự động thu hồi về <c>ViewOnly</c>
///   để phiên mới luôn bắt đầu ở trạng thái an toàn.
/// </summary>
public sealed class InputSessionManager
{
    public bool IsHostInputAllowed { get; set; }
    public bool IsHostStreamingActive { get; set; }
    public RemoteInputMode ActiveMode { get; set; } = RemoteInputMode.ViewOnly;
    public RemoteInputMode LastGrantedInteractiveMode { get; set; } = RemoteInputMode.DirectTouch;
    public string ActiveSessionId { get; set; } = string.Empty;
    public string LastAuthenticatedSessionId { get; set; } = string.Empty;
    public string ControllingDeviceName { get; set; } = "Chưa có thiết bị";
    public DisplayInputGeometry? ActiveGeometry { get; set; }

    public RemoteInputMode EffectiveMode =>
        (IsHostInputAllowed && IsHostStreamingActive) ? ActiveMode : RemoteInputMode.ViewOnly;

    public string DescribeSessionState(bool isTransportAuthenticated)
    {
        if (!isTransportAuthenticated) return "Disconnected";
        if (!IsHostInputAllowed || ActiveMode == RemoteInputMode.ViewOnly) return "Authenticated_ViewOnly_Locked";
        if (!IsHostStreamingActive) return $"PermissionGranted_{ActiveMode}_WaitingStream";
        return $"Active_{ActiveMode}_Gen{ActiveGeometry?.DisplayGeneration ?? 0}";
    }

    public bool CanAcceptTouchEvent(bool isTransportAuthenticated, string currentTransportSessionId, ulong packetGeneration, out string rejectReason)
    {
        if (!isTransportAuthenticated || string.IsNullOrEmpty(currentTransportSessionId) || !string.Equals(currentTransportSessionId, ActiveSessionId, StringComparison.Ordinal))
        {
            rejectReason = "UNAUTHENTICATED_OR_SESSION_MISMATCH";
            return false;
        }

        if (!IsHostStreamingActive || ActiveGeometry is null)
        {
            rejectReason = "NOT_STREAMING";
            return false;
        }

        if (!IsHostInputAllowed)
        {
            rejectReason = "HOST_PERMISSION_DENIED";
            return false;
        }

        if (ActiveMode != RemoteInputMode.DirectTouch)
        {
            rejectReason = "MODE_NOT_DIRECT_TOUCH";
            return false;
        }

        if (packetGeneration != ActiveGeometry.DisplayGeneration)
        {
            rejectReason = "STALE_DISPLAY_GENERATION";
            return false;
        }

        rejectReason = string.Empty;
        return true;
    }

    public bool CanAcceptMouseEvent(bool isTransportAuthenticated, string currentTransportSessionId, ulong packetGeneration, out string rejectReason)
    {
        if (!isTransportAuthenticated || string.IsNullOrEmpty(currentTransportSessionId) || !string.Equals(currentTransportSessionId, ActiveSessionId, StringComparison.Ordinal))
        {
            rejectReason = "UNAUTHENTICATED_OR_SESSION_MISMATCH";
            return false;
        }

        if (!IsHostStreamingActive || ActiveGeometry is null)
        {
            rejectReason = "NOT_STREAMING";
            return false;
        }

        if (!IsHostInputAllowed)
        {
            rejectReason = "HOST_PERMISSION_DENIED";
            return false;
        }

        if (ActiveMode != RemoteInputMode.Trackpad)
        {
            rejectReason = "MODE_NOT_TRACKPAD";
            return false;
        }

        if (packetGeneration != ActiveGeometry.DisplayGeneration)
        {
            rejectReason = "STALE_DISPLAY_GENERATION";
            return false;
        }

        rejectReason = string.Empty;
        return true;
    }
}

/// <summary>
/// Thống kê chẩn đoán cảm ứng có thể bật/tắt (mặc định tắt, 100% cục bộ, không ghi nội dung màn hình/token/lịch sử tọa độ chạm).
/// </summary>
public sealed class InputDiagnostics
{
    private long _totalTouchFramesProcessed;
    private long _totalMouseEventsProcessed;
    private long _droppedOrRejectedEvents;
    private long _touchEventsReceived;
    private long _touchEventsInjected;
    private long _failedInjectionCount;
    private long _droppedCriticalEvents;
    private long _resumeRecoveryCount;
    private long _processingSamples;
    private long _processingNanosecondsSum;
    private int _lastNativeWin32Error;
    private int _consecutiveNativeFailures;
    private volatile bool _enabled;
    private volatile bool _nativeTouchReady;
    private volatile bool _stylusDetected;

    public bool Enabled { get => _enabled; set => _enabled = value; }
    public long TotalTouchFramesProcessed => Interlocked.Read(ref _totalTouchFramesProcessed);
    public long TotalMouseEventsProcessed => Interlocked.Read(ref _totalMouseEventsProcessed);
    public long DroppedOrRejectedEvents => Interlocked.Read(ref _droppedOrRejectedEvents);
    public long TouchEventsReceived => Interlocked.Read(ref _touchEventsReceived);
    public long TouchEventsInjected => Interlocked.Read(ref _touchEventsInjected);
    public long FailedInjectionCount => Interlocked.Read(ref _failedInjectionCount);
    public long DroppedCriticalEvents => Interlocked.Read(ref _droppedCriticalEvents);
    public long ResumeRecoveryCount => Interlocked.Read(ref _resumeRecoveryCount);
    public int LastNativeWin32Error => Volatile.Read(ref _lastNativeWin32Error);
    public int ConsecutiveNativeFailures => Volatile.Read(ref _consecutiveNativeFailures);
    public bool NativeTouchInjectionReady { get => _nativeTouchReady; set => _nativeTouchReady = value; }
    public bool StylusDetectedInSession { get => _stylusDetected; set => _stylusDetected = value; }

    public double AverageProcessingMicroseconds
    {
        get
        {
            long samples = Interlocked.Read(ref _processingSamples);
            if (samples <= 0) return 0.0;
            long ns = Interlocked.Read(ref _processingNanosecondsSum);
            return Math.Round((ns / 1000.0) / samples, 2);
        }
    }

    public void RecordTouchReceived(int contactCount) => Interlocked.Add(ref _touchEventsReceived, Math.Max(1, contactCount));
    public void RecordTouchInjected(int contactCount)
    {
        Interlocked.Add(ref _touchEventsInjected, Math.Max(1, contactCount));
        Volatile.Write(ref _lastNativeWin32Error, 0);
        Volatile.Write(ref _consecutiveNativeFailures, 0);
    }

    public void RecordFailedInjection(int win32Error)
    {
        Interlocked.Increment(ref _failedInjectionCount);
        Volatile.Write(ref _lastNativeWin32Error, win32Error);
        Interlocked.Increment(ref _consecutiveNativeFailures);
    }

    public void IncrementFailedInjection() => RecordFailedInjection(0);
    public void IncrementDroppedCritical() => Interlocked.Increment(ref _droppedCriticalEvents);
    public void IncrementResumeRecovery() => Interlocked.Increment(ref _resumeRecoveryCount);
    public void IncrementTouchFrames() => Interlocked.Increment(ref _totalTouchFramesProcessed);
    public void IncrementMouseEvents() => Interlocked.Increment(ref _totalMouseEventsProcessed);
    public void IncrementRejected() => Interlocked.Increment(ref _droppedOrRejectedEvents);

    public void RecordProcessingDurationTicks(long elapsedStopwatchTicks)
    {
        if (!_enabled) return;
        long ns = (long)((elapsedStopwatchTicks * 1_000_000_000.0) / System.Diagnostics.Stopwatch.Frequency);
        Interlocked.Increment(ref _processingSamples);
        Interlocked.Add(ref _processingNanosecondsSum, ns);
    }

    public void ResetSessionCounters()
    {
        Interlocked.Exchange(ref _totalTouchFramesProcessed, 0);
        Interlocked.Exchange(ref _totalMouseEventsProcessed, 0);
        Interlocked.Exchange(ref _droppedOrRejectedEvents, 0);
        Interlocked.Exchange(ref _touchEventsReceived, 0);
        Interlocked.Exchange(ref _touchEventsInjected, 0);
        Interlocked.Exchange(ref _failedInjectionCount, 0);
        Interlocked.Exchange(ref _droppedCriticalEvents, 0);
        Interlocked.Exchange(ref _processingSamples, 0);
        Interlocked.Exchange(ref _processingNanosecondsSum, 0);
        Volatile.Write(ref _lastNativeWin32Error, 0);
        Volatile.Write(ref _consecutiveNativeFailures, 0);
        _stylusDetected = false;
    }
}
