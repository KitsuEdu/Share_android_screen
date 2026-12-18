using WiredScreen.Core.Models;

namespace WiredScreen.Input;

/// <summary>
/// Quản lý thông tin quyền hạn điều khiển và hình học phiên truyền màn hình hiện tại.
/// Windows Host giữ toàn quyền quyết định cuối cùng:
/// - Mặc định luôn tắt quyền điều khiển (<see cref="IsHostInputAllowed"/> = <c>false</c>) và chế độ mặc định là <see cref="RemoteInputMode.ViewOnly"/>.
/// - Chỉ chấp nhận sự kiện điều khiển khi đồng thời thỏa mãn 4 điều kiện:
///   (1) Phiên USB Loopback đã xác thực HMAC (<c>IsAuthenticated</c>),
///   (2) Đang phát hình thực tế (<c>IsStreaming</c>),
///   (3) Người dùng chủ động bật "Cho phép điều khiển từ tablet" trên Windows Host,
///   (4) <c>DisplayGeneration</c> của gói input khớp với màn hình đang được Host phát (loại bỏ hoàn toàn gói trễ thuộc màn hình cũ).
/// </summary>
public sealed class InputSessionManager
{
    public bool IsHostInputAllowed { get; set; }
    public bool IsStreaming { get; set; }
    public RemoteInputMode ActiveMode { get; set; } = RemoteInputMode.ViewOnly;
    public string ActiveSessionId { get; set; } = string.Empty;
    public string ControllingDeviceName { get; set; } = "Chưa có thiết bị";
    public DisplayInputGeometry? ActiveGeometry { get; set; }

    public RemoteInputMode EffectiveMode =>
        (IsHostInputAllowed && IsStreaming) ? ActiveMode : RemoteInputMode.ViewOnly;

    public bool CanAcceptTouchEvent(bool isTransportAuthenticated, string currentTransportSessionId, ulong packetGeneration, out string rejectReason)
    {
        if (!isTransportAuthenticated || string.IsNullOrEmpty(currentTransportSessionId) || !string.Equals(currentTransportSessionId, ActiveSessionId, StringComparison.Ordinal))
        {
            rejectReason = "UNAUTHENTICATED_OR_SESSION_MISMATCH";
            return false;
        }

        if (!IsStreaming || ActiveGeometry is null)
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

        if (!IsStreaming || ActiveGeometry is null)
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
/// Thống kê an toàn cho module Input (không ghi nội dung phím hay dữ liệu nhạy cảm).
/// </summary>
public sealed class InputDiagnostics
{
    private long _totalTouchFramesProcessed;
    private long _totalMouseEventsProcessed;
    private long _droppedOrRejectedEvents;
    private volatile bool _nativeTouchReady;
    private volatile bool _stylusDetected;

    public long TotalTouchFramesProcessed => Interlocked.Read(ref _totalTouchFramesProcessed);
    public long TotalMouseEventsProcessed => Interlocked.Read(ref _totalMouseEventsProcessed);
    public long DroppedOrRejectedEvents => Interlocked.Read(ref _droppedOrRejectedEvents);
    public bool NativeTouchInjectionReady { get => _nativeTouchReady; set => _nativeTouchReady = value; }
    public bool StylusDetectedInSession { get => _stylusDetected; set => _stylusDetected = value; }

    public void IncrementTouchFrames() => Interlocked.Increment(ref _totalTouchFramesProcessed);
    public void IncrementMouseEvents() => Interlocked.Increment(ref _totalMouseEventsProcessed);
    public void IncrementRejected() => Interlocked.Increment(ref _droppedOrRejectedEvents);

    public void ResetSessionCounters()
    {
        Interlocked.Exchange(ref _totalTouchFramesProcessed, 0);
        Interlocked.Exchange(ref _totalMouseEventsProcessed, 0);
        Interlocked.Exchange(ref _droppedOrRejectedEvents, 0);
        _stylusDetected = false;
    }
}
