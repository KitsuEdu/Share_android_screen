using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Input;

/// <summary>
/// Tiêm sự kiện cảm ứng đa điểm nguyên bản của Windows 10/11 qua Win32 Pointer Input API:
/// <c>InitializeTouchInjection</c> + <c>InjectTouchInput</c> (<c>POINTER_TOUCH_INFO</c> / <c>POINTER_INFO</c>).
///
/// Đặc tính kỹ thuật quan trọng:
/// - Không cần quyền Administrator cho các cửa sổ người dùng thông thường (tuân thủ chuẩn bảo mật UIPI của Windows).
/// - KHÔNG gọi <c>SetCursorPos</c>: gửi sự kiện <c>WM_POINTER*</c> thực thụ để vuốt cuộn, chạm nút, chụm/mở 2 ngón zoom (pinch-to-zoom)
///   trên ứng dụng hỗ trợ cảm ứng (Chrome, Edge, Explorer, WPF...) mà hạn chế tối đa việc giật con trỏ chuột vật lý trên màn hình chính.
/// - Duy trì nghiêm ngặt chu kỳ trạng thái <c>POINTER_FLAG_DOWN -> POINTER_FLAG_UPDATE -> POINTER_FLAG_UP / CANCELED</c>
///   cho tất cả các điểm chạm đang active trong cùng một mảng <c>InjectTouchInput</c>.
/// </summary>
public interface ITouchInjectionService : IDisposable
{
    bool IsInitialized { get; }
    bool EnsureInitialized(out int win32Error);
    bool TryReinitialize(out int win32Error);
    bool TryInjectContacts(ReadOnlySpan<ResolvedTouchInjectionItem> contacts, out int win32Error);
    string GetNativeStructDiagnostics();
}

[SupportedOSPlatform("windows")]
public sealed class TouchInjectionService : ITouchInjectionService
{
    private const uint MaxTouchContacts = WireProtocolConstants.MaxTouchContactsPerFrame;
    private const uint TOUCH_FEEDBACK_DEFAULT = 0x1;
    private const uint TOUCH_FEEDBACK_INDIRECT = 0x2;
    private const uint TOUCH_FEEDBACK_NONE = 0x3;

    private const uint PT_TOUCH = 0x00000002;

    private const uint POINTER_FLAG_NONE = 0x00000000;
    private const uint POINTER_FLAG_NEW = 0x00000001;
    private const uint POINTER_FLAG_INRANGE = 0x00000002;
    private const uint POINTER_FLAG_INCONTACT = 0x00000004;
    private const uint POINTER_FLAG_FIRSTBUTTON = 0x00000010;
    private const uint POINTER_FLAG_PRIMARY = 0x00002000;
    private const uint POINTER_FLAG_CONFIDENCE = 0x00004000;
    private const uint POINTER_FLAG_CANCELED = 0x00008000;
    private const uint POINTER_FLAG_DOWN = 0x00010000;
    private const uint POINTER_FLAG_UPDATE = 0x00020000;
    private const uint POINTER_FLAG_UP = 0x00040000;

    private const uint TOUCH_MASK_CONTACTAREA = 0x00000001;
    private const uint TOUCH_MASK_ORIENTATION = 0x00000002;
    private const uint TOUCH_MASK_PRESSURE = 0x00000004;

    private readonly object _sync = new();
    private bool _initialized;
    private bool _disposed;

    public bool IsInitialized
    {
        get { lock (_sync) return _initialized; }
    }

