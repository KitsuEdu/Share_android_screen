using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Models;

namespace WiredScreen.Input;

/// <summary>
/// Tiêm sự kiện chuột và cuộn cho chế độ <c>Trackpad Mode</c> qua Win32 <c>SendInput</c>.
///
/// Đặc tính an toàn &amp; chính xác đa màn hình:
/// - Khi người dùng di chuyển trên Trackpad của tablet, tọa độ con trỏ được tính từ vị trí chuột hiện tại cộng delta,
///   sau đó **kẹp chặt trong biên hình chữ nhật của đúng màn hình đang streaming** (<see cref="CoordinateMapper.ClampToDisplayBounds"/>)
///   và truyền qua <c>MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK</c>.
///   Nhờ đó con trỏ Trackpad luôn nằm đúng trên màn hình đang phát sang tablet và không bao giờ chạy lạc sang màn hình khác!
/// - Tuyệt đối không dùng cho chế độ <c>Direct Touch</c> (tránh gây double-click hoặc giật con trỏ chuột vật lý).
/// - Tuân thủ giới hạn bảo mật UIPI của Windows (không can thiệp UAC / Secure Desktop / cửa sổ quyền cao hơn).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MouseInjectionService
{
    private const uint INPUT_MOUSE = 0;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    public bool MoveRelativeWithinDisplay(DisplayInputGeometry targetDisplay, int pixelDeltaX, int pixelDeltaY)
    {
        if (pixelDeltaX == 0 && pixelDeltaY == 0)
        {
            return true;
        }

        if (!GetCursorPos(out POINT cur))
        {
            cur = new POINT
            {
                X = targetDisplay.VirtualDesktopLeft + (targetDisplay.SourceWidth / 2),
                Y = targetDisplay.VirtualDesktopTop + (targetDisplay.SourceHeight / 2)
            };
        }

        // Nếu trước đó con trỏ chuột vật lý đang nằm ở màn hình khác, khi người dùng chủ động vuốt Trackpad trên tablet,
        // đưa con trỏ về biên gần nhất (hoặc tâm nếu lần đầu) bên trong đúng màn hình đang streaming
        bool currentlyInsideTarget =
            cur.X >= targetDisplay.VirtualDesktopLeft &&
            cur.X < targetDisplay.VirtualDesktopLeft + targetDisplay.SourceWidth &&
            cur.Y >= targetDisplay.VirtualDesktopTop &&
            cur.Y < targetDisplay.VirtualDesktopTop + targetDisplay.SourceHeight;

        int baseX = currentlyInsideTarget
            ? cur.X
            : targetDisplay.VirtualDesktopLeft + (targetDisplay.SourceWidth / 2);
        int baseY = currentlyInsideTarget
            ? cur.Y
            : targetDisplay.VirtualDesktopTop + (targetDisplay.SourceHeight / 2);

        (int targetX, int targetY) = CoordinateMapper.ClampToDisplayBounds(
            targetDisplay,
            baseX + pixelDeltaX,
            baseY + pixelDeltaY);

        return MoveAbsoluteVirtualDesktop(targetX, targetY);
    }

    public void EnsureCursorInsideDisplayBeforeButtonOrWheel(DisplayInputGeometry targetDisplay)
    {
        if (!GetCursorPos(out POINT cur))
        {
            return;
        }

        bool inside =
            cur.X >= targetDisplay.VirtualDesktopLeft &&
            cur.X < targetDisplay.VirtualDesktopLeft + targetDisplay.SourceWidth &&
            cur.Y >= targetDisplay.VirtualDesktopTop &&
            cur.Y < targetDisplay.VirtualDesktopTop + targetDisplay.SourceHeight;

        if (!inside)
        {
            int centerX = targetDisplay.VirtualDesktopLeft + (targetDisplay.SourceWidth / 2);
            int centerY = targetDisplay.VirtualDesktopTop + (targetDisplay.SourceHeight / 2);
            MoveAbsoluteVirtualDesktop(centerX, centerY);
        }
    }

    public bool MoveAbsoluteVirtualDesktop(int desktopX, int desktopY)
    {
        int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vWidth = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vHeight = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        // Ánh xạ chuẩn tâm pixel (+0.5) sang không gian [0..65535] của MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_ABSOLUTE
        int absX = Math.Clamp((int)Math.Round(((desktopX - vLeft + 0.5) * 65536.0) / vWidth), 0, 65535);
        int absY = Math.Clamp((int)Math.Round(((desktopY - vTop + 0.5) * 65536.0) / vHeight), 0, 65535);

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new INPUT_UNION
            {
                mi = new MOUSEINPUT
                {
                    dx = absX,
                    dy = absY,
                    mouseData = 0,
                    dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    public bool SendButtonFlag(RemoteMouseButton button, bool isDown)
    {
        uint flag = (button, isDown) switch
        {
            (RemoteMouseButton.Left, true) => MOUSEEVENTF_LEFTDOWN,
            (RemoteMouseButton.Left, false) => MOUSEEVENTF_LEFTUP,
            (RemoteMouseButton.Right, true) => MOUSEEVENTF_RIGHTDOWN,
            (RemoteMouseButton.Right, false) => MOUSEEVENTF_RIGHTUP,
            (RemoteMouseButton.Middle, true) => MOUSEEVENTF_MIDDLEDOWN,
            (RemoteMouseButton.Middle, false) => MOUSEEVENTF_MIDDLEUP,
            _ => 0u
        };

        if (flag == 0)
        {
            return false;
        }

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new INPUT_UNION { mi = new MOUSEINPUT { dwFlags = flag } }
        };

        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    public bool SendAtomicClick(RemoteMouseButton button, int clickCount = 1)
    {
        (uint downFlag, uint upFlag) = button switch
        {
            RemoteMouseButton.Left => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
            RemoteMouseButton.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            RemoteMouseButton.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (0u, 0u)
        };

        if (downFlag == 0)
        {
            return false;
        }

        int repeats = Math.Clamp(clickCount, 1, 2);
        var inputs = new INPUT[repeats * 2];
        for (int i = 0; i < repeats; i++)
        {
            inputs[i * 2] = new INPUT { type = INPUT_MOUSE, u = new INPUT_UNION { mi = new MOUSEINPUT { dwFlags = downFlag } } };
            inputs[(i * 2) + 1] = new INPUT { type = INPUT_MOUSE, u = new INPUT_UNION { mi = new MOUSEINPUT { dwFlags = upFlag } } };
        }

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    public bool SendWheel(int wheelDeltaX, int wheelDeltaY)
    {
        var list = new List<INPUT>(2);
        if (wheelDeltaY != 0)
        {
            list.Add(new INPUT
            {
                type = INPUT_MOUSE,
                u = new INPUT_UNION
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)wheelDeltaY),
                        dwFlags = MOUSEEVENTF_WHEEL
                    }
                }
            });
        }

        if (wheelDeltaX != 0)
        {
            list.Add(new INPUT
            {
                type = INPUT_MOUSE,
                u = new INPUT_UNION
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)wheelDeltaX),
                        dwFlags = MOUSEEVENTF_HWHEEL
                    }
                }
            });
        }

        if (list.Count == 0)
        {
            return true;
        }

        INPUT[] arr = list.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) == arr.Length;
    }

    #region Win32 SendInput Interop

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_UNION
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;
        [FieldOffset(0)]
        public KEYBDINPUT ki;
        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUT_UNION u;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    #endregion
}
