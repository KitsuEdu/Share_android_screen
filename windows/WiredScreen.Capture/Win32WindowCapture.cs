using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;

namespace WiredScreen.Capture;

/// <summary>
/// Thu nhận trực tiếp nội dung của một cửa sổ Windows thực tế (<c>HWND</c>) thông qua <c>PrintWindow(..., PW_RENDERFULLCONTENT)</c>
/// vào bề mặt bộ nhớ DIBSection 32-bit BGRA.
/// - Chỉ thu đúng cửa sổ được chỉ định (ví dụ cửa sổ thử nghiệm WPF của WiredScreen), tuyệt đối không chụp lọt các cửa sổ công việc khác trên màn hình.
/// - Tự động điều chỉnh lại bề mặt DIB khi cửa sổ thay đổi kích thước.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32WindowCapture : IScreenCapture
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    private readonly IntPtr _hwnd;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private byte[] _buffer = Array.Empty<byte>();
    private int _width;
    private int _height;
    private ulong _frameIndex;
    private bool _disposed;

    public string EngineName => "Win32 Direct Window Composition Capture (PW_RENDERFULLCONTENT)";
    public int SourceWidth => _width;
    public int SourceHeight => _height;

    public Win32WindowCapture(nint windowHandle)
    {
        if (windowHandle == 0 || !IsWindow(windowHandle))
        {
            throw new ArgumentException("Cửa sổ mục tiêu không tồn tại hoặc đã bị đóng.", nameof(windowHandle));
        }

        _hwnd = windowHandle;
        EnsureSurfaceForCurrentWindowSize();
    }

    public bool TryCaptureNextFrame(int timeoutMs, out CapturedBgraFrame? frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        frame = null;

        if (!IsWindow(_hwnd))
        {
            throw new InvalidOperationException("Cửa sổ đang truyền đã bị đóng.");
        }

        if (!EnsureSurfaceForCurrentWindowSize())
        {
            return false;
        }

        var sw = Stopwatch.StartNew();
        bool ok = PrintWindow(_hwnd, _memDc, PW_RENDERFULLCONTENT);
        if (!ok)
        {
            ok = PrintWindow(_hwnd, _memDc, 0);
        }

        if (!ok)
        {
            return false;
        }

        Marshal.Copy(_dibBits, _buffer, 0, _buffer.Length);
        sw.Stop();

        frame = new CapturedBgraFrame
        {
            Buffer = _buffer,
            Width = _width,
            Height = _height,
            RowPitch = _width * 4,
            TimestampUs = (long)(_clock.Elapsed.TotalMilliseconds * 1000.0),
            FrameIndex = ++_frameIndex,
            CaptureDurationMs = sw.Elapsed.TotalMilliseconds,
            IsDuplicateIdleFrame = false
        };
        return true;
    }

    private bool EnsureSurfaceForCurrentWindowSize()
    {
        if (!GetWindowRect(_hwnd, out RECT rc))
        {
            return false;
        }

        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < 64 || h < 64)
        {
            return false; // Cửa sổ đang bị thu nhỏ (minimized)
        }

        // Căn chẵn pixel cho YUV 4:2:0
        w &= ~1;
        h &= ~1;

        if (w == _width && h == _height && _dibBitmap != IntPtr.Zero)
        {
            return true;
        }

        ReleaseDib();

        _memDc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            }
        };

        _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
        if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
        {
            ReleaseDib();
            return false;
        }

        _oldBitmap = SelectObject(_memDc, _dibBitmap);
        _width = w;
        _height = h;
        _buffer = new byte[w * h * 4];
        return true;
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }

        if (_dibBitmap != IntPtr.Zero)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        _dibBits = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseDib();
    }

    #region Win32 Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    #endregion
}
