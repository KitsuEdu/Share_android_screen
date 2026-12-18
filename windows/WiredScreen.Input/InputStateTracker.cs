using System.Diagnostics;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Input;

public sealed class ActiveTouchContactState
{
    public required ushort AndroidPointerId { get; init; }
    public required uint Win32PointerId { get; init; }
    public bool IsPrimary { get; set; }
    public bool IsInContact { get; set; }
    public int DesktopX { get; set; }
    public int DesktopY { get; set; }
    public int ContactRadiusPx { get; set; }
    public ushort Pressure1024 { get; set; }
    public TouchToolKind ToolKind { get; set; }
    public long LastUpdatedStopwatchTicks { get; set; }
}

public readonly record struct TouchBatchPlan(
    ResolvedTouchInjectionItem[] Batch,
    bool SawStylus,
    IReadOnlyList<ushort> NewlyCreatedAndroidIds,
    IReadOnlyList<ushort> EndingAndroidIds,
    IReadOnlyList<(ushort AndroidPointerId, int PrevX, int PrevY, int PrevRadius, ushort PrevPressure, bool PrevInContact, bool PrevPrimary)> ModifiedPreviousStates);

/// <summary>
/// Quản lý toàn bộ trạng thái contact cảm ứng và nút chuột đang được giữ bởi WiredScreen:
/// - Đảm bảo <c>InjectTouchInput</c> của Windows luôn nhận đầy đủ danh sách tất cả các contact đang active trong mỗi chu kỳ đa điểm
///   (yêu cầu bắt buộc của Win32 Touch Injection API: nếu có 2 ngón đang đặt xuống mà lần gọi tiếp theo chỉ truyền 1 ngón, Windows sẽ báo lỗi <c>ERROR_INVALID_PARAMETER</c>!).
/// - Theo dõi riêng các nút chuột do WiredScreen đã ấn (<see cref="HeldMouseButtonsMask"/>) để khi ngắt cáp USB / dừng stream / tắt quyền điều khiển / đổi chế độ,
///   hệ thống lập tức nhả đúng những nút chuột và hủy đúng những touch contact của WiredScreen mà **không động chạm đến chuột hay bàn phím vật lý**!
/// </summary>
public sealed class InputStateTracker
{
    private const uint BaseWin32PointerId = 100;
    private readonly Dictionary<ushort, ActiveTouchContactState> _activeContacts = new();
    private readonly bool[] _allocatedWin32Slots = new bool[WireProtocolConstants.MaxTouchContactsPerFrame];

    private int _heldMouseButtonsMask; // bit0=Left, bit1=Right, bit2=Middle
    private double _trackpadSubpixelRemX;
    private double _trackpadSubpixelRemY;

    public int ActiveContactCount => _activeContacts.Count;
    public int HeldMouseButtonsMask => _heldMouseButtonsMask;

    public ref double TrackpadRemainderX => ref _trackpadSubpixelRemX;
    public ref double TrackpadRemainderY => ref _trackpadSubpixelRemY;

    public void ResetTrackpadRemainders()
    {
        _trackpadSubpixelRemX = 0.0;
        _trackpadSubpixelRemY = 0.0;
    }

    public bool IsMouseButtonHeldByApp(RemoteMouseButton button)
    {
        int bit = ButtonToBit(button);
        return (_heldMouseButtonsMask & bit) != 0;
    }

    public void MarkMouseButtonDown(RemoteMouseButton button)
    {
        _heldMouseButtonsMask |= ButtonToBit(button);
    }

    public void MarkMouseButtonUp(RemoteMouseButton button)
    {
        _heldMouseButtonsMask &= ~ButtonToBit(button);
    }

    public IReadOnlyList<RemoteMouseButton> ConsumeAllHeldMouseButtons()
    {
        if (_heldMouseButtonsMask == 0)
        {
            return Array.Empty<RemoteMouseButton>();
        }

        var list = new List<RemoteMouseButton>(3);
        if ((_heldMouseButtonsMask & 1) != 0) list.Add(RemoteMouseButton.Left);
        if ((_heldMouseButtonsMask & 2) != 0) list.Add(RemoteMouseButton.Right);
        if ((_heldMouseButtonsMask & 4) != 0) list.Add(RemoteMouseButton.Middle);
        _heldMouseButtonsMask = 0;
        return list;
    }

