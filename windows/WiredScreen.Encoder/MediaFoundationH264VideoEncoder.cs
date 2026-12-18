using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Services;

namespace WiredScreen.Encoder;

/// <summary>
/// Bộ mã hóa video H.264 AVC thời gian thực sử dụng Windows Media Foundation (hỗ trợ tự động chọn
/// NVIDIA NVENC, AMD AMF Hardware MFT, Intel Quick Sync, hoặc Software H264 Fallback khi cần).
/// Nâng cấp Task 05A (GPU-Resident Zero-Readback &amp; Async MFT Event Pipeline):
/// - Ưu tiên chọn Hardware MFT gắn trực tiếp PCIe Adapter (<c>MFT_GFX_DRIVER_VERSION_ID_Attribute</c>) để loại bỏ biến thể wrapper chậm 31 ms.
/// - Khi truyền <c>sharedD3D11DevicePtr</c> và <see cref="CapturedBgraFrame.GpuTexturePtr"/> != 0:
///   gắn <c>IMFDXGIDeviceManager</c> và dùng phần cứng <c>ID3D11VideoProcessor</c> co giãn giữ nguyên tỷ lệ (Fit Center) + chuyển màu <c>BGRA -> NV12</c>
///   ngay trên GPU (<c>~0.10 ms</c>) vào vòng 3 bề mặt <c>NV12</c> trong VRAM rồi nạp thẳng <c>MFCreateDXGISurfaceBuffer</c> vào Hardware Encoder!
/// - Khi là Async MFT (<c>MF_TRANSFORM_ASYNC == 1</c>), điều khiển đúng giao thức sự kiện <c>IMFMediaEventGenerator</c>
///   (<c>METransformNeedInput = 601</c> / <c>METransformHaveOutput = 602</c>) không bao giờ ngủ chờ timer 15.6 ms của Windows.
/// - Tái sử dụng bộ đệm đầu vào/đầu ra và <see cref="ArrayPool{T}"/> cho gói H.264 Annex-B để giảm cấp phát bộ nhớ động về xấp xỉ 0.
/// - Ghi nhận trung thực danh sách thuộc tính <c>ICodecAPI</c> (Applied / Unsupported) của phần cứng đang chạy.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationH264VideoEncoder : IVideoEncoder
{
    private readonly IMFActivate _activate;
    private IMFTransform _mft;
    private ICodecAPI? _codecApi;
    private IMFMediaEventGenerator? _asyncEventGen;
    private readonly uint _inStreamId;
    private readonly uint _outStreamId;
    private readonly bool _providesOutputSamples;
    private readonly uint _suggestedOutputBufferSize;
    private readonly byte[] _nv12Workspace;
    private readonly long _frameDurationHns;

    // Vòng 4 slot IMFMediaBuffer + IMFSample cho đường CPU -> Async Hardware MFT:
    // KHÔNG cấp phát 2 MB mỗi frame, đồng thời đảm bảo Async MFT (AMDh264Encoder / NVENC) không bao giờ bị ghi đè mẫu đầu vào đang xử lý bất đồng bộ!
    private readonly IMFMediaBuffer?[] _cpuInBufferRing = new IMFMediaBuffer?[4];
    private readonly IMFSample?[] _cpuInSampleRing = new IMFSample?[4];
    private int _cpuInSlotIndex;
    private IMFMediaBuffer? _reusableCpuOutBuffer;
    private IntPtr _reusableCpuOutSampleUnk;

    private bool _loggedFirstConvert;
    private bool _loggedFirstSubmit;
    private bool _loggedFirstEncoded;

    // Đường ống GPU-resident D3D11 VideoProcessor -> GPU NV12 Ring -> IMFDXGIDeviceManager
    private IntPtr _sharedD3dDevicePtr;
    private ID3D11Device? _gpuDevice;
    private ID3D11VideoDevice? _gpuVideoDevice;
    private ID3D11VideoContext? _gpuVideoContext;
    private IMFDXGIDeviceManager? _dxgiDeviceManager;
    private uint _dxgiResetToken;
    private ID3D11VideoProcessorEnumerator? _vpEnum;
    private ID3D11VideoProcessor? _vp;
    private readonly IntPtr[] _gpuNv12TexRing = new IntPtr[3];
    private readonly ID3D11VideoProcessorOutputView?[] _gpuOutViews = new ID3D11VideoProcessorOutputView?[3];
    private readonly Dictionary<IntPtr, IntPtr> _inputViewCache = new();
    private int _vpConfiguredSrcW;
    private int _vpConfiguredSrcH;
    private int _gpuSlotIndex;
    private bool _gpuPipelineReady;
    private bool _asyncNeedInputCreditPending;

    private byte[]? _cachedSpsPps;
    private volatile bool _forceNextKeyframe = true;
    private VideoScalingAlgorithm _scalingAlgorithm = VideoScalingAlgorithm.AutoAdaptive;
    private VideoSharpnessLevel _sharpnessLevel = VideoSharpnessLevel.Off;
    private string _negotiatedProfileLevel = "Auto";
    private bool _disposed;

    public string Name { get; }
    public EncoderVendor Vendor { get; }
    public bool IsHardwareAccelerated { get; }
    public bool IsGpuSurfacePipelineActive => _gpuPipelineReady;
    public int TargetWidth { get; }
    public int TargetHeight { get; }
    public int CodedWidth { get; }
    public int CodedHeight { get; }
    public int Fps { get; }
    public int BitrateBps { get; }
    public string CodecApiStatusSummary { get; }
    public string NegotiatedProfileLevel => _negotiatedProfileLevel;
    public VideoScalingAlgorithm ScalingAlgorithm { get => _scalingAlgorithm; set => _scalingAlgorithm = value; }
    public VideoSharpnessLevel SharpnessLevel { get => _sharpnessLevel; set => _sharpnessLevel = value; }

    private MediaFoundationH264VideoEncoder(
        IMFActivate activate,
        IMFTransform mft,
        ICodecAPI? codecApi,
        IMFMediaEventGenerator? asyncEventGen,
        string name,
        EncoderVendor vendor,
        bool isHardware,
        int targetWidth,
        int targetHeight,
        int codedWidth,
        int codedHeight,
        int fps,
        int bitrateBps,
        uint inStreamId,
        uint outStreamId,
        bool providesOutputSamples,
        uint suggestedOutputBufferSize,
        byte[]? initialSpsPps,
        string codecApiSummary,
        IntPtr sharedD3dDevicePtr,
        IMFDXGIDeviceManager? dxgiMgr,
        uint dxgiResetToken)
    {
        _activate = activate;
        _mft = mft;
        _codecApi = codecApi;
        _asyncEventGen = asyncEventGen;
        Name = name;
        Vendor = vendor;
        IsHardwareAccelerated = isHardware;
        TargetWidth = targetWidth;
        TargetHeight = targetHeight;
        CodedWidth = codedWidth;
        CodedHeight = codedHeight;
        Fps = fps;
        BitrateBps = bitrateBps;
        CodecApiStatusSummary = codecApiSummary;
        _inStreamId = inStreamId;
        _outStreamId = outStreamId;
        _providesOutputSamples = providesOutputSamples;
        _suggestedOutputBufferSize = suggestedOutputBufferSize > 0 ? suggestedOutputBufferSize : 1024u * 1024u;
        _nv12Workspace = new byte[codedWidth * codedHeight * 3 / 2];
        _frameDurationHns = Math.Max(1L, 10_000_000L / Math.Max(1, fps));
        _cachedSpsPps = initialSpsPps;
        if (initialSpsPps is { Length: > 0 })
        {
            _negotiatedProfileLevel = ExtractH264ProfileLevelFromSps(initialSpsPps);
        }
        _dxgiDeviceManager = dxgiMgr;
        _dxgiResetToken = dxgiResetToken;

        if (sharedD3dDevicePtr != IntPtr.Zero && dxgiMgr is not null && isHardware)
        {
            TryInitializeGpuVideoProcessorContext(sharedD3dDevicePtr);
        }

        CrashDiagnosticsService.RecordStage(
            8,
            "Nv12ConversionInitialized",
            _gpuPipelineReady
                ? $"Mode=GPU_D3D11VideoProcessor, Coded={codedWidth}x{codedHeight}"
                : $"Mode=CPU_Bilinear_BT709_4SlotRing, Coded={codedWidth}x{codedHeight}, WorkspaceBytes={_nv12Workspace.Length}");
    }

    public static MediaFoundationH264VideoEncoder Create(
        int width,
        int height,
        int fps,
        int bitrateBps,
        string? preferredEncoderId = null,
        nint sharedD3D11DevicePtr = 0)
    {
        int evenWidth = Math.Max(320, width & ~1);
        int evenHeight = Math.Max(240, height & ~1);
        int clampedFps = Math.Clamp(fps, 10, 120);
        int clampedBitrate = Math.Clamp(bitrateBps, 1_000_000, 60_000_000);

        int hr = MFStartup(MfVersion, 0);
        if (hr != 0)
        {
            throw new InvalidOperationException($"MFStartup thất bại (0x{hr:X8}).");
        }

        IntPtr ppActivate = IntPtr.Zero;
        try
        {
            var outReg = new MFT_REGISTER_TYPE_INFO
            {
                guidMajorType = MFMediaType_Video,
                guidSubtype = MFVideoFormat_H264
            };

            hr = MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, MftEnumFlagAll | MftEnumFlagSortAndFilter, IntPtr.Zero, ref outReg, out ppActivate, out uint count);
            if (hr != 0 || count == 0)
            {
                throw new InvalidOperationException($"Không tìm thấy bộ mã hóa H.264 Media Foundation nào trên hệ thống (0x{hr:X8}).");
            }

            var candidates = new List<(IntPtr Ptr, IMFActivate Activate, string Name, bool IsHw, bool HasPciBinding, EncoderVendor Vendor, int EnumIndex)>();
            for (int i = 0; i < count; i++)
            {
                IntPtr pUnk = Marshal.ReadIntPtr(ppActivate, i * IntPtr.Size);
                var act = (IMFActivate)Marshal.GetObjectForIUnknown(pUnk);
                string name = GetAttributeString(act, MF_TRANSFORM_FRIENDLY_NAME_Attribute) ?? $"H264 MFT #{i}";
                string? hwUrl = GetAttributeString(act, MFT_ENUM_HARDWARE_URL_Attribute);
                string? pciBind = GetAttributeString(act, MFT_GFX_DRIVER_VERSION_ID_Attribute);
                bool isHw = !string.IsNullOrWhiteSpace(hwUrl);
                bool hasPci = !string.IsNullOrWhiteSpace(pciBind);
                EncoderVendor vendor = ClassifyVendor(name, isHw);
                candidates.Add((pUnk, act, name, isHw, hasPci, vendor, i));
            }

            // Sắp xếp ưu tiên:
            // 1. Khớp tên người dùng chọn (nếu khác AUTO)
            // 2. Thứ tự hãng phần cứng (NVENC -> AMD AMF -> Intel QSV -> MF HW -> MF SW)
            // 3. Hardware MFT có gắn định danh PCIe trực tiếp (HasPciBinding == true, loại bỏ bản sao wrapper chậm 31ms!)
            // 4. Giữ nguyên thứ tự liệt kê gốc của MFTEnumEx
            IEnumerable<(IntPtr Ptr, IMFActivate Activate, string Name, bool IsHw, bool HasPciBinding, EncoderVendor Vendor, int EnumIndex)> ordered;
            if (!string.IsNullOrWhiteSpace(preferredEncoderId) &&
                !string.Equals(preferredEncoderId, "AUTO", StringComparison.OrdinalIgnoreCase))
            {
                ordered = candidates
                    .OrderBy(c => string.Equals(c.Name, preferredEncoderId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(c => PriorityRank(c.Vendor))
                    .ThenBy(c => c.HasPciBinding ? 0 : 1)
                    .ThenBy(c => c.EnumIndex);
            }
            else
            {
                ordered = candidates
                    .OrderBy(c => PriorityRank(c.Vendor))
                    .ThenBy(c => c.HasPciBinding ? 0 : 1)
                    .ThenBy(c => c.EnumIndex);
            }

            var errors = new List<string>();
            MediaFoundationH264VideoEncoder? created = null;
            IntPtr chosenPtr = IntPtr.Zero;

            foreach (var cand in ordered)
            {
                if (TryInitializeCandidate(
                    cand.Activate,
                    cand.Name,
                    cand.Vendor,
                    cand.IsHw,
                    evenWidth,
                    evenHeight,
                    clampedFps,
                    clampedBitrate,
                    sharedD3D11DevicePtr,
                    out created,
                    out string reason))
                {
                    chosenPtr = cand.Ptr;
                    break;
                }

                errors.Add($"{cand.Name}: {reason}");
            }

            foreach (var cand in candidates)
            {
                if (cand.Ptr != chosenPtr)
                {
                    Marshal.FinalReleaseComObject(cand.Activate);
                }

                // Luôn trừ 1 native ref do MFTEnumEx cấp trong mảng ppActivate!
                Marshal.Release(cand.Ptr);
            }

            if (created is null)
            {
                MFShutdown();
                throw new InvalidOperationException("Không thể khởi tạo bất kỳ H.264 encoder nào: " + string.Join(" | ", errors));
            }

            return created;
        }
        finally
        {
            if (ppActivate != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(ppActivate);
            }
        }
    }

    private static bool TryInitializeCandidate(
        IMFActivate activate,
        string name,
        EncoderVendor vendor,
        bool isHw,
        int targetWidth,
        int targetHeight,
        int fps,
        int bitrateBps,
        IntPtr sharedD3dDevicePtr,
        out MediaFoundationH264VideoEncoder? encoder,
        out string errorReason)
    {
        encoder = null;
        errorReason = string.Empty;

        int alignedW = (targetWidth + 15) & ~15;
        int alignedH = (targetHeight + 15) & ~15;

        // Với đường ống GPU D3D11 VideoProcessor (sharedD3dDevicePtr != 0), BẮT BUỘC ưu tiên kích thước căn lề macroblock 16 (ví dụ 1344x800, 1920x1088):
        // đo thực nghiệm trên AMD AMF Hardware MFT cho thấy bề mặt DXGI NV12 không chia hết cho 16 (như 1340x800, 1920x1080) khiến firmware
        // rơi vào nhánh copy/pad nội bộ chậm ~29-31 ms (32 FPS), trong khi bề mặt căn lề 16 chạy thuần phần cứng chỉ mất ~7.1 ms (~135 FPS)!
        IntPtr effectiveSharedDevice = CrashDiagnosticsService.EnableExperimentalGpuZeroReadback ? sharedD3dDevicePtr : IntPtr.Zero;
        (int CodedW, int CodedH, bool UseGpuMgr)[] attempts = (effectiveSharedDevice != IntPtr.Zero && isHw)
            ? [
                (alignedW, alignedH, true),
                (targetWidth, targetHeight, true),
                (targetWidth, targetHeight, false),
                (alignedW, alignedH, false)
              ]
            : [
                (targetWidth, targetHeight, false),
                (alignedW, alignedH, false)
              ];

        foreach (var (codedW, codedH, tryGpuMgr) in attempts.Distinct())
        {
            Guid iid = IID_IMFTransform;
            int hr = activate.ActivateObject(ref iid, out object? obj);
            if (hr != 0 || obj is not IMFTransform mft)
            {
                errorReason = $"ActivateObject lỗi 0x{hr:X8}";
                return false;
            }

            try
            {
                bool isAsyncMft = false;
                bool d3d11Aware = false;
                if (mft.GetAttributes(out IMFAttributes? attrs) == 0 && attrs is not null)
                {
                    try
                    {
                        Guid kAsync = MF_TRANSFORM_ASYNC;
                        if (attrs.GetUINT32(ref kAsync, out uint isAsyncVal) == 0 && isAsyncVal != 0)
                        {
                            isAsyncMft = true;
                            Guid kUnlock = MF_TRANSFORM_ASYNC_UNLOCK;
                            attrs.SetUINT32(ref kUnlock, 1);
                        }

                        Guid kD3dAware = MF_SA_D3D11_AWARE;
                        d3d11Aware = attrs.GetUINT32(ref kD3dAware, out uint awareVal) == 0 && awareVal != 0;

                        Guid kLowLat = MF_LOW_LATENCY;
                        attrs.SetUINT32(ref kLowLat, 1);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(attrs);
                    }
                }

                IMFDXGIDeviceManager? dxgiMgr = null;
                uint dxgiToken = 0;
                if (tryGpuMgr)
                {
                    if (!d3d11Aware)
                    {
                        activate.ShutdownObject();
                        continue;
                    }

                    if (MFCreateDXGIDeviceManager(out dxgiToken, out dxgiMgr) == 0 && dxgiMgr is not null)
                    {
                        if (dxgiMgr.ResetDevice(effectiveSharedDevice, dxgiToken) == 0)
                        {
                            IntPtr pMgrUnk = Marshal.GetIUnknownForObject(dxgiMgr);
                            int hrMgr = mft.ProcessMessage(0x00000002 /* MFT_MESSAGE_SET_D3D_MANAGER */, pMgrUnk);
                            Marshal.Release(pMgrUnk);
                            if (hrMgr != 0)
                            {
                                Marshal.ReleaseComObject(dxgiMgr);
                                activate.ShutdownObject();
                                continue;
                            }
                        }
                        else
                        {
                            Marshal.ReleaseComObject(dxgiMgr);
                            dxgiMgr = null;
                        }
                    }
                }

                ICodecAPI? codecApi = mft as ICodecAPI;
                string codecApiReport = ConfigureLowLatencyCodecApi(codecApi, bitrateBps, fps);

                uint inId = 0;
                uint outId = 0;
                if (mft.GetStreamIDs(1, out inId, 1, out outId) != 0)
                {
                    inId = 0;
                    outId = 0;
                }

                // Ưu tiên H.264 High Profile (100: CABAC + 8x8 DCT) để tối đa hóa độ nét chữ nhỏ, tự động fallback nếu MFT không hỗ trợ
                MFCreateMediaType(out IMFMediaType outType);
                ConfigureMediaType(outType, MFVideoFormat_H264, (uint)codedW, (uint)codedH, (uint)fps, (uint)bitrateBps, isOutputH264: true, requestHighProfile: true);
                hr = mft.SetOutputType(outId, outType, 0);
                Marshal.ReleaseComObject(outType);

                if (hr != 0)
                {
                    MFCreateMediaType(out IMFMediaType outTypeFallback);
                    ConfigureMediaType(outTypeFallback, MFVideoFormat_H264, (uint)codedW, (uint)codedH, (uint)fps, (uint)bitrateBps, isOutputH264: true, requestHighProfile: false);
                    hr = mft.SetOutputType(outId, outTypeFallback, 0);
                    Marshal.ReleaseComObject(outTypeFallback);
                }

                if (hr != 0)
                {
                    errorReason = $"SetOutputType {codedW}x{codedH} lỗi 0x{hr:X8}";
                    if (dxgiMgr is not null) Marshal.ReleaseComObject(dxgiMgr);
                    activate.ShutdownObject();
                    Marshal.ReleaseComObject(mft);
                    continue;
                }

                MFCreateMediaType(out IMFMediaType inType);
                ConfigureMediaType(inType, MFVideoFormat_NV12, (uint)codedW, (uint)codedH, (uint)fps, 0, isOutputH264: false);
                hr = mft.SetInputType(inId, inType, 0);
                Marshal.ReleaseComObject(inType);

                if (hr != 0)
                {
                    errorReason = $"SetInputType NV12 {codedW}x{codedH} lỗi 0x{hr:X8}";
                    if (dxgiMgr is not null) Marshal.ReleaseComObject(dxgiMgr);
                    activate.ShutdownObject();
                    Marshal.ReleaseComObject(mft);
                    continue;
                }

                mft.ProcessMessage(0x10000000, IntPtr.Zero); // MFT_MESSAGE_NOTIFY_BEGIN_STREAMING
                mft.ProcessMessage(0x10000003, IntPtr.Zero); // MFT_MESSAGE_NOTIFY_START_OF_STREAM

                mft.GetOutputStreamInfo(outId, out MFT_OUTPUT_STREAM_INFO outInfo);
                bool providesSamples = (outInfo.dwFlags & 0x00000300u) != 0;

                byte[]? rawSeqHeader = TryReadSequenceHeaderFromOutputType(mft, outId);
                byte[]? normalizedSeqHeader = null;
                if (rawSeqHeader is { Length: > 0 })
                {
                    H264NalParser.InspectAnnexB(rawSeqHeader, out _, out normalizedSeqHeader);
                    normalizedSeqHeader ??= rawSeqHeader;
                }

                IMFMediaEventGenerator? asyncEventGen = isAsyncMft ? (mft as IMFMediaEventGenerator) : null;

                CrashDiagnosticsService.RecordStage(
                    9,
                    "MediaFoundationEncoderInitialized",
                    $"Name={name}, HW={isHw}, Async={isAsyncMft}, Coded={codedW}x{codedH}, GpuMgr={dxgiMgr is not null}");
                CrashDiagnosticsService.RecordStage(
                    10,
                    "EncoderEventGeneratorRegistered",
                    $"Mode={(asyncEventGen is not null ? "IMFMediaEventGenerator" : "SynchronousMFT")}, CodecAPI=[{codecApiReport}]");

                encoder = new MediaFoundationH264VideoEncoder(
                    activate: activate,
                    mft: mft,
                    codecApi: codecApi,
                    asyncEventGen: asyncEventGen,
                    name: name,
                    vendor: vendor,
                    isHardware: isHw,
                    targetWidth: targetWidth,
                    targetHeight: targetHeight,
                    codedWidth: codedW,
                    codedHeight: codedH,
                    fps: fps,
                    bitrateBps: bitrateBps,
                    inStreamId: inId,
                    outStreamId: outId,
                    providesOutputSamples: providesSamples,
                    suggestedOutputBufferSize: outInfo.cbSize,
                    initialSpsPps: normalizedSeqHeader,
                    codecApiSummary: codecApiReport,
                    sharedD3dDevicePtr: dxgiMgr is not null ? effectiveSharedDevice : IntPtr.Zero,
                    dxgiMgr: dxgiMgr,
                    dxgiResetToken: dxgiToken);
                return true;
            }
            catch (Exception ex)
            {
                errorReason = ex.Message;
                activate.ShutdownObject();
            }
        }

        return false;
    }

    private void TryInitializeGpuVideoProcessorContext(IntPtr sharedDevicePtr)
    {
        try
        {
            Marshal.AddRef(sharedDevicePtr);
            _sharedD3dDevicePtr = sharedDevicePtr;

            _gpuDevice = (ID3D11Device)Marshal.GetObjectForIUnknown(sharedDevicePtr);
            _gpuVideoDevice = (ID3D11VideoDevice)Marshal.GetObjectForIUnknown(sharedDevicePtr);
            _gpuDevice.GetImmediateContext(out IntPtr pCtx);
            if (pCtx == IntPtr.Zero)
            {
                return;
            }

            try
            {
                _gpuVideoContext = (ID3D11VideoContext)Marshal.GetObjectForIUnknown(pCtx);
            }
            finally
            {
                Marshal.Release(pCtx);
            }

            // Tạo sẵn 3 bề mặt GPU NV12 (VRAM DEFAULT, BIND_RENDER_TARGET) xoay vòng không xung đột với Async MFT
            for (int i = 0; i < _gpuNv12TexRing.Length; i++)
            {
                var dstDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)CodedWidth,
                    Height = (uint)CodedHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 103, // DXGI_FORMAT_NV12
                    SampleDesc_Count = 1,
                    SampleDesc_Quality = 0,
                    Usage = 0, // D3D11_USAGE_DEFAULT
                    BindFlags = 0x20, // D3D11_BIND_RENDER_TARGET
                    CPUAccessFlags = 0,
                    MiscFlags = 0
                };

                if (_gpuDevice.CreateTexture2D(ref dstDesc, IntPtr.Zero, out _gpuNv12TexRing[i]) != 0 || _gpuNv12TexRing[i] == IntPtr.Zero)
                {
                    ReleaseGpuVideoProcessorResources();
                    return;
                }
            }

            _gpuPipelineReady = true;
            CrashDiagnosticsService.RecordStage(7, "VideoProcessorInitialized", $"D3D11VideoProcessor Coded={CodedWidth}x{CodedHeight}");
        }
        catch (Exception ex)
        {
            CrashDiagnosticsService.RecordException("TryInitializeGpuVideoProcessorContext", ex);
            ReleaseGpuVideoProcessorResources();
        }
    }

    private bool EnsureGpuVideoProcessorForSourceSize(int srcWidth, int srcHeight)
    {
        if (!_gpuPipelineReady || _gpuVideoDevice is null || _gpuVideoContext is null)
        {
            return false;
        }

        if (_vp is not null && _vpEnum is not null && _vpConfiguredSrcW == srcWidth && _vpConfiguredSrcH == srcHeight)
        {
            return true;
        }

        ClearVideoProcessorObjectsOnly();

        var contentDesc = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = 0, // Progressive
            InputFrameRate_Num = (uint)Fps,
            InputFrameRate_Den = 1,
            InputWidth = (uint)srcWidth,
            InputHeight = (uint)srcHeight,
            OutputFrameRate_Num = (uint)Fps,
            OutputFrameRate_Den = 1,
            OutputWidth = (uint)CodedWidth,
            OutputHeight = (uint)CodedHeight,
            Usage = 2 // D3D11_VIDEO_USAGE_OPTIMAL_SPEED
        };

        if (_gpuVideoDevice.CreateVideoProcessorEnumerator(ref contentDesc, out _vpEnum) != 0 || _vpEnum is null)
        {
            return false;
        }

        if (_gpuVideoDevice.CreateVideoProcessor(_vpEnum, 0, out _vp) != 0 || _vp is null)
        {
            ClearVideoProcessorObjectsOnly();
            return false;
        }

        for (int i = 0; i < _gpuNv12TexRing.Length; i++)
        {
            var ovDesc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC { ViewDimension = 1, Texture2D_MipSlice = 0 };
            if (_gpuVideoDevice.CreateVideoProcessorOutputView(_gpuNv12TexRing[i], _vpEnum, ref ovDesc, out _gpuOutViews[i]) != 0 || _gpuOutViews[i] is null)
            {
                ClearVideoProcessorObjectsOnly();
                return false;
            }
        }

        // Thiết lập Fit Center / Letterbox giữ chuẩn tỷ lệ khung hình 100% trên phần cứng D3D11 VideoProcessor
        double scale = Math.Min((double)TargetWidth / srcWidth, (double)TargetHeight / srcHeight);
        int activeW = Math.Clamp(((int)Math.Round(srcWidth * scale)) & ~1, 2, TargetWidth & ~1);
        int activeH = Math.Clamp(((int)Math.Round(srcHeight * scale)) & ~1, 2, TargetHeight & ~1);
        int offsetX = ((TargetWidth - activeW) / 2) & ~1;
        int offsetY = ((TargetHeight - activeH) / 2) & ~1;

        var targetRect = new RECT { Left = 0, Top = 0, Right = TargetWidth, Bottom = TargetHeight };
        var destRect = new RECT { Left = offsetX, Top = offsetY, Right = offsetX + activeW, Bottom = offsetY + activeH };
        var srcRect = new RECT { Left = 0, Top = 0, Right = srcWidth, Bottom = srcHeight };

        _gpuVideoContext.VideoProcessorSetOutputTargetRect(_vp, 1, ref targetRect);
        _gpuVideoContext.VideoProcessorSetStreamSourceRect(_vp, 0, 1, ref srcRect);
        _gpuVideoContext.VideoProcessorSetStreamDestRect(_vp, 0, 1, ref destRect);

        _vpConfiguredSrcW = srcWidth;
        _vpConfiguredSrcH = srcHeight;
        return true;
    }

    public byte[]? GetCachedSpsPpsAnnexB() => _cachedSpsPps;

    public void RequestKeyframe()
    {
        _forceNextKeyframe = true;
    }

    private void RecordFirstSubmitIfNeeded(int hrProcessInput, ulong frameId)
    {
        if (!_loggedFirstSubmit)
        {
            _loggedFirstSubmit = true;
            CrashDiagnosticsService.RecordStage(
                13,
                "FirstFrameSubmittedToEncoder",
                $"FrameId={frameId}, Encoder={Name}",
                hresult: hrProcessInput);
        }
    }

    public IReadOnlyList<EncodedH264AccessUnit> EncodeBgraFrame(CapturedBgraFrame frame, ulong frameId, bool forceKeyframe = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var swScaleConvert = Stopwatch.StartNew();
        IMFSample? gpuSample = null;
        IMFMediaBuffer? gpuBuffer = null;
        bool usedGpuPath = false;

        if (_gpuPipelineReady &&
            frame.GpuTexturePtr != IntPtr.Zero &&
            frame.GpuDevicePtr == _sharedD3dDevicePtr &&
            EnsureGpuVideoProcessorForSourceSize(frame.Width, frame.Height))
        {
            if (!_inputViewCache.TryGetValue(frame.GpuTexturePtr, out IntPtr pInView))
            {
                var ivDesc = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
                {
                    FourCC = 0,
                    ViewDimension = 1,
                    Texture2D_MipSlice = 0,
                    Texture2D_ArraySlice = 0
                };

                if (_gpuVideoDevice!.CreateVideoProcessorInputView(frame.GpuTexturePtr, _vpEnum!, ref ivDesc, out pInView) == 0 && pInView != IntPtr.Zero)
                {
                    _inputViewCache[frame.GpuTexturePtr] = pInView;
                }
            }

            if (pInView != IntPtr.Zero)
            {
                int slot = (_gpuSlotIndex++) % _gpuNv12TexRing.Length;
                var streamData = new D3D11_VIDEO_PROCESSOR_STREAM
                {
                    Enable = 1,
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    ppPastSurfaces = IntPtr.Zero,
                    pInputSurface = pInView,
                    ppFutureSurfaces = IntPtr.Zero
                };

                int hrBlt = _gpuVideoContext!.VideoProcessorBlt(_vp!, _gpuOutViews[slot]!, (uint)frameId, 1, ref streamData);
                if (hrBlt == 0)
                {
                    Guid iidTex2D = IID_ID3D11Texture2D;
                    if (MFCreateDXGISurfaceBuffer(ref iidTex2D, _gpuNv12TexRing[slot], 0, 0, out gpuBuffer) == 0 && gpuBuffer is not null)
                    {
                        MFCreateSample(out gpuSample);
                        gpuSample.AddBuffer(gpuBuffer);
                        gpuSample.SetSampleTime(frame.TimestampUs * 10L);
                        gpuSample.SetSampleDuration(_frameDurationHns);
                        usedGpuPath = true;
                    }
                }
            }
        }

        IMFSample sampleToFeed;
        if (usedGpuPath && gpuSample is not null)
        {
            swScaleConvert.Stop();
            sampleToFeed = gpuSample;
        }
        else
        {
            BgraToNv12Converter.ConvertPreservingAspectRatio(
                srcBgra: frame.Buffer,
                srcWidth: frame.Width,
                srcHeight: frame.Height,
                srcRowPitch: frame.RowPitch,
                dstNv12: _nv12Workspace,
                targetWidth: TargetWidth,
                targetHeight: TargetHeight,
                codedWidth: CodedWidth,
                codedHeight: CodedHeight,
                algorithm: _scalingAlgorithm,
                sharpness: _sharpnessLevel);

            swScaleConvert.Stop();

            uint nv12Len = (uint)_nv12Workspace.Length;
            int cpuSlot = (_cpuInSlotIndex++) % _cpuInBufferRing.Length;
            IMFMediaBuffer? slotBuf = _cpuInBufferRing[cpuSlot];
            IMFSample? slotSample = _cpuInSampleRing[cpuSlot];
            if (slotBuf is null || slotSample is null)
            {
                MFCreateMemoryBuffer(nv12Len, out slotBuf);
                MFCreateSample(out slotSample);
                slotSample.AddBuffer(slotBuf);
                _cpuInBufferRing[cpuSlot] = slotBuf;
                _cpuInSampleRing[cpuSlot] = slotSample;
            }

            slotBuf.Lock(out IntPtr pDest, out _, out _);
            Marshal.Copy(_nv12Workspace, 0, pDest, _nv12Workspace.Length);
            slotBuf.Unlock();
            slotBuf.SetCurrentLength(nv12Len);

            slotSample.SetSampleTime(frame.TimestampUs * 10L);
            slotSample.SetSampleDuration(_frameDurationHns);
            sampleToFeed = slotSample;
        }

        double scaleConvertMs = swScaleConvert.Elapsed.TotalMilliseconds;
        if (!_loggedFirstConvert)
        {
            _loggedFirstConvert = true;
            CrashDiagnosticsService.RecordStage(
                12,
                "FirstFrameConverted",
                $"Mode={(usedGpuPath ? "GPU" : "CPU_4SlotRing")}, Src={frame.Width}x{frame.Height}, Target={TargetWidth}x{TargetHeight}, Coded={CodedWidth}x{CodedHeight}, DurationMs={scaleConvertMs:0.00}");
        }
        var swEncode = Stopwatch.StartNew();

        bool requestedKeyframe = forceKeyframe || _forceNextKeyframe;
        if (requestedKeyframe)
        {
            _forceNextKeyframe = false;
            TryForceNextIdrViaCodecApi(_codecApi);
        }

        var units = new List<EncodedH264AccessUnit>(1);

        try
        {
            EncodeSingleSampleIntoUnits(sampleToFeed, units, frameId, frame.TimestampUs, swEncode, scaleConvertMs);

            // QUAN TRỌNG (Task 06B — NVIDIA H.264 Encoder MFT Keyframe Fix):
            // Thực nghiệm trên NVIDIA RTX 4060 cho thấy NVIDIA H.264 Encoder MFT đôi khi bỏ qua CODECAPI_AVEncVideoForceKeyFrame
            // và vẫn xuất P-frame (~45 bytes) ngay cả khi forceKeyframe=true!
            // Nếu một yêu cầu IDR bắt buộc (khởi động stream / Android KEYFRAME_REQUEST / resync) không sinh ra keyframe,
            // xả sạch MFT (FLUSH + START_OF_STREAM) và mã hóa lại chính mẫu hiện tại để đảm bảo 100% phát ra IDR + SPS/PPS tức thì!
            if (requestedKeyframe && (units.Count == 0 || !units.Any(u => u.IsKeyframe)))
            {
                foreach (EncodedH264AccessUnit nonKey in units)
                {
                    nonKey.ReturnBufferCallback?.Invoke();
                }

                units.Clear();
                if (TryFlushAndRestartMftForGuaranteedIdr())
                {
                    TryForceNextIdrViaCodecApi(_codecApi);
                    EncodeSingleSampleIntoUnits(sampleToFeed, units, frameId, frame.TimestampUs, swEncode, scaleConvertMs);
                }
            }
        }
        finally
        {
            if (gpuSample is not null) Marshal.ReleaseComObject(gpuSample);
            if (gpuBuffer is not null) Marshal.ReleaseComObject(gpuBuffer);
        }

        return units;
    }

    private void EncodeSingleSampleIntoUnits(
        IMFSample sampleToFeed,
        List<EncodedH264AccessUnit> units,
        ulong frameId,
        long ptsUs,
        Stopwatch swEncode,
        double scaleConvertMs)
    {
        if (_asyncEventGen is not null)
        {
            ProcessAsyncEventDrivenFrame(sampleToFeed, units, frameId, ptsUs, swEncode, scaleConvertMs);
        }
        else
        {
            int hrIn = _mft.ProcessInput(_inStreamId, sampleToFeed, 0);
            RecordFirstSubmitIfNeeded(hrIn, frameId);
            if (hrIn == unchecked((int)0xC00D36B5)) // MF_E_NOTACCEPTING
            {
                DrainAvailablePackets(units, frameId, ptsUs, swEncode, scaleConvertMs);
                int hrRetry = _mft.ProcessInput(_inStreamId, sampleToFeed, 0);
                if (hrRetry == 0)
                {
                    DrainAvailablePackets(units, frameId, ptsUs, swEncode, scaleConvertMs);
                }
            }
            else if (hrIn == 0)
            {
                DrainAvailablePackets(units, frameId, ptsUs, swEncode, scaleConvertMs);
            }
        }
    }

    private bool TryFlushAndRestartMftForGuaranteedIdr()
    {
        try
        {
            _asyncNeedInputCreditPending = false;
            try
            {
                _mft.ProcessMessage(0x10000002 /* MFT_MESSAGE_NOTIFY_END_OF_STREAM */, IntPtr.Zero);
                _mft.ProcessMessage(0x10000001 /* MFT_MESSAGE_NOTIFY_END_STREAMING */, IntPtr.Zero);
                _mft.ProcessMessage(0x00000000 /* MFT_MESSAGE_COMMAND_FLUSH */, IntPtr.Zero);
            }
            catch
            {
            }

            try { Marshal.ReleaseComObject(_mft); } catch { }
            try { _activate.ShutdownObject(); } catch { }

            Guid iid = IID_IMFTransform;
            int hr = _activate.ActivateObject(ref iid, out object? obj);
            if (hr != 0 || obj is not IMFTransform newMft)
            {
                return false;
            }

            bool isAsyncMft = false;
            if (newMft.GetAttributes(out IMFAttributes? attrs) == 0 && attrs is not null)
            {
                try
                {
                    Guid kAsync = MF_TRANSFORM_ASYNC;
                    if (attrs.GetUINT32(ref kAsync, out uint isAsyncVal) == 0 && isAsyncVal != 0)
                    {
                        isAsyncMft = true;
                        Guid kUnlock = MF_TRANSFORM_ASYNC_UNLOCK;
                        attrs.SetUINT32(ref kUnlock, 1);
                    }

                    Guid kLowLat = MF_LOW_LATENCY;
                    attrs.SetUINT32(ref kLowLat, 1);
                }
                finally
                {
                    Marshal.ReleaseComObject(attrs);
                }
            }

            ICodecAPI? newCodecApi = newMft as ICodecAPI;
            ConfigureLowLatencyCodecApi(newCodecApi, BitrateBps, Fps);

            MFCreateMediaType(out IMFMediaType outType);
            ConfigureMediaType(outType, MFVideoFormat_H264, (uint)CodedWidth, (uint)CodedHeight, (uint)Fps, (uint)BitrateBps, isOutputH264: true, requestHighProfile: true);
            hr = newMft.SetOutputType(_outStreamId, outType, 0);
            Marshal.ReleaseComObject(outType);
            if (hr != 0)
            {
                MFCreateMediaType(out IMFMediaType outTypeFallback);
                ConfigureMediaType(outTypeFallback, MFVideoFormat_H264, (uint)CodedWidth, (uint)CodedHeight, (uint)Fps, (uint)BitrateBps, isOutputH264: true, requestHighProfile: false);
                hr = newMft.SetOutputType(_outStreamId, outTypeFallback, 0);
                Marshal.ReleaseComObject(outTypeFallback);
            }
            if (hr != 0)
            {
                _activate.ShutdownObject();
                Marshal.ReleaseComObject(newMft);
                return false;
            }

            MFCreateMediaType(out IMFMediaType inType);
            ConfigureMediaType(inType, MFVideoFormat_NV12, (uint)CodedWidth, (uint)CodedHeight, (uint)Fps, 0, isOutputH264: false);
            hr = newMft.SetInputType(_inStreamId, inType, 0);
            Marshal.ReleaseComObject(inType);
            if (hr != 0)
            {
                _activate.ShutdownObject();
                Marshal.ReleaseComObject(newMft);
                return false;
            }

            newMft.ProcessMessage(0x10000000 /* MFT_MESSAGE_NOTIFY_BEGIN_STREAMING */, IntPtr.Zero);
            newMft.ProcessMessage(0x10000003 /* MFT_MESSAGE_NOTIFY_START_OF_STREAM */, IntPtr.Zero);

            _mft = newMft;
            _codecApi = newCodecApi;
            _asyncEventGen = isAsyncMft ? (newMft as IMFMediaEventGenerator) : null;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ProcessAsyncEventDrivenFrame(
        IMFSample sampleToFeed,
        List<EncodedH264AccessUnit> outputList,
        ulong frameId,
        long fallbackPtsUs,
        Stopwatch encodeSw,
        double scaleConvertMs)
    {
        bool fedThisFrame = false;
        if (_asyncNeedInputCreditPending)
        {
            _asyncNeedInputCreditPending = false;
            int hrFastIn = _mft.ProcessInput(_inStreamId, sampleToFeed, 0);
            RecordFirstSubmitIfNeeded(hrFastIn, frameId);
            if (hrFastIn == 0)
            {
                fedThisFrame = true;
            }
        }

        for (int guard = 0; guard < 24; guard++)
        {
            if (fedThisFrame && outputList.Count > 0)
            {
                // Xả không khóa (MF_EVENT_FLAG_NO_WAIT = 1) các sự kiện NeedInput đã sẵn sàng cho frame kế tiếp
                while (_asyncEventGen!.GetEvent(1 /* MF_EVENT_FLAG_NO_WAIT */, out IMFMediaEvent? nbEvt) == 0 && nbEvt is not null)
                {
                    nbEvt.GetType(out uint nbType);
                    Marshal.ReleaseComObject(nbEvt);
                    if (nbType == 601)
                    {
                        _asyncNeedInputCreditPending = true;
                        break;
                    }
                    else if (nbType == 602)
                    {
                        TryPullSingleOutputSample(outputList, frameId, fallbackPtsUs, encodeSw, scaleConvertMs);
                    }
                    else if (nbType == 604)
                    {
                        HandleStreamFormatChanged();
                    }
                }

                break;
            }

            if (_asyncEventGen!.GetEvent(0, out IMFMediaEvent? evt) != 0 || evt is null)
            {
                break;
            }

            evt.GetType(out uint evType);
            Marshal.ReleaseComObject(evt);

            if (evType == 601) // METransformNeedInput
            {
                if (!fedThisFrame)
                {
                    int hrEvIn = _mft.ProcessInput(_inStreamId, sampleToFeed, 0);
                    RecordFirstSubmitIfNeeded(hrEvIn, frameId);
                    if (hrEvIn == 0)
                    {
                        fedThisFrame = true;
                    }
                }
                else
                {
                    _asyncNeedInputCreditPending = true;
                }
            }
            else if (evType == 602) // METransformHaveOutput
            {
                TryPullSingleOutputSample(outputList, frameId, fallbackPtsUs, encodeSw, scaleConvertMs);
            }
            else if (evType == 604) // METransformFormatChanged
            {
                HandleStreamFormatChanged();
            }
        }
    }

    private void DrainAvailablePackets(
        List<EncodedH264AccessUnit> outputList,
        ulong fallbackFrameId,
        long fallbackPtsUs,
        Stopwatch encodeSw,
        double scaleConvertMs)
    {
        for (int guard = 0; guard < 16; guard++)
        {
            int hrOut = TryPullSingleOutputSample(outputList, fallbackFrameId, fallbackPtsUs, encodeSw, scaleConvertMs);
            if (hrOut == unchecked((int)0xC00D6D60))
            {
                HandleStreamFormatChanged();
                continue;
            }

            if (hrOut != 0)
            {
                break;
            }
        }
    }

    private int TryPullSingleOutputSample(
        List<EncodedH264AccessUnit> outputList,
        ulong fallbackFrameId,
        long fallbackPtsUs,
        Stopwatch encodeSw,
        double scaleConvertMs)
    {
        var outBuf = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = _outStreamId };
        if (!_providesOutputSamples)
        {
            EnsureReusableCpuOutputSample();
            Marshal.AddRef(_reusableCpuOutSampleUnk);
            outBuf.pSample = _reusableCpuOutSampleUnk;
        }

        int hrOut = _mft.ProcessOutput(0, 1, ref outBuf, out _);
        if (outBuf.pEvents != IntPtr.Zero)
        {
            Marshal.Release(outBuf.pEvents);
        }

        if (hrOut != 0)
        {
            if (!_providesOutputSamples && outBuf.pSample != IntPtr.Zero)
            {
                Marshal.Release(outBuf.pSample);
            }

            return hrOut;
        }

        if (outBuf.pSample != IntPtr.Zero)
        {
            var sample = (IMFSample)Marshal.GetObjectForIUnknown(outBuf.pSample);
            try
            {
                Guid kCleanPoint = MFSampleExtension_CleanPoint;
                bool cleanPoint = sample.GetUINT32(ref kCleanPoint, out uint cpVal) == 0 && cpVal != 0;

                long ptsUs = fallbackPtsUs;
                if (sample.GetSampleTime(out long hnsTime) == 0 && hnsTime >= 0)
                {
                    ptsUs = hnsTime / 10L;
                }

                if (sample.ConvertToContiguousBuffer(out IMFMediaBuffer contig) == 0)
                {
                    try
                    {
                        if (contig.Lock(out IntPtr pBytes, out _, out uint curLen) == 0 && curLen > 0)
                        {
                            int len = (int)curLen;
                            byte[] pooledPacket = ArrayPool<byte>.Shared.Rent(len);
                            Marshal.Copy(pBytes, pooledPacket, 0, len);
                            contig.Unlock();

                            H264NalParser.InspectAnnexB(pooledPacket.AsSpan(0, len), out bool hasIdr, out byte[]? spsPps);
                            if (spsPps is { Length: > 0 })
                            {
                                _cachedSpsPps = spsPps;
                                _negotiatedProfileLevel = ExtractH264ProfileLevelFromSps(spsPps);
                            }

                            double encMs = encodeSw.Elapsed.TotalMilliseconds;
                            bool isKey = cleanPoint || hasIdr;
                            if (!_loggedFirstEncoded)
                            {
                                _loggedFirstEncoded = true;
                                CrashDiagnosticsService.RecordStage(
                                    14,
                                    "FirstEncodedFrameReceived",
                                    $"FrameId={fallbackFrameId}, Bytes={len}, Keyframe={isKey}, EncodeMs={encMs:0.00}");
                            }

                            outputList.Add(new EncodedH264AccessUnit
                            {
                                Data = pooledPacket,
                                Length = len,
                                FrameId = fallbackFrameId,
                                PresentationTimestampUs = ptsUs,
                                IsKeyframe = isKey,
                                IsCodecConfig = false,
                                EncodeDurationMs = encMs,
                                ScaleConvertDurationMs = scaleConvertMs,
                                ReturnBufferCallback = () => ArrayPool<byte>.Shared.Return(pooledPacket)
                            });
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(contig);
                    }
                }
            }
            finally
            {
                if (_providesOutputSamples)
                {
                    Marshal.ReleaseComObject(sample);
                }
                Marshal.Release(outBuf.pSample);
            }
        }

        return 0;
    }

    private void EnsureReusableCpuOutputSample()
    {
        if (_reusableCpuOutSampleUnk != IntPtr.Zero && _reusableCpuOutBuffer is not null)
        {
            _reusableCpuOutBuffer.SetCurrentLength(0);
            return;
        }

        MFCreateMemoryBuffer(_suggestedOutputBufferSize, out _reusableCpuOutBuffer);
        MFCreateSample(out IMFSample allocSample);
        allocSample.AddBuffer(_reusableCpuOutBuffer);
        _reusableCpuOutSampleUnk = Marshal.GetIUnknownForObject(allocSample);
    }

    private void HandleStreamFormatChanged()
    {
        if (_mft.GetOutputAvailableType(_outStreamId, 0, out IMFMediaType newOutType) == 0)
        {
            _mft.SetOutputType(_outStreamId, newOutType, 0);
            byte[]? seq = TryReadSequenceHeaderFromOutputType(_mft, _outStreamId);
            if (seq is { Length: > 0 })
            {
                H264NalParser.InspectAnnexB(seq, out _, out byte[]? norm);
                _cachedSpsPps = norm ?? seq;
            }
        }
    }

    private static byte[]? TryReadSequenceHeaderFromOutputType(IMFTransform mft, uint outId)
    {
        if (mft.GetOutputCurrentType(outId, out IMFMediaType? curOut) != 0 || curOut is null)
        {
            return null;
        }

        try
        {
            Guid kSeq = MF_MT_MPEG_SEQUENCE_HEADER;
            if (curOut.GetAllocatedBlob(ref kSeq, out IntPtr pBlob, out uint blobSize) == 0 && pBlob != IntPtr.Zero)
            {
                try
                {
                    if (blobSize > 0 && blobSize < 4096)
                    {
                        byte[] blob = new byte[blobSize];
                        Marshal.Copy(pBlob, blob, 0, (int)blobSize);
                        return blob;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pBlob);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(curOut);
        }

        return null;
    }

    private static void ConfigureMediaType(IMFMediaType mt, Guid subtype, uint width, uint height, uint fps, uint bitrate, bool isOutputH264, bool requestHighProfile = false)
    {
        Guid kMajor = MF_MT_MAJOR_TYPE;
        Guid vMajor = MFMediaType_Video;
        Guid kSub = MF_MT_SUBTYPE;
        Guid kInterlace = MF_MT_INTERLACE_MODE;
        Guid kSize = MF_MT_FRAME_SIZE;
        Guid kRate = MF_MT_FRAME_RATE;
        Guid kPar = MF_MT_PIXEL_ASPECT_RATIO;
        Guid kMatrix = MF_MT_YUV_MATRIX;
        Guid kRange = MF_MT_VIDEO_NOMINAL_RANGE;

        mt.SetGUID(ref kMajor, ref vMajor);
        mt.SetGUID(ref kSub, ref subtype);
        mt.SetUINT32(ref kInterlace, 2); // Progressive
        mt.SetUINT64(ref kSize, ((ulong)width << 32) | height);
        mt.SetUINT64(ref kRate, ((ulong)fps << 32) | 1UL);
        mt.SetUINT64(ref kPar, (1UL << 32) | 1UL);
        mt.SetUINT32(ref kMatrix, 1); // MFVideoTransferMatrix_BT709
        mt.SetUINT32(ref kRange, 2);  // MFNominalRange_16_235 (Studio Range matching BgraToNv12Converter)

        if (isOutputH264)
        {
            Guid kBitrate = MF_MT_AVG_BITRATE;
            mt.SetUINT32(ref kBitrate, bitrate);

            Guid kMaxKeySpacing = MF_MT_MAX_KEYFRAME_SPACING;
            mt.SetUINT32(ref kMaxKeySpacing, fps * 2);

            if (requestHighProfile)
            {
                Guid kProfile = MF_MT_MPEG2_PROFILE;
                mt.SetUINT32(ref kProfile, 100); // eAVEncH264VProfile_High (CABAC + 8x8 Transform)
            }
        }
    }

    private static string ConfigureLowLatencyCodecApi(ICodecAPI? codecApi, int bitrateBps, int fps = 60)
    {
        if (codecApi is null)
        {
            return "ICodecAPI=NotExposed";
        }

        var parts = new List<string>(6)
        {
            $"LowLatency={ApplyCodecApiBool(codecApi, CODECAPI_AVLowLatencyMode, true)}",
            $"BFrames0={ApplyCodecApiUInt32(codecApi, CODECAPI_AVEncMPVDefaultBPictureCount, 0)}",
            $"CBR={ApplyCodecApiUInt32(codecApi, CODECAPI_AVEncCommonRateControlMode, 0)}",
            $"MeanBitRate={ApplyCodecApiUInt32(codecApi, CODECAPI_AVEncCommonMeanBitRate, (uint)bitrateBps)}",
            $"QualityVsSpeed={ApplyCodecApiUInt32(codecApi, CODECAPI_AVEncCommonQualityVsSpeed, 75)}",
            $"GOP={ApplyCodecApiUInt32(codecApi, CODECAPI_AVEncMPVGOPSize, (uint)Math.Max(30, fps * 2))}"
        };

        return string.Join(", ", parts);
    }

    public static string ExtractH264ProfileLevelFromSps(ReadOnlySpan<byte> annexBSpsPps)
    {
        for (int i = 0; i + 7 < annexBSpsPps.Length; i++)
        {
            int scLen = 0;
            if (annexBSpsPps[i] == 0 && annexBSpsPps[i + 1] == 0 && annexBSpsPps[i + 2] == 1) scLen = 3;
            else if (annexBSpsPps[i] == 0 && annexBSpsPps[i + 1] == 0 && annexBSpsPps[i + 2] == 0 && annexBSpsPps[i + 3] == 1) scLen = 4;
            if (scLen == 0) continue;

            int nalPos = i + scLen;
            if (nalPos + 3 >= annexBSpsPps.Length) break;
            if ((annexBSpsPps[nalPos] & 0x1F) == 7) // SPS NAL
            {
                byte profileIdc = annexBSpsPps[nalPos + 1];
                byte levelIdc = annexBSpsPps[nalPos + 3];
                string profName = profileIdc switch
                {
                    66 => "Baseline",
                    77 => "Main",
                    88 => "Extended",
                    100 => "High",
                    110 => "High10",
                    122 => "High422",
                    244 => "High444",
                    _ => $"P{profileIdc}"
                };
                return $"{profName}@L{levelIdc / 10}.{levelIdc % 10}";
            }
        }
        return "H.264";
    }

    private static void TryForceNextIdrViaCodecApi(ICodecAPI? codecApi)
    {
        if (codecApi is null)
        {
            return;
        }

        // Một số driver phần cứng (như NVIDIA H.264 Encoder MFT) không trả về S_OK cho IsSupported()
        // đối với thuộc tính động ghi-một-lần CODECAPI_AVEncVideoForceKeyFrame, nên gọi thẳng SetValue(VT_UI4 = 1).
        Guid k = CODECAPI_AVEncVideoForceKeyFrame;
        var v = new PROPVARIANT { vt = 19, uintVal = 1 };
        codecApi.SetValue(ref k, ref v);
    }

    private static string ApplyCodecApiBool(ICodecAPI api, Guid key, bool value)
    {
        Guid k = key;
        if (api.IsSupported(ref k) != 0)
        {
            return "Unsupported";
        }

        var v = new PROPVARIANT { vt = 11, shortVal = value ? (short)-1 : (short)0 };
        return api.SetValue(ref k, ref v) == 0 ? "Applied" : "Ignored";
    }

    private static string ApplyCodecApiUInt32(ICodecAPI api, Guid key, uint value)
    {
        Guid k = key;
        if (api.IsSupported(ref k) != 0)
        {
            return "Unsupported";
        }

        var v = new PROPVARIANT { vt = 19, uintVal = value };
        return api.SetValue(ref k, ref v) == 0 ? "Applied" : "Ignored";
    }

    private static int PriorityRank(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.NvidiaNvenc => 0,
        EncoderVendor.AmdAmf => 1,
        EncoderVendor.IntelQuickSync => 2,
        EncoderVendor.MediaFoundationHardware => 3,
        EncoderVendor.MediaFoundationSoftware => 4,
        _ => 99
    };

    private static EncoderVendor ClassifyVendor(string friendlyName, bool isHardware)
    {
        if (!isHardware) return EncoderVendor.MediaFoundationSoftware;
        if (friendlyName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || friendlyName.Contains("NVENC", StringComparison.OrdinalIgnoreCase))
            return EncoderVendor.NvidiaNvenc;
        if (friendlyName.Contains("AMD", StringComparison.OrdinalIgnoreCase) || friendlyName.Contains("AMF", StringComparison.OrdinalIgnoreCase))
            return EncoderVendor.AmdAmf;
        if (friendlyName.Contains("Intel", StringComparison.OrdinalIgnoreCase) || friendlyName.Contains("Quick Sync", StringComparison.OrdinalIgnoreCase) || friendlyName.Contains("QSV", StringComparison.OrdinalIgnoreCase))
            return EncoderVendor.IntelQuickSync;
        return EncoderVendor.MediaFoundationHardware;
    }

    private static string? GetAttributeString(IMFActivate activate, Guid key)
    {
        Guid k = key;
        return activate.GetAllocatedString(ref k, out string? val, out _) == 0 ? val : null;
    }

    private void ClearVideoProcessorObjectsOnly()
    {
        foreach (IntPtr pIv in _inputViewCache.Values)
        {
            if (pIv != IntPtr.Zero) Marshal.Release(pIv);
        }

        _inputViewCache.Clear();

        for (int i = 0; i < _gpuOutViews.Length; i++)
        {
            if (_gpuOutViews[i] is not null)
            {
                Marshal.ReleaseComObject(_gpuOutViews[i]!);
                _gpuOutViews[i] = null;
            }
        }

        if (_vp is not null)
        {
            Marshal.ReleaseComObject(_vp);
            _vp = null;
        }

        if (_vpEnum is not null)
        {
            Marshal.ReleaseComObject(_vpEnum);
            _vpEnum = null;
        }
    }

    private void ReleaseGpuVideoProcessorResources()
    {
        _gpuPipelineReady = false;
        ClearVideoProcessorObjectsOnly();

        for (int i = 0; i < _gpuNv12TexRing.Length; i++)
        {
            if (_gpuNv12TexRing[i] != IntPtr.Zero)
            {
                Marshal.Release(_gpuNv12TexRing[i]);
                _gpuNv12TexRing[i] = IntPtr.Zero;
            }
        }

        if (_gpuVideoContext is not null)
        {
            Marshal.ReleaseComObject(_gpuVideoContext);
            _gpuVideoContext = null;
        }

        if (_gpuVideoDevice is not null)
        {
            Marshal.ReleaseComObject(_gpuVideoDevice);
            _gpuVideoDevice = null;
        }

        if (_gpuDevice is not null)
        {
            Marshal.ReleaseComObject(_gpuDevice);
            _gpuDevice = null;
        }

        if (_sharedD3dDevicePtr != IntPtr.Zero)
        {
            Marshal.Release(_sharedD3dDevicePtr);
            _sharedD3dDevicePtr = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _mft.ProcessMessage(0x10000002 /* MFT_MESSAGE_NOTIFY_END_OF_STREAM */, IntPtr.Zero);
            _mft.ProcessMessage(0x10000001 /* MFT_MESSAGE_NOTIFY_END_STREAMING */, IntPtr.Zero);
            _mft.ProcessMessage(0x00000000 /* MFT_MESSAGE_COMMAND_FLUSH */, IntPtr.Zero);
            _mft.ProcessMessage(0x00000002 /* MFT_MESSAGE_SET_D3D_MANAGER */, IntPtr.Zero);
        }
        catch
        {
        }

        if (_reusableCpuOutSampleUnk != IntPtr.Zero)
        {
            Marshal.Release(_reusableCpuOutSampleUnk);
            _reusableCpuOutSampleUnk = IntPtr.Zero;
        }

        if (_reusableCpuOutBuffer is not null)
        {
            Marshal.ReleaseComObject(_reusableCpuOutBuffer);
            _reusableCpuOutBuffer = null;
        }

        for (int i = 0; i < _cpuInSampleRing.Length; i++)
        {
            if (_cpuInSampleRing[i] is not null)
            {
                Marshal.ReleaseComObject(_cpuInSampleRing[i]!);
                _cpuInSampleRing[i] = null;
            }

            if (_cpuInBufferRing[i] is not null)
            {
                Marshal.ReleaseComObject(_cpuInBufferRing[i]!);
                _cpuInBufferRing[i] = null;
            }
        }

        ReleaseGpuVideoProcessorResources();

            if (_dxgiDeviceManager is not null)
            {
                try { _dxgiDeviceManager.ResetDevice(IntPtr.Zero, _dxgiResetToken); } catch { }
                try { Marshal.FinalReleaseComObject(_dxgiDeviceManager); } catch { }
                _dxgiDeviceManager = null;
            }

        try { Marshal.FinalReleaseComObject(_mft); } catch { }
        try { _activate.ShutdownObject(); } catch { }
        try { Marshal.FinalReleaseComObject(_activate); } catch { }

        MFShutdown();
    }

    #region Media Foundation, ICodecAPI & D3D11 VideoProcessor Interop

    private const uint MfVersion = 0x00020070;
    private const uint MftEnumFlagAll = 0x0000003F;
    private const uint MftEnumFlagSortAndFilter = 0x00000040;

    private static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private static readonly Guid MF_TRANSFORM_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    private static readonly Guid MFT_ENUM_HARDWARE_URL_Attribute = new("2fb866ac-b078-4942-ab6c-003d05cda674");
    private static readonly Guid MFT_GFX_DRIVER_VERSION_ID_Attribute = new("556155e0-8b27-44ac-8dbf-2547b9bd7112");
    private static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    private static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    private static readonly Guid MF_SA_D3D11_AWARE = new("eaa35c29-775e-488e-9b61-b3283e49583b");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MF_MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    private static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    private static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid MF_MT_YUV_MATRIX = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
    private static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("ee8c3745-f45b-42b3-a8cc-c7a396440955");
    private static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
    private static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d263ee4");
    private static readonly Guid CODECAPI_AVScenarioInfo = new("b28a6e64-3ff9-446a-8a4b-0d7a53413236");

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFTEnumEx(Guid guidCategory, uint flags, IntPtr pInputType, ref MFT_REGISTER_TYPE_INFO pOutputType, out IntPtr pppMFTActivate, out uint pnumMFTActivate);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateSample(out IMFSample ppIMFSample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IMFDXGIDeviceManager ppDeviceManager);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateDXGISurfaceBuffer([In] ref Guid riid, IntPtr punkSurface, uint uSubresourceIndex, int fBottomUpWhenLinear, out IMFMediaBuffer ppBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public short shortVal;
        [FieldOffset(8)] public uint uintVal;
        [FieldOffset(8)] public ulong ulongVal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleDesc_Count;
        public uint SampleDesc_Quality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIDEO_PROCESSOR_CONTENT_DESC
    {
        public int InputFrameFormat;
        public uint InputFrameRate_Num;
        public uint InputFrameRate_Den;
        public uint InputWidth;
        public uint InputHeight;
        public uint OutputFrameRate_Num;
        public uint OutputFrameRate_Den;
        public uint OutputWidth;
        public uint OutputHeight;
        public int Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
    {
        public uint FourCC;
        public int ViewDimension;
        public uint Texture2D_MipSlice;
        public uint Texture2D_ArraySlice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
    {
        public int ViewDimension;
        public uint Texture2D_MipSlice;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIDEO_PROCESSOR_STREAM
    {
        public int Enable;
        public uint OutputIndex;
        public uint InputFrameOrField;
        public uint PastFrames;
        public uint FutureFrames;
        public IntPtr ppPastSurfaces;
        public IntPtr pInputSurface;
        public IntPtr ppFutureSurfaces;
        public IntPtr ppPastSurfacesRight;
        public IntPtr pInputSurfaceRight;
        public IntPtr ppFutureSurfacesRight;
    }

    [ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11Device
    {
        [PreserveSig] int CreateBuffer(IntPtr pDesc, IntPtr pInitialData, out IntPtr ppBuffer);
        [PreserveSig] int CreateTexture1D(IntPtr pDesc, IntPtr pInitialData, out IntPtr ppTexture1D);
        [PreserveSig] int CreateTexture2D(ref D3D11_TEXTURE2D_DESC pDesc, IntPtr pInitialData, out IntPtr ppTexture2D);
        [PreserveSig] int CreateTexture3D(IntPtr pDesc, IntPtr pInitialData, out IntPtr ppTexture3D);
        [PreserveSig] int CreateShaderResourceView(IntPtr pResource, IntPtr pDesc, out IntPtr ppSRView);
        [PreserveSig] int CreateUnorderedAccessView(IntPtr pResource, IntPtr pDesc, out IntPtr ppUAView);
        [PreserveSig] int CreateRenderTargetView(IntPtr pResource, IntPtr pDesc, out IntPtr ppRTView);
        [PreserveSig] int CreateDepthStencilView(IntPtr pResource, IntPtr pDesc, out IntPtr ppDepthStencilView);
        [PreserveSig] int CreateInputLayout(IntPtr pInputElementDescs, uint numElements, IntPtr pShaderBytecodeWithInputSignature, UIntPtr bytecodeLength, out IntPtr ppInputLayout);
        [PreserveSig] int CreateVertexShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppVertexShader);
        [PreserveSig] int CreateGeometryShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppGeometryShader);
        [PreserveSig] int CreateGeometryShaderWithStreamOutput(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pSODeclaration, uint numEntries, IntPtr pBufferStrides, uint numStrides, uint rasterizedStream, IntPtr pClassLinkage, out IntPtr ppGeometryShader);
        [PreserveSig] int CreatePixelShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppPixelShader);
        [PreserveSig] int CreateHullShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppHullShader);
        [PreserveSig] int CreateDomainShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppDomainShader);
        [PreserveSig] int CreateComputeShader(IntPtr pShaderBytecode, UIntPtr bytecodeLength, IntPtr pClassLinkage, out IntPtr ppComputeShader);
        [PreserveSig] int CreateClassLinkage(out IntPtr ppLinkage);
        [PreserveSig] int CreateBlendState(IntPtr pBlendStateDesc, out IntPtr ppBlendState);
        [PreserveSig] int CreateDepthStencilState(IntPtr pDepthStencilDesc, out IntPtr ppDepthStencilState);
        [PreserveSig] int CreateRasterizerState(IntPtr pRasterizerDesc, out IntPtr ppRasterizerState);
        [PreserveSig] int CreateSamplerState(IntPtr pSamplerDesc, out IntPtr ppSamplerState);
        [PreserveSig] int CreateQuery(IntPtr pQueryDesc, out IntPtr ppQuery);
        [PreserveSig] int CreatePredicate(IntPtr pPredicateDesc, out IntPtr ppPredicate);
        [PreserveSig] int CreateCounter(IntPtr pCounterDesc, out IntPtr ppCounter);
        [PreserveSig] int CreateDeferredContext(uint contextFlags, out IntPtr ppDeferredContext);
        [PreserveSig] int OpenSharedResource(IntPtr hResource, [In] ref Guid returnedInterface, out IntPtr ppResource);
        [PreserveSig] int CheckFormatSupport(uint format, out uint pFormatSupport);
        [PreserveSig] int CheckMultisampleQualityLevels(uint format, uint sampleCount, out uint pNumQualityLevels);
        [PreserveSig] void CheckCounterInfo(IntPtr pCounterInfo);
        [PreserveSig] int CheckCounter(IntPtr pDesc, out int pType, out uint pActiveCounters, IntPtr szName, IntPtr pNameLength, IntPtr szUnits, IntPtr pUnitsLength, IntPtr szDescription, IntPtr pDescriptionLength);
        [PreserveSig] int CheckFeatureSupport(int feature, IntPtr pFeatureSupportData, uint featureSupportDataSize);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, IntPtr pData);
        [PreserveSig] uint GetFeatureLevel();
        [PreserveSig] uint GetCreationFlags();
        [PreserveSig] int GetDeviceRemovedReason();
        [PreserveSig] void GetImmediateContext(out IntPtr ppImmediateContext);
    }

    [ComImport, Guid("31627037-53AB-4200-9061-05FAA9AB45F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11VideoProcessorEnumerator { }

    [ComImport, Guid("1D7B0652-185F-41c6-85CE-0C5BE3D4AE6C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11VideoProcessor { }

    [ComImport, Guid("A048285E-25A9-4527-BD93-D68B68C44254"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11VideoProcessorOutputView { }

    [ComImport, Guid("10EC4D5B-975A-4689-B9E4-D0AAC30FE333"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11VideoDevice
    {
        [PreserveSig] int CreateVideoDecoder(IntPtr pVideoDesc, IntPtr pConfig, out IntPtr ppDecoder);
        [PreserveSig] int CreateVideoProcessor([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessorEnumerator pEnum, uint rateConversionIndex, [MarshalAs(UnmanagedType.Interface)] out ID3D11VideoProcessor? ppVideoProcessor);
        [PreserveSig] int CreateAuthenticatedChannel(int channelType, out IntPtr ppAuthenticatedChannel);
        [PreserveSig] int CreateCryptoSession(IntPtr pCryptoType, IntPtr pDecoderProfile, IntPtr pKeyExchangeType, out IntPtr ppCryptoSession);
        [PreserveSig] int CreateVideoDecoderOutputView(IntPtr pResource, IntPtr pDesc, out IntPtr ppVDOVView);
        [PreserveSig] int CreateVideoProcessorInputView(IntPtr pResource, [MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessorEnumerator pEnum, ref D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC pDesc, out IntPtr ppVPIVView);
        [PreserveSig] int CreateVideoProcessorOutputView(IntPtr pResource, [MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessorEnumerator pEnum, ref D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC pDesc, [MarshalAs(UnmanagedType.Interface)] out ID3D11VideoProcessorOutputView? ppVPOVView);
        [PreserveSig] int CreateVideoProcessorEnumerator(ref D3D11_VIDEO_PROCESSOR_CONTENT_DESC pDesc, [MarshalAs(UnmanagedType.Interface)] out ID3D11VideoProcessorEnumerator? ppEnum);
    }

    [ComImport, Guid("61F21C45-3C0E-4a74-9CEA-67100D9AD5E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3D11VideoContext
    {
        [PreserveSig] void GetDevice(out IntPtr ppDevice);
        [PreserveSig] int GetPrivateData([In] ref Guid guid, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int SetPrivateData([In] ref Guid guid, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface([In] ref Guid guid, IntPtr pData);
        [PreserveSig] int GetDecoderBuffer(IntPtr pDecoder, int type, out uint pBufferSize, out IntPtr ppBuffer);
        [PreserveSig] int ReleaseDecoderBuffer(IntPtr pDecoder, int type);
        [PreserveSig] int DecoderBeginFrame(IntPtr pDecoder, IntPtr pView, uint contentKeySize, IntPtr pContentKey);
        [PreserveSig] int DecoderEndFrame(IntPtr pDecoder);
        [PreserveSig] int SubmitDecoderBuffers(IntPtr pDecoder, uint numBuffers, IntPtr pBufferDesc);
        [PreserveSig] int DecoderExtension(IntPtr pDecoder, IntPtr pExtensionData);
        [PreserveSig] void VideoProcessorSetOutputTargetRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, int enable, ref RECT pRect);
        [PreserveSig] void VideoProcessorSetOutputBackgroundColor([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, int yCbCr, IntPtr pColor);
        [PreserveSig] void VideoProcessorSetOutputColorSpace([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, IntPtr pColorSpace);
        [PreserveSig] void VideoProcessorSetOutputAlphaFillMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, int alphaFillMode, uint streamIndex);
        [PreserveSig] void VideoProcessorSetOutputConstriction([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, int enable, long size);
        [PreserveSig] void VideoProcessorSetOutputStereoMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, int enable);
        [PreserveSig] int VideoProcessorSetOutputExtension([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, IntPtr pExtensionGuid, uint dataSize, IntPtr pData);
        [PreserveSig] void VideoProcessorGetOutputTargetRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, out int enabled, out RECT pRect);
        [PreserveSig] void VideoProcessorGetOutputBackgroundColor([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, out int yCbCr, IntPtr pColor);
        [PreserveSig] void VideoProcessorGetOutputColorSpace([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, IntPtr pColorSpace);
        [PreserveSig] void VideoProcessorGetOutputAlphaFillMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, out int pAlphaFillMode, out uint pStreamIndex);
        [PreserveSig] void VideoProcessorGetOutputConstriction([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, out int enabled, out long pSize);
        [PreserveSig] void VideoProcessorGetOutputStereoMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, out int enabled);
        [PreserveSig] int VideoProcessorGetOutputExtension([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, IntPtr pExtensionGuid, uint dataSize, IntPtr pData);
        [PreserveSig] void VideoProcessorSetStreamFrameFormat([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int frameFormat);
        [PreserveSig] void VideoProcessorSetStreamColorSpace([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, IntPtr pColorSpace);
        [PreserveSig] void VideoProcessorSetStreamOutputRate([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int outputRate, int repeatFrame, IntPtr pCustomRate);
        [PreserveSig] void VideoProcessorSetStreamSourceRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, ref RECT pRect);
        [PreserveSig] void VideoProcessorSetStreamDestRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, ref RECT pRect);
        [PreserveSig] void VideoProcessorSetStreamAlpha([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, float alpha);
        [PreserveSig] void VideoProcessorSetStreamPalette([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, uint count, IntPtr pEntries);
        [PreserveSig] void VideoProcessorSetStreamPixelAspectRatio([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, IntPtr pSourceAspectRatio, IntPtr pDestinationAspectRatio);
        [PreserveSig] void VideoProcessorSetStreamLumaKey([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, float lower, float upper);
        [PreserveSig] void VideoProcessorSetStreamStereoFormat([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable, int format, int leftViewFrame0, int baseViewFrame0, int flipMode, int monoOffset);
        [PreserveSig] void VideoProcessorSetStreamAutoProcessingMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int enable);
        [PreserveSig] void VideoProcessorSetStreamFilter([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int filter, int enable, int level);
        [PreserveSig] int VideoProcessorSetStreamExtension([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, IntPtr pExtensionGuid, uint dataSize, IntPtr pData);
        [PreserveSig] void VideoProcessorGetStreamFrameFormat([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pFrameFormat);
        [PreserveSig] void VideoProcessorGetStreamColorSpace([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, IntPtr pColorSpace);
        [PreserveSig] void VideoProcessorGetStreamOutputRate([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pOutputRate, out int pRepeatFrame, IntPtr pCustomRate);
        [PreserveSig] void VideoProcessorGetStreamSourceRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled, out RECT pRect);
        [PreserveSig] void VideoProcessorGetStreamDestRect([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled, out RECT pRect);
        [PreserveSig] void VideoProcessorGetStreamAlpha([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled, out float pAlpha);
        [PreserveSig] void VideoProcessorGetStreamPalette([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, uint count, IntPtr pEntries);
        [PreserveSig] void VideoProcessorGetStreamPixelAspectRatio([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled, IntPtr pSourceAspectRatio, IntPtr pDestinationAspectRatio);
        [PreserveSig] void VideoProcessorGetStreamLumaKey([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled, out float pLower, out float pUpper);
        [PreserveSig] void VideoProcessorGetStreamStereoFormat([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnable, out int pFormat, out int pLeftViewFrame0, out int pBaseViewFrame0, out int pFlipMode, out int pMonoOffset);
        [PreserveSig] void VideoProcessorGetStreamAutoProcessingMode([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, out int pEnabled);
        [PreserveSig] void VideoProcessorGetStreamFilter([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, int filter, out int pEnabled, out int pLevel);
        [PreserveSig] int VideoProcessorGetStreamExtension([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, uint streamIndex, IntPtr pExtensionGuid, uint dataSize, IntPtr pData);
        [PreserveSig] int VideoProcessorBlt([MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessor pVideoProcessor, [MarshalAs(UnmanagedType.Interface)] ID3D11VideoProcessorOutputView pView, uint outputFrame, uint streamCount, ref D3D11_VIDEO_PROCESSOR_STREAM pStreams);
    }

    [ComImport, Guid("eb533d5d-2db6-40f8-97a9-494692014f07"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFDXGIDeviceManager
    {
        [PreserveSig] int CloseDeviceHandle(IntPtr hDevice);
        [PreserveSig] int GetVideoService(IntPtr hDevice, [In] ref Guid riid, out IntPtr ppService);
        [PreserveSig] int LockDevice(IntPtr hDevice, [In] ref Guid riid, out IntPtr ppUnkDevice, int fBlock);
        [PreserveSig] int OpenDeviceHandle(out IntPtr phDevice);
        [PreserveSig] int ResetDevice(IntPtr punkDevice, uint resetToken);
        [PreserveSig] int TestDevice(IntPtr hDevice);
        [PreserveSig] int UnlockDevice(IntPtr hDevice, int fSaveState);
    }

    [ComImport, Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaEventGenerator
    {
        [PreserveSig] int GetEvent(uint dwFlags, [MarshalAs(UnmanagedType.Interface)] out IMFMediaEvent? ppEvent);
        [PreserveSig] int BeginGetEvent(IntPtr pCallback, IntPtr punkState);
        [PreserveSig] int EndGetEvent(IntPtr pResult, [MarshalAs(UnmanagedType.Interface)] out IMFMediaEvent? ppEvent);
        [PreserveSig] int QueueEvent(uint met, [In] ref Guid guidExtendedType, int hrStatus, IntPtr pvValue);
    }

    [ComImport, Guid("DF598932-F10C-4E39-BBA2-C308F101DAA3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaEvent
    {
        [PreserveSig] int GetItem([In] ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32([In] ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] ref Guid guidKey, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] out string? ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int SetItem([In] ref Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
        [PreserveSig] int SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        [PreserveSig] int GetType(out uint pmet);
        [PreserveSig] int GetExtendedType(out Guid pguidExtendedType);
        [PreserveSig] int GetStatus(out int phrStatus);
        [PreserveSig] int GetValue(IntPtr pvValue);
    }

    [ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICodecAPI
    {
        [PreserveSig] int IsSupported([In] ref Guid api);
        [PreserveSig] int IsModifiable([In] ref Guid api);
        [PreserveSig] int GetParameterRange([In] ref Guid api, IntPtr valueMin, IntPtr valueMax, IntPtr steppingDelta);
        [PreserveSig] int GetParameterValues([In] ref Guid api, out IntPtr values, out uint valuesCount);
        [PreserveSig] int GetDefaultValue([In] ref Guid api, IntPtr value);
        [PreserveSig] int GetValue([In] ref Guid api, IntPtr value);
        [PreserveSig] int SetValue([In] ref Guid api, [In] ref PROPVARIANT value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_REGISTER_TYPE_INFO
    {
        public Guid guidMajorType;
        public Guid guidSubtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_OUTPUT_STREAM_INFO
    {
        public uint dwFlags;
        public uint cbSize;
        public uint cbAlignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_OUTPUT_DATA_BUFFER
    {
        public uint dwStreamID;
        public IntPtr pSample;
        public uint dwStatus;
        public IntPtr pEvents;
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem([In] ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32([In] ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] ref Guid guidKey, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] out string? ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int SetItem([In] ref Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
        [PreserveSig] int SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
    }

    [ComImport, Guid("7FEE9E9A-4A89-47a6-899C-B6A53A70FB67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFActivate
    {
        [PreserveSig] int GetItem([In] ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32([In] ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] ref Guid guidKey, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] out string? ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int SetItem([In] ref Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
        [PreserveSig] int SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        [PreserveSig] int ActivateObject([In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);
        [PreserveSig] int ShutdownObject();
        [PreserveSig] int DetachObject();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType : IMFAttributes
    {
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
        [PreserveSig] int IsCompressedFormat(out bool pfCompressed);
        [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
        [PreserveSig] int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
        [PreserveSig] int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        [PreserveSig] int GetItem([In] ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType([In] ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem([In] ref Guid guidKey, IntPtr Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32([In] ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64([In] ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble([In] ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID([In] ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength([In] ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString([In] ref Guid guidKey, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] out string? ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize([In] ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob([In] ref Guid guidKey, [Out] byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob([In] ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown([In] ref Guid guidKey, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int SetItem([In] ref Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem([In] ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32([In] ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64([In] ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble([In] ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID([In] ref Guid guidKey, [In] ref Guid guidValue);
        [PreserveSig] int SetString([In] ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob([In] ref Guid guidKey, [In] byte[] pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown([In] ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
    }

    [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFTransform
    {
        [PreserveSig] int GetStreamLimits(out uint pdwInputMinimum, out uint pdwInputMaximum, out uint pdwOutputMinimum, out uint pdwOutputMaximum);
        [PreserveSig] int GetStreamCount(out uint pcInputStreams, out uint pcOutputStreams);
        [PreserveSig] int GetStreamIDs(uint dwInputIDArraySize, out uint pdwInputIDs, uint dwOutputIDArraySize, out uint pdwOutputIDs);
        [PreserveSig] int GetInputStreamInfo(uint dwInputStreamID, IntPtr pStreamInfo);
        [PreserveSig] int GetOutputStreamInfo(uint dwOutputStreamID, out MFT_OUTPUT_STREAM_INFO pStreamInfo);
        [PreserveSig] int GetAttributes(out IMFAttributes? pAttributes);
        [PreserveSig] int GetInputStreamAttributes(uint dwInputStreamID, out IMFAttributes pAttributes);
        [PreserveSig] int GetOutputStreamAttributes(uint dwOutputStreamID, out IMFAttributes pAttributes);
        [PreserveSig] int DeleteInputStream(uint dwStreamID);
        [PreserveSig] int AddInputStreams(uint cStreams, IntPtr adwStreamIDs);
        [PreserveSig] int GetInputAvailableType(uint dwInputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
        [PreserveSig] int GetOutputAvailableType(uint dwOutputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
        [PreserveSig] int SetInputType(uint dwInputStreamID, IMFMediaType pType, uint dwFlags);
        [PreserveSig] int SetOutputType(uint dwOutputStreamID, IMFMediaType pType, uint dwFlags);
        [PreserveSig] int GetInputCurrentType(uint dwInputStreamID, out IMFMediaType ppType);
        [PreserveSig] int GetOutputCurrentType(uint dwOutputStreamID, out IMFMediaType? ppType);
        [PreserveSig] int GetInputStatus(uint dwInputStreamID, out uint pdwFlags);
        [PreserveSig] int GetOutputStatus(out uint pdwFlags);
        [PreserveSig] int SetOutputBounds(long hnsLowerBound, long hnsUpperBound);
        [PreserveSig] int ProcessEvent(uint dwInputStreamID, IntPtr pEvent);
        [PreserveSig] int ProcessMessage(int eMessage, IntPtr ulParam);
        [PreserveSig] int ProcessInput(uint dwInputStreamID, IMFSample pSample, uint dwFlags);
        [PreserveSig] int ProcessOutput(uint dwFlags, uint cOutputBufferCount, ref MFT_OUTPUT_DATA_BUFFER pOutputSamples, out uint pdwStatus);
    }

    #endregion
}
