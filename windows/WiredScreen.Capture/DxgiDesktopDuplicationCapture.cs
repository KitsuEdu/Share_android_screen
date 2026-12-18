using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;

namespace WiredScreen.Capture;

/// <summary>
/// Thu nhận khung hình màn hình vật lý hoặc màn hình ảo IddCx bằng Direct3D 11 + DXGI Desktop Duplication API (<c>IDXGIOutput1::DuplicateOutput</c>).
/// - Xử lý chính xác <c>DXGI_ERROR_WAIT_TIMEOUT</c> (màn hình tĩnh -> không sinh frame trùng lặp, không ngốn CPU).
/// - Tự động phục hồi khi gặp <c>DXGI_ERROR_ACCESS_LOST</c> (đổi độ phân giải / chuyển desktop).
/// - Xử lý đúng <c>RowPitch</c> khi copy từ Staging Texture sang bộ đệm BGRA tái sử dụng.
/// - Giải phóng sạch toàn bộ COM / Direct3D11 resources khi dừng stream.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DxgiDesktopDuplicationCapture : IScreenCapture
{
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);

    private readonly uint _adapterIndex;
    private readonly uint _outputIndex;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private byte[] _buffer = Array.Empty<byte>();

    private int _width;
    private int _height;
    private ulong _frameIndex;
    private bool _hasCapturedAtLeastOneFrame;
    private bool _disposed;

    public string EngineName => "Direct3D 11 + DXGI Desktop Duplication";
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
        IDXGIOutput1? output1 = null;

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

            _width = Math.Max(64, outDesc.DesktopCoordinates.Right - outDesc.DesktopCoordinates.Left);
            _height = Math.Max(64, outDesc.DesktopCoordinates.Bottom - outDesc.DesktopCoordinates.Top);

            // D3D_DRIVER_TYPE_UNKNOWN = 0 (bắt buộc khi truyền pAdapter cụ thể), D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20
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

            output1 = (IDXGIOutput1)output;
            hr = output1.DuplicateOutput(_d3dDevice, out _duplication);
            if (hr != 0 || _duplication is null)
            {
                throw new InvalidOperationException($"DuplicateOutput thất bại (0x{hr:X8}). Kiểm tra xem màn hình có đang ở giao diện UAC/LockScreen hoặc vượt giới hạn phiên DXGI không.");
            }

            EnsureStagingTexture((uint)_width, (uint)_height);
        }
        finally
        {
            if (output is not null) Marshal.ReleaseComObject(output);
            if (adapter is not null) Marshal.ReleaseComObject(adapter);
            Marshal.ReleaseComObject(factory);
        }
    }

    private void EnsureStagingTexture(uint width, uint height)
    {
        if (_stagingTexture is not null && _width == (int)width && _height == (int)height && _buffer.Length == (int)(width * height * 4))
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
            Width = width,
            Height = height,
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
            throw new InvalidOperationException($"Không thể tạo D3D11 Staging Texture {width}x{height} (0x{hr:X8}).");
        }

        _width = (int)width;
        _height = (int)height;
        _buffer = new byte[_width * _height * 4];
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
        int hr = _duplication!.AcquireNextFrame((uint)Math.Max(1, timeoutMs), out DXGI_OUTDUPL_FRAME_INFO frameInfo, out IDXGIResource? desktopResource);

        if (hr == DXGI_ERROR_WAIT_TIMEOUT)
        {
            // Màn hình không có thay đổi mới -> trả về false để pipeline nghỉ, không đốt CPU/USB vô ích.
            // Riêng khung đầu tiên nếu vừa gắn vào mà màn hình đang tĩnh, vẫn trả về bản lưu nếu đã có.
            if (_hasCapturedAtLeastOneFrame && _frameIndex == 0)
            {
                frame = BuildCapturedFrame(sw.Elapsed.TotalMilliseconds, isDuplicate: true);
                return true;
            }

            return false;
        }

        if (hr == DXGI_ERROR_ACCESS_LOST || hr == DXGI_ERROR_INVALID_CALL)
        {
            InitializeDuplication();
            return false;
        }

        if (hr != 0 || desktopResource is null)
        {
            return false;
        }

        bool acquired = true;
        try
        {
            // Ngay cả khi AcquireNextFrame trả S_OK nhưng chỉ có sự kiện chuột ẩn/LastPresentTime == 0 ở một số nhịp, kiểm tra an toàn
            if (frameInfo.LastPresentTime == 0 && _hasCapturedAtLeastOneFrame && frameInfo.TotalMetadataBufferSize == 0)
            {
                return false;
            }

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
                int dstStride = _width * 4;
                int srcPitch = (int)mapped.RowPitch;
                byte* srcBase = (byte*)mapped.pData;

                fixed (byte* dstBase = _buffer)
                {
                    if (srcPitch == dstStride)
                    {
                        Buffer.MemoryCopy(srcBase, dstBase, _buffer.Length, _buffer.Length);
                    }
                    else
                    {
                        for (int y = 0; y < _height; y++)
                        {
                            Buffer.MemoryCopy(srcBase + (y * srcPitch), dstBase + (y * dstStride), dstStride, dstStride);
                        }
                    }
                }
            }
            finally
            {
                _d3dContext.Unmap(_stagingTexture!, 0);
            }

            _hasCapturedAtLeastOneFrame = true;
            sw.Stop();
            frame = BuildCapturedFrame(sw.Elapsed.TotalMilliseconds, isDuplicate: false);
            return true;
        }
        finally
        {
            if (desktopResource is not null)
            {
                Marshal.ReleaseComObject(desktopResource);
            }

            if (acquired)
            {
                _duplication?.ReleaseFrame();
            }
        }
    }

    private CapturedBgraFrame BuildCapturedFrame(double durationMs, bool isDuplicate) =>
        new()
        {
            Buffer = _buffer,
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

    #region Direct3D 11 & DXGI 1.2 Interop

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
        // IDXGIObject (4)
        [PreserveSig] int SetPrivateData([In] ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid name, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int GetPrivateData([In] ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent([In] ref Guid riid, out IntPtr ppParent);
        // IDXGIOutput (15)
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
        // IDXGIOutput1 (4)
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
        [PreserveSig] int GetFramePointerShape(uint pointerShapeBufferSize, IntPtr pPointerShapeBuffer, out uint pPointerShapeBufferSizeRequired, IntPtr pPointerShapeInfo);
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
        // ID3D11DeviceChild (4)
        [PreserveSig] void GetDevice(out IntPtr ppDevice);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, [MarshalAs(UnmanagedType.IUnknown)] object? pData);
        // ID3D11Resource (3)
        [PreserveSig] void GetType(out uint pResourceDimension);
        [PreserveSig] void SetEvictionPriority(uint evictionPriority);
        [PreserveSig] uint GetEvictionPriority();
        // ID3D11Texture2D (1)
        [PreserveSig] void GetDesc(out D3D11_TEXTURE2D_DESC pDesc);
    }

    [ComImport, Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11DeviceContext
    {
        // ID3D11DeviceChild (4)
        [PreserveSig] void GetDevice(out IntPtr ppDevice);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, [MarshalAs(UnmanagedType.IUnknown)] object? pData);
        // ID3D11DeviceContext methods up to Map/Unmap/CopyResource:
        // Index 7..13 (7 methods) -> Map is slot 14, Unmap is slot 15! Let's match exact D3D11DeviceContext vtable!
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