    /// <summary>
    /// Xây dựng lô lệnh <see cref="ResolvedTouchInjectionItem"/> có hỗ trợ xác nhận/hoàn tác giao dịch (<see cref="CommitTouchInjectionResult"/>)
    /// để tuyệt đối không lưu contact chưa được Windows chấp nhận khi <c>InjectTouchInput</c> thất bại,
    /// và tuân thủ yêu cầu Win32: tọa độ <c>POINTER_FLAG_UP / CANCELED</c> phải khớp tọa độ <c>DOWN / UPDATE</c> hợp lệ liền trước.
    /// </summary>
    public TouchBatchPlan PrepareTouchInjectionBatch(
        DisplayInputGeometry geometry,
        TouchFramePacket packet)
    {
        bool sawStylus = false;
        long nowTicks = Stopwatch.GetTimestamp();

        var touchedIdsInPacket = new HashSet<ushort>();
        var items = new List<ResolvedTouchInjectionItem>(WireProtocolConstants.MaxTouchContactsPerFrame);
        var newlyCreatedIds = new List<ushort>();
        var endingIds = new List<ushort>();
        var modifiedPrevStates = new List<(ushort, int, int, int, ushort, bool, bool)>();

        foreach (TouchContactSample c in packet.Contacts)
        {
            if (c.ToolKind is TouchToolKind.Stylus or TouchToolKind.Eraser)
            {
                sawStylus = true;
            }

            if (!CoordinateMapper.TryMapNormalizedToDesktopPixel(
                    geometry,
                    c.NormalizedXPermille100,
                    c.NormalizedYPermille100,
                    c.ContactRadiusPermille10,
                    out MappedDesktopPoint mapped))
            {
                continue;
            }

            ushort pressure = c.PressurePermille > 0 ? c.PressurePermille : (ushort)512;
            touchedIdsInPacket.Add(c.PointerId);

            switch (c.Action)
            {
                case TouchContactAction.Down:
                {
                    if (!_activeContacts.TryGetValue(c.PointerId, out ActiveTouchContactState? existing))
                    {
                        if (!TryAllocateWin32Slot(out uint win32Id))
                        {
                            continue;
                        }

                        bool makePrimary = !_activeContacts.Values.Any(v => v.IsInContact && v.IsPrimary);
                        var created = new ActiveTouchContactState
                        {
                            AndroidPointerId = c.PointerId,
                            Win32PointerId = win32Id,
                            IsPrimary = makePrimary,
                            IsInContact = true,
                            DesktopX = mapped.DesktopX,
                            DesktopY = mapped.DesktopY,
                            ContactRadiusPx = mapped.ContactRadiusPx,
                            Pressure1024 = pressure,
                            ToolKind = c.ToolKind,
                            LastUpdatedStopwatchTicks = nowTicks
                        };
                        _activeContacts[c.PointerId] = created;
                        newlyCreatedIds.Add(c.PointerId);

                        items.Add(new ResolvedTouchInjectionItem(
                            created.Win32PointerId,
                            TouchInjectionPhase.Down,
                            created.IsPrimary,
                            created.DesktopX,
                            created.DesktopY,
                            created.ContactRadiusPx,
                            created.Pressure1024));
                    }
                    else
                    {
                        modifiedPrevStates.Add((
                            c.PointerId,
                            existing.DesktopX,
                            existing.DesktopY,
                            existing.ContactRadiusPx,
                            existing.Pressure1024,
                            existing.IsInContact,
                            existing.IsPrimary));

                        existing.DesktopX = mapped.DesktopX;
                        existing.DesktopY = mapped.DesktopY;
                        existing.ContactRadiusPx = mapped.ContactRadiusPx;
                        existing.Pressure1024 = pressure;
                        existing.LastUpdatedStopwatchTicks = nowTicks;

                        TouchInjectionPhase phase = existing.IsInContact
                            ? TouchInjectionPhase.UpdateInContact
                            : TouchInjectionPhase.Down;
                        existing.IsInContact = true;
                        if (!_activeContacts.Values.Any(v => v.IsInContact && v.IsPrimary))
                        {
                            existing.IsPrimary = true;
                        }

                        items.Add(new ResolvedTouchInjectionItem(
                            existing.Win32PointerId,
                            phase,
                            existing.IsPrimary,
                            existing.DesktopX,
                            existing.DesktopY,
                            existing.ContactRadiusPx,
                            existing.Pressure1024));
                    }
                    break;
                }

                case TouchContactAction.Move:
                {
                    if (_activeContacts.TryGetValue(c.PointerId, out ActiveTouchContactState? st) && st.IsInContact)
                    {
                        modifiedPrevStates.Add((
                            c.PointerId,
                            st.DesktopX,
                            st.DesktopY,
                            st.ContactRadiusPx,
                            st.Pressure1024,
                            st.IsInContact,
                            st.IsPrimary));

                        st.DesktopX = mapped.DesktopX;
                        st.DesktopY = mapped.DesktopY;
                        st.ContactRadiusPx = mapped.ContactRadiusPx;
                        st.Pressure1024 = pressure;
                        st.LastUpdatedStopwatchTicks = nowTicks;

                        items.Add(new ResolvedTouchInjectionItem(
                            st.Win32PointerId,
                            TouchInjectionPhase.UpdateInContact,
                            st.IsPrimary,
                            st.DesktopX,
                            st.DesktopY,
                            st.ContactRadiusPx,
                            st.Pressure1024));
                    }
                    break;
                }

                case TouchContactAction.Up:
                case TouchContactAction.Cancel:
                {
                    if (_activeContacts.TryGetValue(c.PointerId, out ActiveTouchContactState? st))
                    {
                        // QUAN TRỌNG (Win32 InjectTouchInput Specification):
                        // Khi gửi POINTER_FLAG_UP / POINTER_FLAG_CANCELED, ptPixelLocation PHẢI giữ nguyên tọa độ
                        // của khung DOWN / UPDATE hợp lệ liền trước — nếu đổi tọa độ ngay tại khung UP, Windows trả về Win32=87!
                        st.LastUpdatedStopwatchTicks = nowTicks;

                        TouchInjectionPhase phase = !st.IsInContact
                            ? TouchInjectionPhase.HoverExit
                            : (c.Action == TouchContactAction.Up ? TouchInjectionPhase.Up : TouchInjectionPhase.Cancel);

                        items.Add(new ResolvedTouchInjectionItem(
                            st.Win32PointerId,
                            phase,
                            st.IsPrimary,
                            st.DesktopX,
                            st.DesktopY,
                            st.ContactRadiusPx,
                            st.Pressure1024));
                        endingIds.Add(c.PointerId);
                    }
                    break;
                }

                case TouchContactAction.HoverMove:
                {
                    // Hỗ trợ hover S Pen cơ bản khi chưa có ngón tay nào đang chạm
                    if (_activeContacts.Values.Any(v => v.IsInContact))
                    {
                        break;
                    }

                    if (!_activeContacts.TryGetValue(c.PointerId, out ActiveTouchContactState? hoverSt))
                    {
                        if (!TryAllocateWin32Slot(out uint win32Id))
                        {
                            break;
                        }

                        hoverSt = new ActiveTouchContactState
                        {
                            AndroidPointerId = c.PointerId,
                            Win32PointerId = win32Id,
                            IsPrimary = false,
                            IsInContact = false,
                            DesktopX = mapped.DesktopX,
                            DesktopY = mapped.DesktopY,
                            ContactRadiusPx = mapped.ContactRadiusPx,
                            Pressure1024 = 0,
                            ToolKind = c.ToolKind,
                            LastUpdatedStopwatchTicks = nowTicks
                        };
                        _activeContacts[c.PointerId] = hoverSt;
                        newlyCreatedIds.Add(c.PointerId);
                    }
                    else
                    {
                        modifiedPrevStates.Add((
                            c.PointerId,
                            hoverSt.DesktopX,
                            hoverSt.DesktopY,
                            hoverSt.ContactRadiusPx,
                            hoverSt.Pressure1024,
                            hoverSt.IsInContact,
                            hoverSt.IsPrimary));
                        hoverSt.DesktopX = mapped.DesktopX;
                        hoverSt.DesktopY = mapped.DesktopY;
                        hoverSt.LastUpdatedStopwatchTicks = nowTicks;
                    }

                    items.Add(new ResolvedTouchInjectionItem(
                        hoverSt.Win32PointerId,
                        TouchInjectionPhase.HoverMove,
                        IsPrimary: false,
                        hoverSt.DesktopX,
                        hoverSt.DesktopY,
                        hoverSt.ContactRadiusPx,
                        Pressure1024: 0));
                    break;
                }

                case TouchContactAction.HoverExit:
                {
                    if (_activeContacts.TryGetValue(c.PointerId, out ActiveTouchContactState? hoverSt) && !hoverSt.IsInContact)
                    {
                        items.Add(new ResolvedTouchInjectionItem(
                            hoverSt.Win32PointerId,
                            TouchInjectionPhase.HoverExit,
                            IsPrimary: false,
                            hoverSt.DesktopX,
                            hoverSt.DesktopY,
                            hoverSt.ContactRadiusPx,
                            Pressure1024: 0));
                        endingIds.Add(c.PointerId);
                    }
                    break;
                }
            }
        }

        // Kèm tất cả các contact khác đang giữ trên màn hình nhưng không nằm trong gói cập nhật hiện tại!
        if (items.Count > 0)
        {
            foreach (var kv in _activeContacts)
            {
                if (touchedIdsInPacket.Contains(kv.Key))
                {
                    continue;
                }

                ActiveTouchContactState other = kv.Value;
                if (other.IsInContact)
                {
                    items.Add(new ResolvedTouchInjectionItem(
                        other.Win32PointerId,
                        TouchInjectionPhase.UpdateInContact,
                        other.IsPrimary,
                        other.DesktopX,
                        other.DesktopY,
                        other.ContactRadiusPx,
                        other.Pressure1024));
                }
            }
        }

        return new TouchBatchPlan(
            Batch: items.ToArray(),
            SawStylus: sawStylus,
            NewlyCreatedAndroidIds: newlyCreatedIds,
            EndingAndroidIds: endingIds,
            ModifiedPreviousStates: modifiedPrevStates);
    }

