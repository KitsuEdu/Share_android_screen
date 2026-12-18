using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Encoder;

/// <summary>
/// Bộ mã hóa video H.264 AVC thời gian thực sử dụng Windows Media Foundation (hỗ trợ tự động chọn
/// NVIDIA NVENC, AMD AMF Hardware MFT, Intel Quick Sync, hoặc Software H264 Fallback khi cần).
/// - Bật chế độ Low-Latency, tắt B-frames (<c>BPictureCount = 0</c>) qua <c>ICodecAPI</c>.
/// - Hỗ trợ ép phát IDR Keyframe động (<c>CODECAPI_AVEncVideoForceKeyFrame</c>).
/// - Tự động căn chỉnh kích thước macroblock (ví dụ 1340x800 hoặc pad 1344x800) và trích xuất SPS/PPS Annex-B cho Android MediaCodec.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationH264VideoEncoder : IVideoEncoder
{
    private readonly IMFActivate _activate;
    private readonly IMFTransform _mft;
    private readonly ICodecAPI? _codecApi;
    private readonly uint _inStreamId;
    private readonly uint _outStreamId;
    private readonly bool _providesOutputSamples;
    private readonly uint _suggestedOutputBufferSize;
    private readonly byte[] _nv12Workspace;
    private readonly long _frameDurationHns;

    private byte[]? _cachedSpsPps;
    private volatile bool _forceNextKeyframe = true;
    private bool _disposed;

    public string Name { get; }
    public EncoderVendor Vendor { get; }
    public bool IsHardwareAccelerated { get; }
    public int TargetWidth { get; }
    public int TargetHeight { get; }
    public int CodedWidth { get; }
    public int CodedHeight { get; }
    public int Fps { get; }
    public int BitrateBps { get; }

    private MediaFoundationH264VideoEncoder(
        IMFActivate activate,
        IMFTransform mft,
        ICodecAPI? codecApi,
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
        byte[]? initialSpsPps)
    {
        _activate = activate;
        _mft = mft;
        _codecApi = codecApi;
        Name = name;
        Vendor = vendor;
        IsHardwareAccelerated = isHardware;
        TargetWidth = targetWidth;
        TargetHeight = targetHeight;
        CodedWidth = codedWidth;
        CodedHeight = codedHeight;
        Fps = fps;
        BitrateBps = bitrateBps;
        _inStreamId = inStreamId;
        _outStreamId = outStreamId;
        _providesOutputSamples = providesOutputSamples;
        _suggestedOutputBufferSize = suggestedOutputBufferSize > 0 ? suggestedOutputBufferSize : 1024u * 1024u;
        _nv12Workspace = new byte[codedWidth * codedHeight * 3 / 2];
        _frameDurationHns = Math.Max(1L, 10_000_000L / Math.Max(1, fps));
        _cachedSpsPps = initialSpsPps;
    }

    public static MediaFoundationH264VideoEncoder Create(
        int width,
        int height,
        int fps,
        int bitrateBps,
        string? preferredEncoderId = null)
    {
        int evenWidth = Math.Max(320, width & ~1);
        int evenHeight = Math.Max(240, height & ~1);
        int clampedFps = Math.Clamp(fps, 10, 120);
        int clampedBitrate = Math.Clamp(bitrateBps, 1_000_000, 50_000_000);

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

            var candidates = new List<(IntPtr Ptr, IMFActivate Activate, string Name, bool IsHw, EncoderVendor Vendor)>();
            for (int i = 0; i < count; i++)
            {
                IntPtr pUnk = Marshal.ReadIntPtr(ppActivate, i * IntPtr.Size);
                var act = (IMFActivate)Marshal.GetObjectForIUnknown(pUnk);
                string name = GetAttributeString(act, MF_TRANSFORM_FRIENDLY_NAME_Attribute) ?? $"H264 MFT #{i}";
                string? hwUrl = GetAttributeString(act, MFT_ENUM_HARDWARE_URL_Attribute);
                bool isHw = !string.IsNullOrWhiteSpace(hwUrl);
                EncoderVendor vendor = ClassifyVendor(name, isHw);
                candidates.Add((pUnk, act, name, isHw, vendor));
            }

            IEnumerable<(IntPtr Ptr, IMFActivate Activate, string Name, bool IsHw, EncoderVendor Vendor)> ordered;
            if (!string.IsNullOrWhiteSpace(preferredEncoderId) &&
                !string.Equals(preferredEncoderId, "AUTO", StringComparison.OrdinalIgnoreCase))
            {
                ordered = candidates
                    .OrderBy(c => string.Equals(c.Name, preferredEncoderId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(c => PriorityRank(c.Vendor));
            }
            else
            {
                ordered = candidates.OrderBy(c => PriorityRank(c.Vendor));
            }

            var errors = new List<string>();
            MediaFoundationH264VideoEncoder? created = null;
            IntPtr chosenPtr = IntPtr.Zero;

            foreach (var cand in ordered)
            {
                if (TryInitializeCandidate(cand.Activate, cand.Name, cand.Vendor, cand.IsHw, evenWidth, evenHeight, clampedFps, clampedBitrate, out created, out string reason))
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
                    Marshal.Release(cand.Ptr);
                }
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
        out MediaFoundationH264VideoEncoder? encoder,
        out string errorReason)
    {
        encoder = null;
        errorReason = string.Empty;

        // Thử độ phân giải gốc trước (ví dụ 1340x800), nếu driver từ chối thì thử căn lề macroblock 16 (1344x800)
        (int CodedW, int CodedH)[] sizeAttempts =
        [
            (targetWidth, targetHeight),
            ((targetWidth + 15) & ~15, (targetHeight + 15) & ~15)
        ];

        foreach (var (codedW, codedH) in sizeAttempts.Distinct())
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
                if (mft.GetAttributes(out IMFAttributes? attrs) == 0 && attrs is not null)
                {
                    Guid kAsync = MF_TRANSFORM_ASYNC;
                    if (attrs.GetUINT32(ref kAsync, out uint isAsync) == 0 && isAsync != 0)
                    {
                        Guid kUnlock = MF_TRANSFORM_ASYNC_UNLOCK;
                        attrs.SetUINT32(ref kUnlock, 1);
                    }

                    Guid kLowLat = MF_LOW_LATENCY;
                    attrs.SetUINT32(ref kLowLat, 1);
                }

                ICodecAPI? codecApi = mft as ICodecAPI;
                ConfigureLowLatencyCodecApi(codecApi, bitrateBps);

                uint inId = 0;
                uint outId = 0;
                int hrIds = mft.GetStreamIDs(1, out inId, 1, out outId);
                if (hrIds != 0)
                {
                    inId = 0;
                    outId = 0;
                }

                MFCreateMediaType(out IMFMediaType outType);
                ConfigureMediaType(outType, MFVideoFormat_H264, (uint)codedW, (uint)codedH, (uint)fps, (uint)bitrateBps, isOutputH264: true);

                hr = mft.SetOutputType(outId, outType, 0);
                if (hr != 0)
                {
                    errorReason = $"SetOutputType {codedW}x{codedH} lỗi 0x{hr:X8}";
                    activate.ShutdownObject();
                    continue;
                }

                MFCreateMediaType(out IMFMediaType inType);
                ConfigureMediaType(inType, MFVideoFormat_NV12, (uint)codedW, (uint)codedH, (uint)fps, 0, isOutputH264: false);

                hr = mft.SetInputType(inId, inType, 0);
                if (hr != 0)
                {
                    errorReason = $"SetInputType NV12 {codedW}x{codedH} lỗi 0x{hr:X8}";
                    activate.ShutdownObject();
                    continue;
                }

                ConfigureLowLatencyCodecApi(codecApi, bitrateBps);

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

                encoder = new MediaFoundationH264VideoEncoder(
                    activate: activate,
                    mft: mft,
                    codecApi: codecApi,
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
                    initialSpsPps: normalizedSeqHeader);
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

    public byte[]? GetCachedSpsPpsAnnexB() => _cachedSpsPps;

    public void RequestKeyframe()
    {
        _forceNextKeyframe = true;
    }

    public IReadOnlyList<EncodedH264AccessUnit> EncodeBgraFrame(CapturedBgraFrame frame, ulong frameId, bool forceKeyframe = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var sw = Stopwatch.StartNew();

        BgraToNv12Converter.ConvertPreservingAspectRatio(
            srcBgra: frame.Buffer,
            srcWidth: frame.Width,
            srcHeight: frame.Height,
            srcRowPitch: frame.RowPitch,
            dstNv12: _nv12Workspace,
            targetWidth: TargetWidth,
            targetHeight: TargetHeight,
            codedWidth: CodedWidth,
            codedHeight: CodedHeight);

        if (forceKeyframe || _forceNextKeyframe)
        {
            _forceNextKeyframe = false;
            TryForceNextIdrViaCodecApi(_codecApi);
        }

        uint nv12Len = (uint)_nv12Workspace.Length;
        MFCreateMemoryBuffer(nv12Len, out IMFMediaBuffer inMediaBuffer);
        inMediaBuffer.Lock(out IntPtr pDest, out _, out _);
        Marshal.Copy(_nv12Workspace, 0, pDest, _nv12Workspace.Length);
        inMediaBuffer.Unlock();
        inMediaBuffer.SetCurrentLength(nv12Len);

        MFCreateSample(out IMFSample inSample);
        inSample.AddBuffer(inMediaBuffer);
        long sampleTimeHns = frame.TimestampUs * 10L;
        inSample.SetSampleTime(sampleTimeHns);
        inSample.SetSampleDuration(_frameDurationHns);

        var units = new List<EncodedH264AccessUnit>(2);

        int hrIn = _mft.ProcessInput(_inStreamId, inSample, 0);
        Marshal.ReleaseComObject(inSample);
        Marshal.ReleaseComObject(inMediaBuffer);

        // Nếu encoder async đang đầy 1 nhịp đầu ra, rút đầu ra trước rồi đẩy lại
        if (hrIn == unchecked((int)0xC00D36B5)) // MF_E_NOTACCEPTING
        {
            DrainAvailablePackets(units, frameId, frame.TimestampUs, sw);
        }
        else if (hrIn == 0)
        {
            DrainAvailablePackets(units, frameId, frame.TimestampUs, sw);
        }

        return units;
    }

    private void DrainAvailablePackets(List<EncodedH264AccessUnit> outputList, ulong fallbackFrameId, long fallbackPtsUs, Stopwatch encodeSw)
    {
        for (int guard = 0; guard < 16; guard++)
        {
            var outBuf = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = _outStreamId };
            if (!_providesOutputSamples)
            {
                MFCreateMemoryBuffer(_suggestedOutputBufferSize, out IMFMediaBuffer memBuf);
                MFCreateSample(out IMFSample allocSample);
                allocSample.AddBuffer(memBuf);
                outBuf.pSample = Marshal.GetIUnknownForObject(allocSample);
            }

            int hrOut = _mft.ProcessOutput(0, 1, ref outBuf, out _);
            if (outBuf.pEvents != IntPtr.Zero)
            {
                Marshal.Release(outBuf.pEvents);
            }

            if (hrOut == unchecked((int)0xC00D6D60)) // MF_E_TRANSFORM_STREAM_CHANGE
            {
                if (!_providesOutputSamples && outBuf.pSample != IntPtr.Zero)
                {
                    Marshal.Release(outBuf.pSample);
                }

                if (_mft.GetOutputAvailableType(_outStreamId, 0, out IMFMediaType newOutType) == 0)
                {
                    _mft.SetOutputType(_outStreamId, newOutType, 0);
                    byte[]? seq = TryReadSequenceHeaderFromOutputType(_mft, _outStreamId);
                    if (seq is { Length: > 0 })
                    {
                        _cachedSpsPps = seq;
                    }
                }

                continue;
            }

            if (hrOut != 0)
            {
                if (!_providesOutputSamples && outBuf.pSample != IntPtr.Zero)
                {
                    Marshal.Release(outBuf.pSample);
                }

                break; // MF_E_TRANSFORM_NEED_MORE_INPUT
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
                                byte[] packet = new byte[curLen];
                                Marshal.Copy(pBytes, packet, 0, (int)curLen);
                                contig.Unlock();

                                H264NalParser.InspectAnnexB(packet, out bool hasIdr, out byte[]? spsPps);
                                if (spsPps is { Length: > 0 })
                                {
                                    _cachedSpsPps = spsPps;
                                }

                                encodeSw.Stop();
                                outputList.Add(new EncodedH264AccessUnit
                                {
                                    Data = packet,
                                    Length = packet.Length,
                                    FrameId = fallbackFrameId,
                                    PresentationTimestampUs = ptsUs,
                                    IsKeyframe = cleanPoint || hasIdr,
                                    IsCodecConfig = false,
                                    EncodeDurationMs = encodeSw.Elapsed.TotalMilliseconds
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
                    Marshal.Release(outBuf.pSample);
                }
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

    private static void ConfigureMediaType(IMFMediaType mt, Guid subtype, uint width, uint height, uint fps, uint bitrate, bool isOutputH264)
    {
        Guid kMajor = MF_MT_MAJOR_TYPE;
        Guid vMajor = MFMediaType_Video;
        Guid kSub = MF_MT_SUBTYPE;
        Guid kInterlace = MF_MT_INTERLACE_MODE;
        Guid kSize = MF_MT_FRAME_SIZE;
        Guid kRate = MF_MT_FRAME_RATE;
        Guid kPar = MF_MT_PIXEL_ASPECT_RATIO;

        mt.SetGUID(ref kMajor, ref vMajor);
        mt.SetGUID(ref kSub, ref subtype);
        mt.SetUINT32(ref kInterlace, 2); // Progressive
        mt.SetUINT64(ref kSize, ((ulong)width << 32) | height);
        mt.SetUINT64(ref kRate, ((ulong)fps << 32) | 1UL);
        mt.SetUINT64(ref kPar, (1UL << 32) | 1UL);

        if (isOutputH264)
        {
            Guid kBitrate = MF_MT_AVG_BITRATE;
            mt.SetUINT32(ref kBitrate, bitrate);

            // Constrained Baseline / Main Low-Latency friendly profile (eAVEncH264VProfile_Main = 77 hoặc Base = 66)
            Guid kMaxKeySpacing = MF_MT_MAX_KEYFRAME_SPACING;
            mt.SetUINT32(ref kMaxKeySpacing, fps * 2); // IDR mỗi 2 giây để tự phục hồi nhanh
        }
    }

    private static void ConfigureLowLatencyCodecApi(ICodecAPI? codecApi, int bitrateBps)
    {
        if (codecApi is null)
        {
            return;
        }

        SetCodecApiBool(codecApi, CODECAPI_AVLowLatencyMode, true);
        SetCodecApiUInt32(codecApi, CODECAPI_AVEncMPVDefaultBPictureCount, 0); // Tắt B-frames để tránh trễ reorder!
        SetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonRateControlMode, 0);   // eAVEncCommonRateControlMode_CBR = 0
        SetCodecApiUInt32(codecApi, CODECAPI_AVEncCommonMeanBitRate, (uint)bitrateBps);
    }

    private static void TryForceNextIdrViaCodecApi(ICodecAPI? codecApi)
    {
        if (codecApi is null)
        {
            return;
        }

        SetCodecApiUInt32(codecApi, CODECAPI_AVEncVideoForceKeyFrame, 1);
    }

    private static void SetCodecApiBool(ICodecAPI api, Guid key, bool value)
    {
        var v = new PROPVARIANT { vt = 11 /* VT_BOOL */, shortVal = value ? (short)-1 : (short)0 };
        Guid k = key;
        api.SetValue(ref k, ref v);
    }

    private static void SetCodecApiUInt32(ICodecAPI api, Guid key, uint value)
    {
        var v = new PROPVARIANT { vt = 19 /* VT_UI4 */, uintVal = value };
        Guid k = key;
        api.SetValue(ref k, ref v);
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _mft.ProcessMessage(0x00000002 /* FLUSH */, IntPtr.Zero);
        }
        catch
        {
        }

        try
        {
            _activate.ShutdownObject();
        }
        catch
        {
        }

        try
        {
            Marshal.ReleaseComObject(_mft);
        }
        catch
        {
        }

        MFShutdown();
    }

    #region Media Foundation & ICodecAPI Interop

    private const uint MfVersion = 0x00020070;
    private const uint MftEnumFlagAll = 0x0000003F;
    private const uint MftEnumFlagSortAndFilter = 0x00000040;

    private static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private static readonly Guid MF_TRANSFORM_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    private static readonly Guid MFT_ENUM_HARDWARE_URL_Attribute = new("2fb866ac-b078-4942-ab6c-003d05cda674");
    private static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    private static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MF_MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    private static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    private static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
    private static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");

    // ICodecAPI GUIDs
    private static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("ee8c3745-f45b-42b3-a8cc-c7a396440955");
    private static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d263ee4");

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

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public short shortVal;
        [FieldOffset(8)] public uint uintVal;
        [FieldOffset(8)] public ulong ulongVal;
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
    private interface IMFMediaType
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
        [PreserveSig] int AddInputStreams(uint cStreams, [In] uint[] adwStreamIDs);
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
        [PreserveSig] int ProcessMessage(uint eMessage, IntPtr ulParam);
        [PreserveSig] int ProcessInput(uint dwInputStreamID, IMFSample pSample, uint dwFlags);
        [PreserveSig] int ProcessOutput(uint dwFlags, uint cOutputBufferCount, ref MFT_OUTPUT_DATA_BUFFER pOutputSamples, out uint pdwStatus);
    }

    #endregion
}
