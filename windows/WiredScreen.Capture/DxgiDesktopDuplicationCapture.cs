using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;

namespace WiredScreen.Capture;

/// <summary>
/// Thu nhận toàn bộ màn hình Windows (chính, phụ hoặc ảo) bằng Direct3D 11 + DXGI Desktop Duplication API (<c>IDXGIOutput1::DuplicateOutput</c>).
/// Hoàn thiện cho Task 04B (Level 3 Real Desktop Streaming):
/// - Ghép chính xác con trỏ chuột phần cứng (Hardware Cursor) từ <c>IDXGIOutputDuplication::GetFramePointerShape</c>
///   (hỗ trợ đủ 3 định dạng: 32-bit Color Alpha, 1-bit Monochrome AND/XOR I-beam, và 32-bit Masked Color XOR).
/// - Không bao giờ vẽ trùng 2 con trỏ: khi hệ thống dùng Software Cursor vẽ sẵn trong frame, DXGI đặt <c>PointerPosition.Visible = 0</c>.
/// - Cập nhật vị trí con trỏ thời gian thực ngay cả khi màn hình desktop hoàn toàn đứng yên (<c>LastPresentTime == 0 &amp;&amp; LastMouseUpdateTime != 0</c>)
///   mà không cần đọc lại texture từ GPU.
/// - Đọc vị trí con trỏ ban đầu qua Win32 <c>GetCursorInfo</c> (Per-Monitor DPI V2) khi người dùng chưa nhích chuột ở giây đầu tiên.
/// - Hỗ trợ xoay màn hình (<c>DXGI_MODE_ROTATION</c> 0/90/180/270), tự động phục hồi khi đổi độ phân giải hoặc gặp <c>DXGI_ERROR_ACCESS_LOST</c>.
/// - Tuyệt đối không ghi hình ảnh ra ổ cứng, không can thiệp DRM/Secure Desktop.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DxgiDesktopDuplicationCapture : IScreenCapture
{
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);

    private const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME = 0x00000001;
    private const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR = 0x00000002;
    private const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR = 0x00000004;

    private readonly uint _adapterIndex;
    private readonly uint _outputIndex;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;

    private byte[] _desktopBuffer = Array.Empty<byte>();
    private byte[] _compositedBuffer = Array.Empty<byte>();

    // Trạng thái con trỏ phần cứng DXGI
    private byte[] _pointerShapeBuffer = Array.Empty<byte>();
    private int _pointerShapeValidBytes;
    private DXGI_OUTDUPL_POINTER_SHAPE_INFO _pointerShapeInfo;
    private bool _hasDxgiMouseState;
    private bool _pointerVisible;
    private int _pointerX;
    private int _pointerY;

    private int _desktopLeft;
    private int _desktopTop;
    private int _width;
    private int _height;
    private uint _stagingWidth;
    private uint _stagingHeight;
    private int _rotation = 1; // 1=Identity, 2=Rotate90, 3=Rotate180, 4=Rotate270
    private ulong _frameIndex;
    private bool _hasCapturedAtLeastOneFrame;
    private int _consecutiveAccessLostRecoveries;
    private bool _disposed;

    public string EngineName => "Direct3D 11 + DXGI Desktop Duplication (Hardware Cursor Composited)";
    public int SourceWidth => _width;
    public int SourceHeight => _height;

    public DxgiDesktopDuplicationCapture(int adapterIndex, int outputIndex)
    {
        _adapterIndex = (uint)Math.Max(0, adapterIndex);
        _outputIndex = (uint)Math.Max(0, outputIndex);
        InitializeDuplication();
    }

    private void InitializeDuplication()
    {
        ReleaseResources();

        Guid iidFactory = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
        int hr = CreateDXGIFactory1(ref iidFactory, out IDXGIFactory1? factory);
        if (hr != 0 || factory is null)
        {
            throw new InvalidOperationException($"CreateDXGIFactory1 thất bại (0x{hr:X8}).");
        }

        IDXGIAdapter1? adapter = null;
        IDXGIOutput? output = null;

        try
        {
            hr = factory.EnumAdapters1(_adapterIndex, out adapter);
            if (hr != 0 || adapter is null)
            {
                throw new InvalidOperationException($"Không tìm thấy GPU Adapter #{_adapterIndex} (0x{hr:X8}).");
            }

            hr = adapter.EnumOutputs(_outputIndex, out output);
            if (hr != 0 || output is null)
            {
                throw new InvalidOperationException($"Không tìm thấy màn hình Output #{_outputIndex} trên GPU #{_adapterIndex} (0x{hr:X8}).");
            }

            if (output.GetDesc(out DXGI_OUTPUT_DESC outDesc) != 0 || outDesc.AttachedToDesktop == 0)
            {
                throw new InvalidOperationException("Màn hình đã chọn hiện không gắn vào Windows Desktop.");
            }

            _desktopLeft = outDesc.DesktopCoordinates.Left;
            _desktopTop = outDesc.DesktopCoordinates.Top;
            _rotation = outDesc.Rotation is >= 1 and <= 4 ? outDesc.Rotation : 1;

            int logicalW = Math.Max(64, outDesc.DesktopCoordinates.Right - outDesc.DesktopCoordinates.Left);
            int logicalH = Math.Max(64, outDesc.DesktopCoordinates.Bottom - outDesc.DesktopCoordinates.Top);
            EnsureOutputBuffers(logicalW, logicalH);

            uint[] featureLevels = [0xb100, 0xb000, 0xa100, 0xa000];
            hr = D3D11CreateDevice(
                adapter,
                driverType: 0,
                software: IntPtr.Zero,
                flags: 0x20u,
                pFeatureLevels: featureLevels,
                featureLevels: (uint)featureLevels.Length,
                sdkVersion: 7,
                ppDevice: out _d3dDevice,
                pFeatureLevel: out _,
                ppImmediateContext: out _d3dContext);

            if (hr != 0 || _d3dDevice is null || _d3dContext is null)
            {
                throw new InvalidOperationException($"D3D11CreateDevice thất bại (0x{hr:X8}).");
            }

            var output1 = (IDXGIOutput1)output;
            hr = output1.DuplicateOutput(_d3dDevice, out _duplication);
            if (hr != 0 || _duplication is null)
            {
                throw new InvalidOperationException($"DuplicateOutput thất bại (0x{hr:X8}). Màn hình có thể đang ở Secure Desktop (UAC/LockScreen) hoặc đạt giới hạn phiên DXGI.");
            }

            uint rawTexW = (_rotation is 2 or 4) ? (uint)logicalH : (uint)logicalW;
            uint rawTexH = (_rotation is 2 or 4) ? (uint)logicalW : (uint)logicalH;
            EnsureStagingTexture(rawTexW, rawTexH);
            _consecutiveAccessLostRecoveries = 0;
        }
        finally
        {
            if (output is not null) Marshal.ReleaseComObject(output);
            if (adapter is not null) Marshal.ReleaseComObject(adapter);
            Marshal.ReleaseComObject(factory);
        }
    }

    private void EnsureOutputBuffers(int width, int height)
    {
        int byteCount = width * height * 4;
        if (_width == width && _height == height && _desktopBuffer.Length == byteCount && _compositedBuffer.Length == byteCount)
        {
            return;
        }

        _width = width;
        _height = height;
        _desktopBuffer = new byte[byteCount];
        _compositedBuffer = new byte[byteCount];
    }

    private void EnsureStagingTexture(uint rawWidth, uint rawHeight)
    {
        if (_stagingTexture is not null && _stagingWidth == rawWidth && _stagingHeight == rawHeight)
        {
            return;
        }

        if (_stagingTexture is not null)
        {
            Marshal.ReleaseComObject(_stagingTexture);
            _stagingTexture = null;
        }

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = rawWidth,
            Height = rawHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 3, // D3D11_USAGE_STAGING
            BindFlags = 0,
            CPUAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
            MiscFlags = 0
        };

        int hr = _d3dDevice!.CreateTexture2D(ref desc, IntPtr.Zero, out _stagingTexture);
        if (hr != 0 || _stagingTexture is null)
        {
            throw new InvalidOperationException($"Không thể tạo D3D11 Staging Texture {rawWidth}x{rawHeight} (0x{hr:X8}).");
        }

        _stagingWidth = rawWidth;
        _stagingHeight = rawHeight;

        int orientedW = (_rotation is 2 or 4) ? (int)rawHeight : (int)rawWidth;
        int orientedH = (_rotation is 2 or 4) ? (int)rawWidth : (int)rawHeight;
        EnsureOutputBuffers(orientedW, orientedH);
    }

    public unsafe bool TryCaptureNextFrame(int timeoutMs, out CapturedBgraFrame? frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        frame = null;

        if (_duplication is null || _d3dContext is null)
        {
            InitializeDuplication();
        }

        var sw = Stopwatch.StartNew();
        uint waitMs = !_hasCapturedAtLeastOneFrame ? (uint)Math.Max(100, timeoutMs) : (uint)Math.Max(1, timeoutMs);
        int hr = _duplication!.AcquireNextFrame(waitMs, out DXGI_OUTDUPL_FRAME_INFO frameInfo, out IDXGIResource? desktopResource);

        if (hr == DXGI_ERROR_WAIT_TIMEOUT)
        {
            // Ngay cả khi DWM không có sự kiện frame mới (desktop đứng yên), kiểm tra xem con trỏ hệ thống có dịch chuyển
            // ở giai đoạn trước khi DXGI gửi sự kiện chuột đầu tiên hay không
            if (_hasCapturedAtLeastOneFrame && !_hasDxgiMouseState && TryPollFallbackWin32CursorChanged())
            {
                byte[] outBuf = ComposeOutputBufferWithCursor();
                sw.Stop();
                frame = BuildCapturedFrame(outBuf, sw.Elapsed.TotalMilliseconds, isDuplicate: false);
                return true;
            }

            return false;
        }

        if (hr == DXGI_ERROR_ACCESS_LOST || hr == DXGI_ERROR_INVALID_CALL)
        {
            _consecutiveAccessLostRecoveries++;
            if (_consecutiveAccessLostRecoveries > 6)
            {
                throw new InvalidOperationException($"Mất quyền truy cập DXGI Desktop Duplication liên tiếp (0x{hr:X8}).");
            }

            InitializeDuplication();
            return false;
        }

        if (hr != 0 || desktopResource is null)
        {
            return false;
        }

        try
        {
            bool desktopChanged = (frameInfo.LastPresentTime != 0) || !_hasCapturedAtLeastOneFrame;
            bool cursorShapeChanged = frameInfo.PointerShapeBufferSize > 0;
            bool cursorPosChanged = frameInfo.LastMouseUpdateTime != 0;

            if (cursorShapeChanged)
            {
                UpdateDxgiPointerShape(frameInfo.PointerShapeBufferSize);
            }

            if (cursorPosChanged)
            {
                _hasDxgiMouseState = true;
                _pointerVisible = frameInfo.PointerPosition.Visible != 0;
                _pointerX = frameInfo.PointerPosition.Position.X;
                _pointerY = frameInfo.PointerPosition.Position.Y;
            }

            if (!desktopChanged && !cursorShapeChanged && !cursorPosChanged)
            {
                return false;
            }

            if (desktopChanged)
            {
                var gpuTexture = (ID3D11Texture2D)desktopResource;
                gpuTexture.GetDesc(out D3D11_TEXTURE2D_DESC texDesc);

                EnsureStagingTexture(texDesc.Width, texDesc.Height);
                _d3dContext!.CopyResource(_stagingTexture!, gpuTexture);

                int hrMap = _d3dContext.Map(_stagingTexture!, 0, 1 /* D3D11_MAP_READ */, 0, out D3D11_MAPPED_SUBRESOURCE mapped);
                if (hrMap != 0 || mapped.pData == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    CopyStagingSurfaceToDesktopBuffer((byte*)mapped.pData, (int)mapped.RowPitch, (int)texDesc.Width, (int)texDesc.Height);
                }
                finally
                {
                    _d3dContext.Unmap(_stagingTexture!, 0);
                }

                _hasCapturedAtLeastOneFrame = true;
            }

            byte[] finalBuffer = ComposeOutputBufferWithCursor();
            sw.Stop();
            frame = BuildCapturedFrame(finalBuffer, sw.Elapsed.TotalMilliseconds, isDuplicate: false);
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(desktopResource);
            _duplication?.ReleaseFrame();
        }
    }

    private unsafe void CopyStagingSurfaceToDesktopBuffer(byte* srcBase, int srcPitch, int rawW, int rawH)
    {
        fixed (byte* dstBase = _desktopBuffer)
        {
            if (_rotation == 1) // Identity (phổ biến nhất: copy theo từng dòng cực nhanh)
            {
                int dstStride = _width * 4;
                if (srcPitch == dstStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, _desktopBuffer.Length, _desktopBuffer.Length);
                }
                else
                {
                    for (int y = 0; y < _height; y++)
                    {
                        Buffer.MemoryCopy(srcBase + (y * srcPitch), dstBase + (y * dstStride), dstStride, dstStride);
                    }
                }
            }
            else if (_rotation == 3) // 180 độ
            {
                int dstStride = _width * 4;
                for (int y = 0; y < _height; y++)
                {
                    uint* sRow = (uint*)(srcBase + ((_height - 1 - y) * srcPitch));
                    uint* dRow = (uint*)(dstBase + (y * dstStride));
                    for (int x = 0; x < _width; x++)
                    {
                        dRow[x] = sRow[_width - 1 - x];
                    }
                }
            }
            else if (_rotation == 2) // 90 độ
            {
                int dstStride = _width * 4;
                for (int y = 0; y < _height; y++)
                {
                    uint* dRow = (uint*)(dstBase + (y * dstStride));
                    for (int x = 0; x < _width; x++)
                    {
                        int sx = y;
                        int sy = rawH - 1 - x;
                        if ((uint)sx < (uint)rawW && (uint)sy < (uint)rawH)
                        {
                            dRow[x] = *(uint*)(srcBase + (sy * srcPitch) + (sx * 4));
                        }
                    }
                }
            }
            else if (_rotation == 4) // 270 độ
            {
                int dstStride = _width * 4;
                for (int y = 0; y < _height; y++)
                {
                    uint* dRow = (uint*)(dstBase + (y * dstStride));
                    for (int x = 0; x < _width; x++)
                    {
                        int sx = rawW - 1 - y;
                        int sy = x;
                        if ((uint)sx < (uint)rawW && (uint)sy < (uint)rawH)
                        {
                            dRow[x] = *(uint*)(srcBase + (sy * srcPitch) + (sx * 4));
                        }
                    }
                }
            }
        }
    }

    private unsafe void UpdateDxgiPointerShape(uint requiredSize)
    {
        if (_duplication is null || requiredSize == 0 || requiredSize > 4 * 1024 * 1024)
        {
            return;
        }

        if (_pointerShapeBuffer.Length < requiredSize)
        {
            _pointerShapeBuffer = new byte[requiredSize];
        }

        fixed (byte* pBuf = _pointerShapeBuffer)
        {
            int hr = _duplication.GetFramePointerShape(
                (uint)_pointerShapeBuffer.Length,
                (IntPtr)pBuf,
                out uint actualRequired,
                out DXGI_OUTDUPL_POINTER_SHAPE_INFO shapeInfo);

            if (hr == 0 && actualRequired > 0)
            {
                _pointerShapeValidBytes = (int)actualRequired;
                _pointerShapeInfo = shapeInfo;
            }
        }
    }

    private byte[] ComposeOutputBufferWithCursor()
    {
        if (_hasDxgiMouseState)
        {
            // Khi DXGI quản lý trạng thái chuột: nếu Visible == false (chuột ở màn hình khác hoặc đã là Software Cursor trong frame),
            // trả thẳng _desktopBuffer không vẽ đè thêm để tránh hiện tượng 2 con trỏ.
            if (!_pointerVisible || _pointerShapeValidBytes <= 0 || _pointerShapeInfo.Width == 0 || _pointerShapeInfo.Height == 0)
            {
                return _desktopBuffer;
            }

            Buffer.BlockCopy(_desktopBuffer, 0, _compositedBuffer, 0, _desktopBuffer.Length);
            BlendDxgiHardwareCursor(_compositedBuffer);
            return _compositedBuffer;
        }

        // Trước khi người dùng nhích chuột lần đầu tiên trong phiên DXGI, dùng Win32 GetCursorInfo để hiển thị ngay con trỏ hiện tại
        if (TryCompositeInitialWin32Cursor())
        {
            return _compositedBuffer;
        }

        return _desktopBuffer;
    }

    private void BlendDxgiHardwareCursor(byte[] targetBgra)
    {
        int curW = (int)_pointerShapeInfo.Width;
        int curH = _pointerShapeInfo.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME
            ? (int)(_pointerShapeInfo.Height / 2)
            : (int)_pointerShapeInfo.Height;
        int pitch = (int)_pointerShapeInfo.Pitch;

        if (curW <= 0 || curH <= 0 || pitch <= 0)
        {
            return;
        }

        int drawX = _pointerX;
        int drawY = _pointerY;

        int startCx = Math.Max(0, -drawX);
        int startCy = Math.Max(0, -drawY);
        int endCx = Math.Min(curW, _width - drawX);
        int endCy = Math.Min(curH, _height - drawY);

        if (startCx >= endCx || startCy >= endCy)
        {
            return;
        }

        int dstStride = _width * 4;

        if (_pointerShapeInfo.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR)
        {
            for (int cy = startCy; cy < endCy; cy++)
            {
                int srcRow = cy * pitch;
                int dstRow = (drawY + cy) * dstStride;

                for (int cx = startCx; cx < endCx; cx++)
                {
                    int sIdx = srcRow + (cx * 4);
                    if (sIdx + 3 >= _pointerShapeValidBytes) break;

                    int a = _pointerShapeBuffer[sIdx + 3];
                    if (a == 0) continue;

                    int dIdx = dstRow + ((drawX + cx) * 4);
                    int sB = _pointerShapeBuffer[sIdx + 0];
                    int sG = _pointerShapeBuffer[sIdx + 1];
                    int sR = _pointerShapeBuffer[sIdx + 2];

                    if (a == 255)
                    {
                        targetBgra[dIdx + 0] = (byte)sB;
                        targetBgra[dIdx + 1] = (byte)sG;
                        targetBgra[dIdx + 2] = (byte)sR;
                        targetBgra[dIdx + 3] = 255;
                    }
                    else
                    {
                        int invA = 255 - a;
                        targetBgra[dIdx + 0] = (byte)Math.Min(255, ((sB * a + targetBgra[dIdx + 0] * invA + 127) / 255));
                        targetBgra[dIdx + 1] = (byte)Math.Min(255, ((sG * a + targetBgra[dIdx + 1] * invA + 127) / 255));
                        targetBgra[dIdx + 2] = (byte)Math.Min(255, ((sR * a + targetBgra[dIdx + 2] * invA + 127) / 255));
                        targetBgra[dIdx + 3] = 255;
                    }
                }
            }
        }
        else if (_pointerShapeInfo.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME)
        {
            int xorOffset = curH * pitch;
            for (int cy = startCy; cy < endCy; cy++)
            {
                int andRow = cy * pitch;
                int xorRow = xorOffset + (cy * pitch);
                int dstRow = (drawY + cy) * dstStride;

                for (int cx = startCx; cx < endCx; cx++)
                {
                    int byteOffset = cx >> 3;
                    byte bitMask = (byte)(0x80 >> (cx & 7));

                    if (xorRow + byteOffset >= _pointerShapeValidBytes) break;

                    bool andBit = (_pointerShapeBuffer[andRow + byteOffset] & bitMask) != 0;
                    bool xorBit = (_pointerShapeBuffer[xorRow + byteOffset] & bitMask) != 0;

                    int dIdx = dstRow + ((drawX + cx) * 4);
                    if (!andBit && !xorBit)
                    {
                        targetBgra[dIdx + 0] = 0;
                        targetBgra[dIdx + 1] = 0;
                        targetBgra[dIdx + 2] = 0;
                        targetBgra[dIdx + 3] = 255;
                    }
                    else if (!andBit && xorBit)
                    {
                        targetBgra[dIdx + 0] = 255;
                        targetBgra[dIdx + 1] = 255;
                        targetBgra[dIdx + 2] = 255;
                        targetBgra[dIdx + 3] = 255;
                    }
                    else if (andBit && xorBit)
                    {
                        targetBgra[dIdx + 0] = (byte)(255 - targetBgra[dIdx + 0]);
                        targetBgra[dIdx + 1] = (byte)(255 - targetBgra[dIdx + 1]);
                        targetBgra[dIdx + 2] = (byte)(255 - targetBgra[dIdx + 2]);
                        targetBgra[dIdx + 3] = 255;
                    }
                }
            }
        }
        else if (_pointerShapeInfo.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR)
        {
            for (int cy = startCy; cy < endCy; cy++)
            {
                int srcRow = cy * pitch;
                int dstRow = (drawY + cy) * dstStride;

                for (int cx = startCx; cx < endCx; cx++)
                {
                    int sIdx = srcRow + (cx * 4);
                    if (sIdx + 3 >= _pointerShapeValidBytes) break;

                    int mask = _pointerShapeBuffer[sIdx + 3];
                    int sB = _pointerShapeBuffer[sIdx + 0];
                    int sG = _pointerShapeBuffer[sIdx + 1];
                    int sR = _pointerShapeBuffer[sIdx + 2];
                    int dIdx = dstRow + ((drawX + cx) * 4);

                    if (mask == 0)
                    {
                        targetBgra[dIdx + 0] = (byte)sB;
                        targetBgra[dIdx + 1] = (byte)sG;
                        targetBgra[dIdx + 2] = (byte)sR;
                        targetBgra[dIdx + 3] = 255;
                    }
                    else
                    {
                        targetBgra[dIdx + 0] = (byte)(targetBgra[dIdx + 0] ^ sB);
                        targetBgra[dIdx + 1] = (byte)(targetBgra[dIdx + 1] ^ sG);
                        targetBgra[dIdx + 2] = (byte)(targetBgra[dIdx + 2] ^ sR);
                        targetBgra[dIdx + 3] = 255;
                    }
                }
            }
        }
    }

    private int _lastFallbackWin32X = int.MinValue;
    private int _lastFallbackWin32Y = int.MinValue;

    private bool TryPollFallbackWin32CursorChanged()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0)
        {
            return false;
        }

        if (ci.ptScreenPos.X != _lastFallbackWin32X || ci.ptScreenPos.Y != _lastFallbackWin32Y)
        {
            _lastFallbackWin32X = ci.ptScreenPos.X;
            _lastFallbackWin32Y = ci.ptScreenPos.Y;
            return true;
        }

        return false;
    }

    private bool TryCompositeInitialWin32Cursor()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1 /* CURSOR_SHOWING */) == 0 || ci.hCursor == IntPtr.Zero)
        {
            return false;
        }

        int relX = ci.ptScreenPos.X - _desktopLeft;
        int relY = ci.ptScreenPos.Y - _desktopTop;
        if (relX < -32 || relY < -32 || relX >= _width + 32 || relY >= _height + 32)
        {
            return false; // Chuột đang nằm ở màn hình khác
        }

        int hotspotX = 0;
        int hotspotY = 0;
        if (GetIconInfo(ci.hCursor, out ICONINFO iconInfo))
        {
            hotspotX = iconInfo.xHotspot;
            hotspotY = iconInfo.yHotspot;
            if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
            if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
        }

        int drawX = relX - hotspotX;
        int drawY = relY - hotspotY;

        Buffer.BlockCopy(_desktopBuffer, 0, _compositedBuffer, 0, _desktopBuffer.Length);

        // Dựng vùng nhỏ 64x64 để vẽ icon con trỏ bằng DrawIconEx mà không cần cấp phát DIB toàn màn hình
        const int padSize = 64;
        IntPtr memDc = CreateCompatibleDC(IntPtr.Zero);
        if (memDc == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = padSize,
                    biHeight = -padSize,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            IntPtr dib = CreateDIBSection(memDc, ref bmi, 0, out IntPtr pBits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || pBits == IntPtr.Zero)
            {
                return false;
            }

            IntPtr old = SelectObject(memDc, dib);
            try
            {
                int dstStride = _width * 4;
                byte[] patch = new byte[padSize * padSize * 4];

                // Chép nền màn hình dưới chân con trỏ vào patch 64x64
                for (int py = 0; py < padSize; py++)
                {
                    int sy = drawY + py;
                    if ((uint)sy >= (uint)_height) continue;
                    for (int px = 0; px < padSize; px++)
                    {
                        int sx = drawX + px;
                        if ((uint)sx >= (uint)_width) continue;
                        int sOff = (sy * dstStride) + (sx * 4);
                        int pOff = (py * padSize + px) * 4;
                        patch[pOff + 0] = _compositedBuffer[sOff + 0];
                        patch[pOff + 1] = _compositedBuffer[sOff + 1];
                        patch[pOff + 2] = _compositedBuffer[sOff + 2];
                        patch[pOff + 3] = 255;
                    }
                }

                Marshal.Copy(patch, 0, pBits, patch.Length);
                DrawIconEx(memDc, 0, 0, ci.hCursor, 0, 0, 0, IntPtr.Zero, 0x0003 /* DI_NORMAL */);
                Marshal.Copy(pBits, patch, 0, patch.Length);

                // Ghi ngược vùng 64x64 đã vẽ con trỏ về _compositedBuffer
                for (int py = 0; py < padSize; py++)
                {
                    int sy = drawY + py;
                    if ((uint)sy >= (uint)_height) continue;
                    for (int px = 0; px < padSize; px++)
                    {
                        int sx = drawX + px;
                        if ((uint)sx >= (uint)_width) continue;
                        int dOff = (sy * dstStride) + (sx * 4);
                        int pOff = (py * padSize + px) * 4;
                        _compositedBuffer[dOff + 0] = patch[pOff + 0];
                        _compositedBuffer[dOff + 1] = patch[pOff + 1];
                        _compositedBuffer[dOff + 2] = patch[pOff + 2];
                        _compositedBuffer[dOff + 3] = 255;
                    }
                }

                _lastFallbackWin32X = ci.ptScreenPos.X;
                _lastFallbackWin32Y = ci.ptScreenPos.Y;
                return true;
            }
            finally
            {
                SelectObject(memDc, old);
                DeleteObject(dib);
            }
        }
        finally
        {
            DeleteDC(memDc);
        }
    }

    private CapturedBgraFrame BuildCapturedFrame(byte[] activeBuffer, double durationMs, bool isDuplicate) =>
        new()
        {
            Buffer = activeBuffer,
            Width = _width,
            Height = _height,
            RowPitch = _width * 4,
            TimestampUs = (long)(_clock.Elapsed.TotalMilliseconds * 1000.0),
            FrameIndex = ++_frameIndex,
            CaptureDurationMs = durationMs,
            IsDuplicateIdleFrame = isDuplicate
        };

    private void ReleaseResources()
    {
        if (_stagingTexture is not null)
        {
            Marshal.ReleaseComObject(_stagingTexture);
            _stagingTexture = null;
        }

        if (_duplication is not null)
        {
            Marshal.ReleaseComObject(_duplication);
            _duplication = null;
        }

        if (_d3dContext is not null)
        {
            Marshal.ReleaseComObject(_d3dContext);
            _d3dContext = null;
        }

        if (_d3dDevice is not null)
        {
            Marshal.ReleaseComObject(_d3dDevice);
            _d3dDevice = null;
        }

        _stagingWidth = 0;
        _stagingHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseResources();
    }

    #region Direct3D 11, DXGI 1.2 & Win32 Cursor Interop

    [DllImport("dxgi.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int CreateDXGIFactory1([In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? ppFactory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int D3D11CreateDevice(
        [MarshalAs(UnmanagedType.Interface)] IDXGIAdapter1? pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        [In] uint[] pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        [MarshalAs(UnmanagedType.Interface)] out ID3D11Device? ppDevice,
        out uint pFeatureLevel,
        [MarshalAs(UnmanagedType.Interface)] out ID3D11DeviceContext? ppImmediateContext);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_POINTER_POSITION
    {
        public POINT Position;
        public int Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_POINTER_SHAPE_INFO
    {
        public uint Type;
        public uint Width;
        public uint Height;
        public uint Pitch;
        public POINT HotSpot;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public DXGI_OUTDUPL_POINTER_POSITION PointerPosition;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr pWindowHandle);
        [PreserveSig] int CreateSwapChain([MarshalAs(UnmanagedType.IUnknown)] object pDevice, IntPtr pDesc, out IntPtr ppSwapChain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr ppAdapter);
        [PreserveSig] int EnumAdapters1(uint adapter, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1? ppAdapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumOutputs(uint output, [MarshalAs(UnmanagedType.Interface)] out IDXGIOutput? ppOutput);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int GetDesc(out DXGI_OUTPUT_DESC pDesc);
    }

    [ComImport, Guid("00cddea8-939b-4b83-a340-a685226666cc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput1
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int GetDesc(out DXGI_OUTPUT_DESC pDesc);
        [PreserveSig] int GetDisplayModeList(uint enumFormat, uint flags, ref uint pNumModes, IntPtr pDesc);
        [PreserveSig] int FindClosestMatchingMode(IntPtr pModeToMatch, IntPtr pClosestMatch, [MarshalAs(UnmanagedType.IUnknown)] object? pConcernedDevice);
        [PreserveSig] int WaitForVBlank();
        [PreserveSig] int TakeOwnership([MarshalAs(UnmanagedType.IUnknown)] object pDevice, int exclusive);
        [PreserveSig] void ReleaseOwnership();
        [PreserveSig] int GetGammaControlCapabilities(IntPtr pGammaCaps);
        [PreserveSig] int SetGammaControl(IntPtr pArray);
        [PreserveSig] int GetGammaControl(IntPtr pArray);
        [PreserveSig] int SetDisplaySurface([MarshalAs(UnmanagedType.IUnknown)] object pScanoutSurface);
        [PreserveSig] int GetDisplaySurfaceData([MarshalAs(UnmanagedType.IUnknown)] object pDestination);
        [PreserveSig] int GetFrameStatistics(IntPtr pStats);
        [PreserveSig] int GetDisplayModeList1(uint enumFormat, uint flags, ref uint pNumModes, IntPtr pDesc);
        [PreserveSig] int FindClosestMatchingMode1(IntPtr pModeToMatch, IntPtr pClosestMatch, [MarshalAs(UnmanagedType.IUnknown)] object? pConcernedDevice);
        [PreserveSig] int GetDisplaySurfaceData1([MarshalAs(UnmanagedType.IUnknown)] object pDestination);
        [PreserveSig] int DuplicateOutput([MarshalAs(UnmanagedType.IUnknown)] object pDevice, [MarshalAs(UnmanagedType.Interface)] out IDXGIOutputDuplication? ppOutputDuplication);
    }

    [ComImport, Guid("191cfac3-a341-470d-b26e-a864f428319c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutputDuplication
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] void GetDesc(IntPtr pDesc);
        [PreserveSig] int AcquireNextFrame(uint timeoutInMilliseconds, out DXGI_OUTDUPL_FRAME_INFO pFrameInfo, [MarshalAs(UnmanagedType.Interface)] out IDXGIResource? ppDesktopResource);
        [PreserveSig] int GetFrameDirtyRects(uint dirtyRectsBufferSize, IntPtr pDirtyRectsBuffer, out uint pDirtyRectsBufferSizeRequired);
        [PreserveSig] int GetFrameMoveRects(uint moveRectsBufferSize, IntPtr pMoveRectBuffer, out uint pMoveRectsBufferSizeRequired);
        [PreserveSig] int GetFramePointerShape(uint pointerShapeBufferSize, IntPtr pPointerShapeBuffer, out uint pPointerShapeBufferSizeRequired, out DXGI_OUTDUPL_POINTER_SHAPE_INFO pPointerShapeInfo);
        [PreserveSig] int MapDesktopSurface(IntPtr pLockedRect);
        [PreserveSig] int UnMapDesktopSurface();
        [PreserveSig] int ReleaseFrame();
    }

    [ComImport, Guid("035f3ab4-482e-4e50-b41f-8a7f8bd8960b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIResource
    {
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int GetDevice([In] ref Guid riid, out IntPtr ppDevice);
        [PreserveSig] int GetSharedHandle(out IntPtr pSharedHandle);
        [PreserveSig] int GetUsage(out uint pUsage);
        [PreserveSig] int SetEvictionPriority(uint evictionPriority);
        [PreserveSig] int GetEvictionPriority(out uint pEvictionPriority);
    }

    [ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11Device
    {
        [PreserveSig] int CreateBuffer(IntPtr pDesc, IntPtr pInitialData, out IntPtr ppBuffer);
        [PreserveSig] int CreateTexture1D(IntPtr pDesc, IntPtr pInitialData, out IntPtr ppTexture1D);
        [PreserveSig] int CreateTexture2D(ref D3D11_TEXTURE2D_DESC pDesc, IntPtr pInitialData, [MarshalAs(UnmanagedType.Interface)] out ID3D11Texture2D? ppTexture2D);
    }

    [ComImport, Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11Texture2D
    {
        [PreserveSig] void GetDevice(out IntPtr ppDevice);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, [MarshalAs(UnmanagedType.IUnknown)] object? pData);
        [PreserveSig] void GetType(out uint pResourceDimension);
        [PreserveSig] void SetEvictionPriority(uint evictionPriority);
        [PreserveSig] uint GetEvictionPriority();
        [PreserveSig] void GetDesc(out D3D11_TEXTURE2D_DESC pDesc);
    }

    [ComImport, Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11DeviceContext
    {
        [PreserveSig] void GetDevice(out IntPtr ppDevice);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, [MarshalAs(UnmanagedType.IUnknown)] object? pData);
        [PreserveSig] void VSSetConstantBuffers(uint startSlot, uint numBuffers, IntPtr ppConstantBuffers);
        [PreserveSig] void PSSetShaderResources(uint startSlot, uint numViews, IntPtr ppShaderResourceViews);
        [PreserveSig] void PSSetShader(IntPtr pPixelShader, IntPtr ppClassInstances, uint numClassInstances);
        [PreserveSig] void PSSetSamplers(uint startSlot, uint numSamplers, IntPtr ppSamplers);
        [PreserveSig] void VSSetShader(IntPtr pVertexShader, IntPtr ppClassInstances, uint numClassInstances);
        [PreserveSig] void DrawIndexed(uint indexCount, uint startIndexLocation, int baseVertexLocation);
        [PreserveSig] void Draw(uint vertexCount, uint startVertexLocation);
        [PreserveSig] int Map([MarshalAs(UnmanagedType.Interface)] ID3D11Texture2D pResource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE pMappedResource);
        [PreserveSig] void Unmap([MarshalAs(UnmanagedType.Interface)] ID3D11Texture2D pResource, uint subresource);
        [PreserveSig] void PSSetConstantBuffers(uint startSlot, uint numBuffers, IntPtr ppConstantBuffers);
        [PreserveSig] void IASetInputLayout(IntPtr pInputLayout);
        [PreserveSig] void IASetVertexBuffers(uint startSlot, uint numBuffers, IntPtr ppVertexBuffers, IntPtr pStrides, IntPtr pOffsets);
        [PreserveSig] void IASetIndexBuffer(IntPtr pIndexBuffer, uint format, uint offset);
        [PreserveSig] void DrawIndexedInstanced(uint indexCountPerInstance, uint instanceCount, uint startIndexLocation, int baseVertexLocation, uint startInstanceLocation);
        [PreserveSig] void DrawInstanced(uint vertexCountPerInstance, uint instanceCount, uint startVertexLocation, uint startInstanceLocation);
        [PreserveSig] void GSSetConstantBuffers(uint startSlot, uint numBuffers, IntPtr ppConstantBuffers);
        [PreserveSig] void GSSetShader(IntPtr pShader, IntPtr ppClassInstances, uint numClassInstances);
        [PreserveSig] void IASetPrimitiveTopology(uint topology);
        [PreserveSig] void VSSetShaderResources(uint startSlot, uint numViews, IntPtr ppShaderResourceViews);
        [PreserveSig] void VSSetSamplers(uint startSlot, uint numSamplers, IntPtr ppSamplers);
        [PreserveSig] void Begin(IntPtr pAsync);
        [PreserveSig] void End(IntPtr pAsync);
        [PreserveSig] int GetData(IntPtr pAsync, IntPtr pData, uint dataSize, uint getDataFlags);
        [PreserveSig] void SetPredication(IntPtr pPredicate, int predicateValue);
        [PreserveSig] void GSSetShaderResources(uint startSlot, uint numViews, IntPtr ppShaderResourceViews);
        [PreserveSig] void GSSetSamplers(uint startSlot, uint numSamplers, IntPtr ppSamplers);
        [PreserveSig] void OMSetRenderTargets(uint numViews, IntPtr ppRenderTargetViews, IntPtr pDepthStencilView);
        [PreserveSig] void OMSetRenderTargetsAndUnorderedAccessViews(uint numRTVs, IntPtr ppRenderTargetViews, IntPtr pDepthStencilView, uint uavStartSlot, uint numUAVs, IntPtr ppUnorderedAccessViews, IntPtr pUAVInitialCounts);
        [PreserveSig] void OMSetBlendState(IntPtr pBlendState, IntPtr blendFactor, uint sampleMask);
        [PreserveSig] void OMSetDepthStencilState(IntPtr pDepthStencilState, uint stencilRef);
        [PreserveSig] void SOSetTargets(uint numBuffers, IntPtr ppSOTargets, IntPtr pOffsets);
        [PreserveSig] void DrawAuto();
        [PreserveSig] void DrawIndexedInstancedIndirect(IntPtr pBufferForArgs, uint alignedByteOffsetForArgs);
        [PreserveSig] void DrawInstancedIndirect(IntPtr pBufferForArgs, uint alignedByteOffsetForArgs);
        [PreserveSig] void Dispatch(uint threadGroupCountX, uint threadGroupCountY, uint threadGroupCountZ);
        [PreserveSig] void DispatchIndirect(IntPtr pBufferForArgs, uint alignedByteOffsetForArgs);
        [PreserveSig] void RSSetState(IntPtr pRasterizerState);
        [PreserveSig] void RSSetViewports(uint numViewports, IntPtr pViewports);
        [PreserveSig] void RSSetScissorRects(uint numRects, IntPtr pRects);
        [PreserveSig] void CopySubresourceRegion(IntPtr pDstResource, uint dstSubresource, uint dstX, uint dstY, uint dstZ, IntPtr pSrcResource, uint srcSubresource, IntPtr pSrcBox);
        [PreserveSig] void CopyResource([MarshalAs(UnmanagedType.Interface)] ID3D11Texture2D pDstResource, [MarshalAs(UnmanagedType.Interface)] ID3D11Texture2D pSrcResource);
    }

    #endregion
}