    /// <summary>
    /// Xác nhận hoặc hoàn tác trạng thái contact sau khi gọi <c>InjectTouchInput</c>:
    /// - Nếu thành công: xóa các contact vừa kết thúc (<c>Up / Cancel / HoverExit</c>).
    /// - Nếu thất bại: hoàn tác các contact mới tạo ở pha <c>Down</c> (không tăng <see cref="ActiveContactCount"/> và không gửi <c>UPDATE/UP</c> về sau),
    ///   khôi phục tọa độ hợp lệ liền trước cho contact đang tồn tại, và vẫn gỡ các contact đã yêu cầu kết thúc để không kẹt trạng thái.
    /// </summary>
    public void CommitTouchInjectionResult(TouchBatchPlan plan, bool injectionSucceeded)
    {
        if (injectionSucceeded)
        {
            foreach (ushort id in plan.EndingAndroidIds)
            {
                RemoveContactSlot(id);
            }
            return;
        }

        foreach (ushort newId in plan.NewlyCreatedAndroidIds)
        {
            RemoveContactSlot(newId);
        }

        foreach (var prev in plan.ModifiedPreviousStates)
        {
            if (_activeContacts.TryGetValue(prev.AndroidPointerId, out ActiveTouchContactState? st))
            {
                st.DesktopX = prev.PrevX;
                st.DesktopY = prev.PrevY;
                st.ContactRadiusPx = prev.PrevRadius;
                st.Pressure1024 = prev.PrevPressure;
                st.IsInContact = prev.PrevInContact;
                st.IsPrimary = prev.PrevPrimary;
            }
        }

        foreach (ushort endId in plan.EndingAndroidIds)
        {
            RemoveContactSlot(endId);
        }
    }