    public bool EnsureInitialized(out int win32Error)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                win32Error = 0;
                return false;
            }

            if (_initialized)
            {
                win32Error = 0;
                return true;
            }

            // Dùng TOUCH_FEEDBACK_INDIRECT (hoặc fallback DEFAULT) để Windows vẽ phản hồi chạm tinh gọn không làm lóa nội dung video
            if (InitializeTouchInjection(MaxTouchContacts, TOUCH_FEEDBACK_INDIRECT) ||
                InitializeTouchInjection(MaxTouchContacts, TOUCH_FEEDBACK_DEFAULT))
            {
                _initialized = true;
                win32Error = 0;
                return true;
            }

            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
    }

    public bool TryReinitialize(out int win32Error)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                win32Error = 0;
                return false;
            }

            if (InitializeTouchInjection(MaxTouchContacts, TOUCH_FEEDBACK_INDIRECT) ||
                InitializeTouchInjection(MaxTouchContacts, TOUCH_FEEDBACK_DEFAULT))
            {
                _initialized = true;
                win32Error = 0;
                return true;
            }

            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
    }

    public string GetNativeStructDiagnostics()
    {
        int piSize = Marshal.SizeOf<POINTER_INFO>();
        int ptiSize = Marshal.SizeOf<POINTER_TOUCH_INFO>();
        int offPixel = (int)Marshal.OffsetOf<POINTER_INFO>(nameof(POINTER_INFO.ptPixelLocation));
        int offPerf = (int)Marshal.OffsetOf<POINTER_INFO>(nameof(POINTER_INFO.PerformanceCount));
        int offContact = (int)Marshal.OffsetOf<POINTER_TOUCH_INFO>(nameof(POINTER_TOUCH_INFO.rcContact));
        return $"x64={Environment.Is64BitProcess}, sizeof(POINTER_INFO)={piSize}, sizeof(POINTER_TOUCH_INFO)={ptiSize}, off(ptPixel)={offPixel}, off(PerfCnt)={offPerf}, off(rcContact)={offContact}";
    }

    public bool TryInjectContacts(ReadOnlySpan<ResolvedTouchInjectionItem> contacts, out int win32Error)
    {
        win32Error = 0;
        if (contacts.IsEmpty)
        {
            return true;
        }

        lock (_sync)
        {
            if (_disposed || (!EnsureInitialized(out win32Error)))
            {
                return false;
            }

            int count = Math.Min(contacts.Length, (int)MaxTouchContacts);
            var nativeArray = new POINTER_TOUCH_INFO[count];

            for (int i = 0; i < count; i++)
            {
                ref readonly ResolvedTouchInjectionItem item = ref contacts[i];
                uint flags = BuildPointerFlags(item.Phase);

                int r = Math.Clamp(item.ContactRadiusPx, 2, 64);
                uint pressure = item.Pressure1024 > 0 ? Math.Clamp((uint)item.Pressure1024, 1u, 1024u) : 512u;

                // Theo tài liệu chính thức của Microsoft về InjectTouchInput (POINTER_INFO / POINTER_TOUCH_INFO):
                // Các trường ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw, rcContactRaw, dwTime, historyCount, PerformanceCount
                // PHẢI ĐỂ BẰNG 0! Nếu gán ptPixelLocationRaw != (0,0) hoặc rcContactRaw != (0,0,0,0), kernel Windows trả về lỗi 87 (ERROR_INVALID_PARAMETER)!
                nativeArray[i] = new POINTER_TOUCH_INFO
                {
                    pointerInfo = new POINTER_INFO
                    {
                        pointerType = PT_TOUCH,
                        pointerId = item.Win32PointerId,
                        frameId = 0,
                        pointerFlags = flags,
                        sourceDevice = IntPtr.Zero,
                        hwndTarget = IntPtr.Zero,
                        ptPixelLocation = new POINT { X = item.DesktopX, Y = item.DesktopY },
                        ptHimetricLocation = default,
                        ptPixelLocationRaw = default,
                        ptHimetricLocationRaw = default,
                        dwTime = 0,
                        historyCount = 0,
                        InputData = 0,
                        dwKeyStates = 0,
                        PerformanceCount = 0,
                        ButtonChangeType = 0
                    },
                    touchFlags = 0,
                    touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_ORIENTATION | TOUCH_MASK_PRESSURE,
                    rcContact = new RECT
                    {
                        Left = item.DesktopX - r,
                        Top = item.DesktopY - r,
                        Right = item.DesktopX + r,
                        Bottom = item.DesktopY + r
                    },
                    rcContactRaw = default,
                    orientation = 90,
                    pressure = pressure
                };
            }

            if (!InjectTouchInput((uint)count, nativeArray))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            return true;
        }
    }

    public static uint BuildPointerFlags(TouchInjectionPhase phase)
    {
        // QUAN TRỌNG (Task 06B — Win32 InjectTouchInput Specification):
        // Các cờ đầu ra do hệ thống sinh như POINTER_FLAG_CONFIDENCE (0x4000), POINTER_FLAG_PRIMARY (0x2000),
        // POINTER_FLAG_NEW (0x1) KHÔNG ĐƯỢC PHÉP truyền vào InjectTouchInput — kernel Windows trả về lỗi 87 (ERROR_INVALID_PARAMETER)!
        return phase switch
        {
            TouchInjectionPhase.Down =>
                POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT,

            TouchInjectionPhase.UpdateInContact =>
                POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT,

            TouchInjectionPhase.Up =>
                POINTER_FLAG_UP,

            TouchInjectionPhase.Cancel =>
                POINTER_FLAG_UP | POINTER_FLAG_CANCELED,

            TouchInjectionPhase.HoverMove =>
                POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE,

            TouchInjectionPhase.HoverExit =>
                POINTER_FLAG_UPDATE,

            _ => POINTER_FLAG_UPDATE
        };
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
        }
    }

    #region Win32 Pointer Touch Injection Interop (x64 & x86 Layout Verified)

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InitializeTouchInjection(uint maxCount, uint dwMode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectTouchInput(uint count, [In] POINTER_TOUCH_INFO[] contacts);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public uint pointerType;
        public uint pointerId;
        public uint frameId;
        public uint pointerFlags;
        public IntPtr sourceDevice;
        public IntPtr hwndTarget;
        public POINT ptPixelLocation;
        public POINT ptHimetricLocation;
        public POINT ptPixelLocationRaw;
        public POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags;
        public uint touchMask;
        public RECT rcContact;
        public RECT rcContactRaw;
        public uint orientation;
        public uint pressure;
    }

    #endregion
}

public enum TouchInjectionPhase : byte
{
    Down = 1,
    UpdateInContact = 2,
    Up = 3,
    Cancel = 4,
    HoverMove = 5,
    HoverExit = 6
}

public readonly record struct ResolvedTouchInjectionItem(
    uint Win32PointerId,
    TouchInjectionPhase Phase,
    bool IsPrimary,
    int DesktopX,
    int DesktopY,
    int ContactRadiusPx,
    ushort Pressure1024);
