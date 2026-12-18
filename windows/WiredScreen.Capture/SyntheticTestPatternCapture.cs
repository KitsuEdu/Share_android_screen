using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;

namespace WiredScreen.Capture;

/// <summary>
/// Tạo khung hình kiểm thử kỹ thuật độ chính xác cao trong bộ nhớ (32-bit BGRA Top-Down DIBSection):
/// - Nền sáng &amp; nền tối song song
/// - Chữ tiếng Việt có dấu nhiều kích thước ("WiredScreen — Kiểm thử truyền hình ảnh tiếng Việt sắc nét")
/// - Đường nét mảnh 1px, lưới căn chỉnh tỷ lệ khung hình &amp; viền an toàn chống crop
/// - Bảng màu chuẩn (Đỏ, Lục, Lam, Lục lam, Hồng sẫm, Vàng, Trắng, Đen) &amp; dải Gradient mượt
/// - Đồng hồ thời gian thực có milliseconds (HH:mm:ss.fff) &amp; Frame Counter
/// - Khối chuyển động nhanh, thanh quét ngang và vùng nội dung tĩnh để kiểm tra chất lượng H.264.
/// Tuyệt đối không lưu file ra ổ cứng.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SyntheticTestPatternCapture : IScreenCapture
{
    private readonly int _width;
    private readonly int _height;
    private readonly int _rowPitch;
    private readonly byte[] _reusableBuffer;
    private readonly Stopwatch _streamClock = Stopwatch.StartNew();

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private IntPtr _fontTitle;
    private IntPtr _fontSubtitle;
    private IntPtr _fontClock;
    private IntPtr _fontSmall;
    private ulong _frameCounter;
    private bool _disposed;

    public string EngineName => "Internal Synthetic Test Pattern Generator (GDI DIB Zero-Disk)";
    public int SourceWidth => _width;
    public int SourceHeight => _height;

    public SyntheticTestPatternCapture(int width = 1340, int height = 800)
    {
        _width = Math.Max(320, width);
        _height = Math.Max(240, height);
        _rowPitch = _width * 4;
        _reusableBuffer = new byte[_rowPitch * _height];

        InitializeDibSurface();
    }

    private void InitializeDibSurface()
    {
        _memDc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = _width,
                biHeight = -_height, // Top-down BGRA32
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
        if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
        {
            throw new InvalidOperationException("Không thể khởi tạo bề mặt bộ nhớ DIBSection cho Test Pattern.");
        }

        _oldBitmap = SelectObject(_memDc, _dibBitmap);
        SetBkMode(_memDc, 1); // TRANSPARENT

        _fontTitle = CreateSegoeFont(30, bold: true);
        _fontSubtitle = CreateSegoeFont(20, bold: false);
        _fontClock = CreateConsolasFont(34, bold: true);
        _fontSmall = CreateSegoeFont(15, bold: false);
    }

    public unsafe bool TryCaptureNextFrame(int timeoutMs, out CapturedBgraFrame? frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var sw = Stopwatch.StartNew();
        ulong frameNo = ++_frameCounter;
        double elapsedSec = _streamClock.Elapsed.TotalSeconds;

        byte* basePtr = (byte*)_dibBits;
        RenderPixelRegions(basePtr, _width, _height, _rowPitch, frameNo, elapsedSec);
        RenderVietnameseTypographyAndShapes(frameNo);

        Marshal.Copy(_dibBits, _reusableBuffer, 0, _reusableBuffer.Length);
        sw.Stop();

        frame = new CapturedBgraFrame
        {
            Buffer = _reusableBuffer,
            Width = _width,
            Height = _height,
            RowPitch = _rowPitch,
            TimestampUs = (long)(_streamClock.Elapsed.TotalMilliseconds * 1000.0),
            FrameIndex = frameNo,
            CaptureDurationMs = sw.Elapsed.TotalMilliseconds,
            IsDuplicateIdleFrame = false
        };
        return true;
    }

    private static unsafe void RenderPixelRegions(byte* ptr, int w, int h, int stride, ulong frameNo, double tSec)
    {
        int splitX = w / 2;
        int colorBarTop = (int)(h * 0.50);
        int colorBarBottom = (int)(h * 0.64);
        int gradTop = colorBarBottom;
        int gradBottom = (int)(h * 0.74);
        int motionTop = gradBottom + 8;
        int motionBottom = h - 18;

        // 8 cột bảng màu chuẩn (B, G, R)
        (byte B, byte G, byte R)[] bars =
        [
            (235, 235, 235), // Trắng
            (16, 220, 220),  // Vàng
            (220, 220, 16),  // Lục lam (Cyan)
            (24, 210, 24),   // Lục (Green)
            (210, 24, 210),  // Hồng sẫm (Magenta)
            (24, 24, 220),   // Đỏ (Red)
            (225, 48, 24),   // Lam (Blue)
            (22, 24, 28)     // Đen tham chiếu
        ];

        int fastBarX = (int)((frameNo * 14UL) % (ulong)Math.Max(1, w - 90));
        int slowBoxX = (int)(((Math.Sin(tSec * 2.4) * 0.5) + 0.5) * Math.Max(1, w - 180));
        nint baseAddr = (nint)ptr;

        Parallel.For(0, h, y =>
        {
            byte* row = (byte*)baseAddr + (y * stride);

            for (int x = 0; x < w; x++)
            {
                byte b, g, r;

                if (x < 2 || x >= w - 2 || y < 2 || y >= h - 2)
                {
                    b = 246; g = 130; r = 59;
                }
                else if (y >= colorBarTop && y < colorBarBottom)
                {
                    int barIdx = Math.Clamp((x * bars.Length) / w, 0, bars.Length - 1);
                    (b, g, r) = bars[barIdx];
                }
                else if (y >= gradTop && y < gradBottom)
                {
                    byte lum = (byte)((x * 255) / Math.Max(1, w - 1));
                    b = lum; g = lum; r = lum;
                }
                else if (y >= motionTop && y < motionBottom)
                {
                    b = 30; g = 24; r = 20;
                    if (x >= fastBarX && x < fastBarX + 90)
                    {
                        b = 80; g = 230; r = 50;
                    }
                    else if (x >= slowBoxX && x < slowBoxX + 140 && y >= motionTop + 18 && y < motionBottom - 18)
                    {
                        b = 60; g = 155; r = 250;
                    }
                    else if ((x % 40) == 0 || (y % 40) == 0)
                    {
                        b = 62; g = 54; r = 48;
                    }
                }
                else
                {
                    if (x < splitX)
                    {
                        b = 34; g = 25; r = 20;
                        if ((x % 64) == 0 || (y % 64) == 0)
                        {
                            b = 54; g = 43; r = 36;
                        }
                    }
                    else
                    {
                        b = 248; g = 245; r = 243;
                        if ((x % 64) == 0 || (y % 64) == 0)
                        {
                            b = 224; g = 218; r = 212;
                        }
                    }
                }

                int px = x * 4;
                row[px + 0] = b;
                row[px + 1] = g;
                row[px + 2] = r;
                row[px + 3] = 255;
            }
        });
    }

    private void RenderVietnameseTypographyAndShapes(ulong frameNo)
    {
        int splitX = _width / 2;
        string nowText = DateTime.Now.ToString("HH:mm:ss.fff");

        // Vùng nền tối bên trái
        SelectObject(_memDc, _fontTitle);
        SetTextColor(_memDc, ToColorRef(235, 242, 252));
        DrawString("WiredScreen — Nguồn Kiểm Thử Trực Tiếp", 24, 20, splitX - 20, 70);

        SelectObject(_memDc, _fontSubtitle);
        SetTextColor(_memDc, ToColorRef(147, 197, 253));
        DrawString("Tiếng Việt nền tối: Ánh xạ độ phân giải & kiểm tra chữ mảnh", 24, 66, splitX - 20, 105);

        SelectObject(_memDc, _fontSmall);
        SetTextColor(_memDc, ToColorRef(205, 214, 226));
        DrawString($"Độ phân giải gốc: {_width} x {_height} | Kênh USB Loopback 127.0.0.1 (100% Offline)", 24, 104, splitX - 20, 136);
        DrawString("Vùng đứng yên (Static Region): Kiểm tra sắc độ H.264 & khả năng giữ nét chi tiết nhỏ 1234567890.", 24, 134, splitX - 20, 166);

        SelectObject(_memDc, _fontClock);
        SetTextColor(_memDc, ToColorRef(74, 222, 128));
        DrawString($"TIME : {nowText}", 24, 182, splitX - 20, 235);
        SetTextColor(_memDc, ToColorRef(250, 204, 21));
        DrawString($"FRAME: #{frameNo:D6}", 24, 232, splitX - 20, 285);

        // Vùng nền sáng bên phải + Icon hình học sắc cạnh
        SelectObject(_memDc, _fontTitle);
        SetTextColor(_memDc, ToColorRef(20, 28, 40));
        DrawString("Kiểm Tra Hiển Thị Nền Sáng (Light UI)", splitX + 24, 20, _width - 20, 70);

        SelectObject(_memDc, _fontSubtitle);
        SetTextColor(_memDc, ToColorRef(29, 78, 216));
        DrawString("Độ tương phản văn bản Figma / Trình duyệt / Tài liệu kỹ thuật", splitX + 24, 66, _width - 20, 105);

        SelectObject(_memDc, _fontSmall);
        SetTextColor(_memDc, ToColorRef(55, 65, 81));
        DrawString("Cỡ chữ nhỏ (15px): Cộng hòa Xã hội Chủ nghĩa Việt Nam — Độc lập - Tự do - Hạnh phúc.", splitX + 24, 104, _width - 20, 136);
        DrawString("Viền khung màu xanh bên ngoài giúp xác nhận hình ảnh không bị cắt xén (0% overscan crop).", splitX + 24, 134, _width - 20, 166);

        // Vẽ biểu tượng màn hình kép (Icon Vector GDI) trên nền sáng
        IntPtr penBlue = CreatePen(0, 2, ToColorRef(37, 99, 235));
        IntPtr oldPen = SelectObject(_memDc, penBlue);
        Rectangle(_memDc, splitX + 26, 186, splitX + 136, 256);
        Rectangle(_memDc, splitX + 154, 198, splitX + 238, 256);
        SelectObject(_memDc, oldPen);
        DeleteObject(penBlue);

        SetTextColor(_memDc, ToColorRef(30, 64, 175));
        DrawString("PC  --->  USB  --->  Tablet", splitX + 256, 212, _width - 24, 250);
    }

    private void DrawString(string text, int left, int top, int right, int bottom)
    {
        var rc = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        DrawTextW(_memDc, text, text.Length, ref rc, 0x00000800); // DT_NOPREFIX
    }

    private static uint ToColorRef(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

    private static IntPtr CreateSegoeFont(int heightPx, bool bold) =>
        CreateFontW(-heightPx, 0, 0, 0, bold ? 700 : 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

    private static IntPtr CreateConsolasFont(int heightPx, bool bold) =>
        CreateFontW(-heightPx, 0, 0, 0, bold ? 700 : 400, 0, 0, 0, 1, 0, 0, 5, 0, "Consolas");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_fontTitle != IntPtr.Zero) DeleteObject(_fontTitle);
        if (_fontSubtitle != IntPtr.Zero) DeleteObject(_fontSubtitle);
        if (_fontClock != IntPtr.Zero) DeleteObject(_fontClock);
        if (_fontSmall != IntPtr.Zero) DeleteObject(_fontSmall);

        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldBitmap);
        }

        if (_dibBitmap != IntPtr.Zero) DeleteObject(_dibBitmap);
        if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
    }

    #region GDI32 / USER32 Interop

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

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet,
        uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);

    [DllImport("gdi32.dll")]
    private static extern bool Rectangle(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);

    #endregion
}