    /// <summary>
    /// Xây dựng và xác nhận ngay mảng <see cref="ResolvedTouchInjectionItem"/> (tiện ích dùng cho kiểm thử ánh xạ thuần túy).
    /// </summary>
    public ResolvedTouchInjectionItem[] BuildTouchInjectionBatch(
        DisplayInputGeometry geometry,
        TouchFramePacket packet,
        out bool sawStylus)
    {
        TouchBatchPlan plan = PrepareTouchInjectionBatch(geometry, packet);
        sawStylus = plan.SawStylus;
        CommitTouchInjectionResult(plan, injectionSucceeded: true);
        return plan.Batch;
    }

    /// <summary>
    /// Sinh lô lệnh <c>POINTER_FLAG_UP | POINTER_FLAG_CANCELED</c> cho toàn bộ contact đang tồn tại và xóa sạch bảng trạng thái.
    /// </summary>
    public ResolvedTouchInjectionItem[] ConsumeAllContactsForCancel()
    {
        ResetTrackpadRemainders();
        if (_activeContacts.Count == 0)
        {
            return Array.Empty<ResolvedTouchInjectionItem>();
        }

        var cancels = new List<ResolvedTouchInjectionItem>(_activeContacts.Count);
        foreach (ActiveTouchContactState st in _activeContacts.Values)
        {
            TouchInjectionPhase phase = st.IsInContact ? TouchInjectionPhase.Cancel : TouchInjectionPhase.HoverExit;
            cancels.Add(new ResolvedTouchInjectionItem(
                st.Win32PointerId,
                phase,
                st.IsPrimary,
                st.DesktopX,
                st.DesktopY,
                st.ContactRadiusPx,
                st.Pressure1024));
        }

        _activeContacts.Clear();
        Array.Clear(_allocatedWin32Slots);
        return cancels.ToArray();
    }

    /// <summary>
    /// Bảo vệ chống kẹt cảm ứng khi đứt kết nối im lặng mà không ảnh hưởng thao tác nhấn giữ hợp lệ:
    /// chỉ hủy nếu toàn bộ phiên không có bất kỳ gói mạng/heartbeat nào của Android trong hơn <paramref name="silentTransportTimeout"/>.
    /// </summary>
    public bool HasContactsStalledWithoutTransportTraffic(long lastClientPacketStopwatchTicks, TimeSpan silentTransportTimeout)
    {
        if (_activeContacts.Count == 0 && _heldMouseButtonsMask == 0)
        {
            return false;
        }

        double silentSec = ((Stopwatch.GetTimestamp() - lastClientPacketStopwatchTicks) * 1.0) / Stopwatch.Frequency;
        return silentSec >= silentTransportTimeout.TotalSeconds;
    }

    private bool TryAllocateWin32Slot(out uint win32Id)
    {
        for (int i = 0; i < _allocatedWin32Slots.Length; i++)
        {
            if (!_allocatedWin32Slots[i])
            {
                _allocatedWin32Slots[i] = true;
                win32Id = (uint)i;
                return true;
            }
        }

        win32Id = 0;
        return false;
    }

    private void RemoveContactSlot(ushort androidPointerId)
    {
        if (_activeContacts.Remove(androidPointerId, out ActiveTouchContactState? removed))
        {
            int slot = (int)removed.Win32PointerId;
            if (slot >= 0 && slot < _allocatedWin32Slots.Length)
            {
                _allocatedWin32Slots[slot] = false;
            }
        }
    }

    private static int ButtonToBit(RemoteMouseButton button) => button switch
    {
        RemoteMouseButton.Left => 1,
        RemoteMouseButton.Right => 2,
        RemoteMouseButton.Middle => 4,
        _ => 0
    };
}
