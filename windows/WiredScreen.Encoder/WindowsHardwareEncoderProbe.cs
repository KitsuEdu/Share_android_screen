using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Encoder;

/// <summary>
/// Tự động phát hiện GPU (DXGI), kiểm tra runtime NVIDIA NVENC / AMD AMF / Intel QSV một cách an toàn
/// (không load cứng DLL gây crash chéo hãng) và thực hiện smoke test mã hóa frame tổng hợp qua Media Foundation.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsHardwareEncoderProbe : IVideoEncoderProbe
{
    public Task<HardwareDiagnosticsReport> ProbeSystemAsync(int testWidth = 1340, int testHeight = 800, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ProbeInternal((uint)testWidth, (uint)testHeight, cancellationToken), cancellationToken);
    }

    private static HardwareDiagnosticsReport ProbeInternal(uint testWidth, uint testHeight, CancellationToken ct)
    {
        string osDesc = RuntimeInformation.OSDescription;
        (string cpuName, int cores, int threads, double totalRamGb, string wmiDriverVer) = QuerySystemBasics();
        List<GpuAdapterInfo> gpus = EnumerateDxgiAdapters(wmiDriverVer);

        (bool amfPresent, string amfVer) = TryProbeAmdAmfRuntime();
        bool nvencPresent = TryProbeNvidiaNvencRuntime();

        List<EncoderProbeItem> encoders = ProbeMediaFoundationH264Encoders(testWidth, testHeight, ct);

        // Thứ tự ưu tiên kiến trúc:
        // 1. NVIDIA NVENC (nếu có và encode thực tế thành công)
        // 2. AMD AMF Hardware MFT (nếu encode thực tế thành công)
        // 3. Intel Quick Sync Hardware MFT (nếu encode thực tế thành công)
        // 4. Media Foundation Hardware MFT khác (encode thành công)
        // 5. Media Foundation Software Fallback
        EncoderProbeItem? recommended = encoders
            .Where(e => e.CanEncodeTargetFrame)
            .OrderBy(e => GetPriorityRank(e.Vendor))
            .ThenBy(e => e.AverageFrameEncodeMs)
            .FirstOrDefault();

        return new HardwareDiagnosticsReport(
            OsDescription: osDesc,
            CpuName: cpuName,
            CpuCores: cores,
            CpuThreads: threads,
            TotalRamGb: totalRamGb,
            Gpus: gpus,
            AmfRuntimePresent: amfPresent,
            AmfRuntimeVersion: amfVer,
            NvencRuntimePresent: nvencPresent,
            Encoders: encoders,
            RecommendedEncoder: recommended);
    }

    private static int GetPriorityRank(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.NvidiaNvenc => 0,
        EncoderVendor.AmdAmf => 1,
        EncoderVendor.IntelQuickSync => 2,
        EncoderVendor.MediaFoundationHardware => 3,
        EncoderVendor.MediaFoundationSoftware => 4,
        _ => 99
    };

    private static (string CpuName, int Cores, int Threads, double TotalRamGb, string DriverVersion) QuerySystemBasics()
    {
        int threads = Environment.ProcessorCount;
        int cores = Math.Max(1, threads / 2);
        string cpuName = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "x64 Processor";
        string driverVer = "WDDM";

        try
        {
            using var reg = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? regName = reg?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(regName))
            {
                cpuName = regName;
            }
        }
        catch
        {
            // Không can thiệp nếu bị hạn chế đọc registry
        }

        double totalRamGb = 0;
        if (GetPhysicallyInstalledSystemMemory(out ulong ramKb) && ramKb > 0)
        {
            totalRamGb = Math.Round(ramKb / (1024.0 * 1024.0), 1);
        }

        return (cpuName, cores, threads, totalRamGb, driverVer);
    }

    private static (bool Present, string Version) TryProbeAmdAmfRuntime()
    {
        if (!NativeLibrary.TryLoad("amfrt64.dll", out IntPtr handle))
        {
            return (false, "Không có");
        }

        try
        {
            if (NativeLibrary.TryGetExport(handle, "AMFQueryVersion", out IntPtr fnPtr))
            {
                var fn = Marshal.GetDelegateForFunctionPointer<AmfQueryVersionDelegate>(fnPtr);
                int res = fn(out ulong ver);
                if (res == 0)
                {
                    uint major = (uint)((ver >> 48) & 0xFFFF);
                    uint minor = (uint)((ver >> 32) & 0xFFFF);
                    uint release = (uint)((ver >> 16) & 0xFFFF);
                    uint build = (uint)(ver & 0xFFFF);
                    return (true, $"{major}.{minor}.{release}.{build}");
                }
            }

            return (true, "Đã nạp DLL");
        }
        catch
        {
            return (false, "Lỗi truy vấn AMF");
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static bool TryProbeNvidiaNvencRuntime()
    {
        // Chỉ kiểm tra sự hiện diện an toàn bằng TryLoad, tuyệt đối không P/Invoke cứng trên máy AMD/Intel
        if (!NativeLibrary.TryLoad("nvEncodeAPI64.dll", out IntPtr handle))
        {
            return false;
        }

        NativeLibrary.Free(handle);
        return true;
    }

    private static List<GpuAdapterInfo> EnumerateDxgiAdapters(string fallbackDriver)
    {
        var list = new List<GpuAdapterInfo>();
        Guid iidFactory = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369"); // IDXGIFactory1
        if (CreateDXGIFactory1(ref iidFactory, out IDXGIFactory1? factory) != 0 || factory is null)
        {
            return list;
        }

        try
        {
            for (uint idx = 0; idx < 8; idx++)
            {
                int hr = factory.EnumAdapters1(idx, out IDXGIAdapter1? adapter);
                if (hr != 0 || adapter is null)
                {
                    break;
                }

                try
                {
                    if (adapter.GetDesc1(out DXGI_ADAPTER_DESC1 desc) == 0)
                    {
                        // Bỏ qua Microsoft Basic Render Driver (Software Flags = 2 hoặc VendorId = 0x1414)
                        if ((desc.Flags & 2u) != 0 || desc.VendorId == 0x1414)
                        {
                            continue;
                        }

                        string vendor = desc.VendorId switch
                        {
                            0x10DE => "NVIDIA",
                            0x1002 or 0x1022 => "AMD",
                            0x8086 => "Intel",
                            _ => $"PCI_0x{desc.VendorId:X4}"
                        };

                        long dedicatedMb = (long)((ulong)desc.DedicatedVideoMemory / (1024UL * 1024UL));
                        long sharedMb = (long)((ulong)desc.SharedSystemMemory / (1024UL * 1024UL));

                        list.Add(new GpuAdapterInfo(
                            Name: desc.Description?.Trim() ?? "GPU Adapter",
                            Vendor: vendor,
                            DriverVersion: fallbackDriver,
                            DedicatedMemoryMb: dedicatedMb,
                            SharedMemoryMb: sharedMb,
                            DirectXFeatureLevel: "DirectX 12 (FL 12_1)"));
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(adapter);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }

        return list;
    }

    private static List<EncoderProbeItem> ProbeMediaFoundationH264Encoders(uint width, uint height, CancellationToken ct)
    {
        var results = new List<EncoderProbeItem>();
        if (MFStartup(MfVersion, 0) != 0)
        {
            return results;
        }

        IntPtr ppActivate = IntPtr.Zero;
        try
        {
            var outTypeInfo = new MFT_REGISTER_TYPE_INFO
            {
                guidMajorType = MFMediaType_Video,
                guidSubtype = MFVideoFormat_H264
            };

            uint flags = MftEnumFlagAll | MftEnumFlagSortAndFilter;
            int hr = MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, flags, IntPtr.Zero, ref outTypeInfo, out ppActivate, out uint count);
            if (hr != 0 || count == 0)
            {
                return results;
            }

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                IntPtr pUnk = Marshal.ReadIntPtr(ppActivate, i * IntPtr.Size);
                var activate = (IMFActivate)Marshal.GetObjectForIUnknown(pUnk);

                try
                {
                    string name = GetAttributeString(activate, MF_TRANSFORM_FRIENDLY_NAME_Attribute) ?? $"H264 MFT #{i}";
                    string? hwUrl = GetAttributeString(activate, MFT_ENUM_HARDWARE_URL_Attribute);
                    bool isHardware = !string.IsNullOrWhiteSpace(hwUrl);

                    string dedupeKey = $"{name}|{isHardware}";
                    if (!seenKeys.Add(dedupeKey))
                    {
                        continue;
                    }

                    EncoderVendor vendor = ClassifyEncoderVendor(name, isHardware);
                    (bool initialized, bool encodedOk, double avgMs, string note) = RunSyntheticSmokeTest(activate, width, height);

                    results.Add(new EncoderProbeItem(
                        Name: name,
                        Vendor: vendor,
                        IsHardware: isHardware,
                        IsEnumerated: true,
                        IsInitialized: initialized,
                        CanEncodeTargetFrame: encodedOk,
                        AverageFrameEncodeMs: Math.Round(avgMs, 2),
                        Notes: note));
                }
                finally
                {
                    Marshal.Release(pUnk);
                }
            }
        }
        finally
        {
            if (ppActivate != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(ppActivate);
            }

            MFShutdown();
        }

        return results;
    }

    private static EncoderVendor ClassifyEncoderVendor(string friendlyName, bool isHardware)
    {
        if (!isHardware)
        {
            return EncoderVendor.MediaFoundationSoftware;
        }

        if (friendlyName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("NVENC", StringComparison.OrdinalIgnoreCase))
        {
            return EncoderVendor.NvidiaNvenc;
        }

        if (friendlyName.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("AMF", StringComparison.OrdinalIgnoreCase))
        {
            return EncoderVendor.AmdAmf;
        }

        if (friendlyName.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("Quick Sync", StringComparison.OrdinalIgnoreCase) ||
            friendlyName.Contains("QSV", StringComparison.OrdinalIgnoreCase))
        {
            return EncoderVendor.IntelQuickSync;
        }

        return EncoderVendor.MediaFoundationHardware;
    }

    private static (bool Initialized, bool EncodedOk, double AvgFrameMs, string Note) RunSyntheticSmokeTest(IMFActivate activate, uint width, uint height)
    {
        Guid iid = IID_IMFTransform;
        int hr = activate.ActivateObject(ref iid, out object? obj);
        if (hr != 0 || obj is not IMFTransform mft)
        {
            return (false, false, 0, $"ActivateObject thất bại (0x{hr:X8})");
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

                Guid kLowLatency = MF_LOW_LATENCY;
                attrs.SetUINT32(ref kLowLatency, 1);
            }

            uint inId = 0;
            uint outId = 0;
            int hrIds = mft.GetStreamIDs(1, out inId, 1, out outId);
            if (hrIds != 0)
            {
                inId = 0;
                outId = 0;
            }

            const uint fps = 60;
            const uint bitrate = 15_000_000;

            MFCreateMediaType(out IMFMediaType outType);
            ConfigureVideoMediaType(outType, MFVideoFormat_H264, width, height, fps, bitrate);

            hr = mft.SetOutputType(outId, outType, 0);
            if (hr != 0)
            {
                return (true, false, 0, $"Yêu cầu D3D/DX12 Device Manager hoặc không nhận {width}x{height} trực tiếp (0x{hr:X8})");
            }

            MFCreateMediaType(out IMFMediaType inType);
            ConfigureVideoMediaType(inType, MFVideoFormat_NV12, width, height, fps, 0);

            hr = mft.SetInputType(inId, inType, 0);
            if (hr != 0)
            {
                return (true, false, 0, $"SetInputType NV12 thất bại (0x{hr:X8})");
            }

            mft.ProcessMessage(0x10000000, IntPtr.Zero); // BEGIN_STREAMING
            mft.ProcessMessage(0x10000003, IntPtr.Zero); // START_OF_STREAM

            mft.GetOutputStreamInfo(outId, out MFT_OUTPUT_STREAM_INFO outInfo);
            bool providesSamples = (outInfo.dwFlags & 0x00000300u) != 0;

            uint nv12Bytes = width * height * 3 / 2;
            byte[] syntheticFrame = new byte[nv12Bytes];
            const int sampleFrames = 12;
            int outputPackets = 0;
            long totalEncodedBytes = 0;
            long frameDuration = 10_000_000L / fps;

            var sw = Stopwatch.StartNew();
            for (int f = 0; f < sampleFrames; f++)
            {
                // Họa tiết NV12 tổng hợp (tuyệt đối không chụp màn hình công ty)
                int yPlane = (int)(width * height);
                byte baseVal = (byte)((f * 13) & 0xFF);
                for (int idx = 0; idx < yPlane; idx += 128)
                {
                    syntheticFrame[idx] = (byte)((baseVal + idx) & 0xFF);
                }

                for (int idx = yPlane; idx < nv12Bytes; idx += 128)
                {
                    syntheticFrame[idx] = 128;
                }

                MFCreateMemoryBuffer(nv12Bytes, out IMFMediaBuffer inBuf);
                inBuf.Lock(out IntPtr pBuf, out _, out _);
                Marshal.Copy(syntheticFrame, 0, pBuf, (int)nv12Bytes);
                inBuf.Unlock();
                inBuf.SetCurrentLength(nv12Bytes);

                MFCreateSample(out IMFSample sample);
                sample.AddBuffer(inBuf);
                sample.SetSampleTime(f * frameDuration);
                sample.SetSampleDuration(frameDuration);

                mft.ProcessInput(inId, sample, 0);
                DrainAvailableOutput(mft, outId, providesSamples, outInfo.cbSize, ref outputPackets, ref totalEncodedBytes);
            }

            mft.ProcessMessage(0x00000001, IntPtr.Zero); // DRAIN
            DrainAvailableOutput(mft, outId, providesSamples, outInfo.cbSize, ref outputPackets, ref totalEncodedBytes);
            sw.Stop();

            if (outputPackets > 0 && totalEncodedBytes > 0)
            {
                double avgMs = (double)sw.Elapsed.TotalMilliseconds / sampleFrames;
                return (true, true, avgMs, $"Smoke test OK ({width}x{height}@{fps}fps, {outputPackets} gói, {totalEncodedBytes / 1024} KB)");
            }

            return (true, false, 0, "Đã khởi tạo nhưng chưa xuất gói H.264 trong chu kỳ ngắn");
        }
        catch (Exception ex)
        {
            return (false, false, 0, $"Lỗi kiểm thử: {ex.Message}");
        }
        finally
        {
            try
            {
                mft.ProcessMessage(0x10000002 /* MFT_MESSAGE_NOTIFY_END_OF_STREAM */, IntPtr.Zero);
                mft.ProcessMessage(0x10000001 /* MFT_MESSAGE_NOTIFY_END_STREAMING */, IntPtr.Zero);
                mft.ProcessMessage(0x00000000 /* MFT_MESSAGE_COMMAND_FLUSH */, IntPtr.Zero);
            }
            catch
            {
            }

            try { activate.ShutdownObject(); } catch { }
            try { Marshal.ReleaseComObject(mft); } catch { }
        }
    }

    private static void ConfigureVideoMediaType(IMFMediaType mediaType, Guid subtype, uint width, uint height, uint fps, uint bitrate)
    {
        Guid kMajor = MF_MT_MAJOR_TYPE;
        Guid vMajor = MFMediaType_Video;
        Guid kSub = MF_MT_SUBTYPE;
        Guid kInterlace = MF_MT_INTERLACE_MODE;
        Guid kSize = MF_MT_FRAME_SIZE;
        Guid kRate = MF_MT_FRAME_RATE;
        Guid kPar = MF_MT_PIXEL_ASPECT_RATIO;

        mediaType.SetGUID(ref kMajor, ref vMajor);
        mediaType.SetGUID(ref kSub, ref subtype);
        if (bitrate > 0)
        {
            Guid kBitrate = MF_MT_AVG_BITRATE;
            mediaType.SetUINT32(ref kBitrate, bitrate);
        }

        mediaType.SetUINT32(ref kInterlace, 2);
        mediaType.SetUINT64(ref kSize, ((ulong)width << 32) | height);
        mediaType.SetUINT64(ref kRate, ((ulong)fps << 32) | 1UL);
        mediaType.SetUINT64(ref kPar, (1UL << 32) | 1UL);
    }

    private static void DrainAvailableOutput(IMFTransform mft, uint outId, bool providesSamples, uint cbSize, ref int packets, ref long totalBytes)
    {
        for (int guard = 0; guard < 16; guard++)
        {
            var outBuf = new MFT_OUTPUT_DATA_BUFFER { dwStreamID = outId };
            if (!providesSamples)
            {
                uint alloc = cbSize > 0 ? cbSize : 1024u * 1024u;
                MFCreateMemoryBuffer(alloc, out IMFMediaBuffer memBuf);
                MFCreateSample(out IMFSample outSample);
                outSample.AddBuffer(memBuf);
                outBuf.pSample = Marshal.GetIUnknownForObject(outSample);
            }

            int hrOut = mft.ProcessOutput(0, 1, ref outBuf, out _);
            if (outBuf.pEvents != IntPtr.Zero)
            {
                Marshal.Release(outBuf.pEvents);
            }

            if (hrOut == 0)
            {
                if (outBuf.pSample != IntPtr.Zero)
                {
                    var sample = (IMFSample)Marshal.GetObjectForIUnknown(outBuf.pSample);
                    if (sample.GetTotalLength(out uint len) == 0)
                    {
                        totalBytes += len;
                        packets++;
                    }

                    Marshal.Release(outBuf.pSample);
                }
            }
            else
            {
                if (!providesSamples && outBuf.pSample != IntPtr.Zero)
                {
                    Marshal.Release(outBuf.pSample);
                }

                break;
            }
        }
    }

    private static string? GetAttributeString(IMFActivate activate, Guid key)
    {
        Guid k = key;
        int hr = activate.GetAllocatedString(ref k, out string? val, out _);
        return hr == 0 ? val : null;
    }

    #region Native Interop (DXGI + Media Foundation + Kernel32)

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
    private static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AmfQueryVersionDelegate(out ulong version);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int CreateDXGIFactory1([In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? ppFactory);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFTEnumEx(
        Guid guidCategory,
        uint flags,
        IntPtr pInputType,
        ref MFT_REGISTER_TYPE_INFO pOutputType,
        out IntPtr pppMFTActivate,
        out uint pnumMFTActivate);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateSample(out IMFSample ppIMFSample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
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
        [PreserveSig] int EnumOutputs(uint output, out IntPtr ppOutput);
        [PreserveSig] int GetDesc(IntPtr pDesc);
        [PreserveSig] int CheckInterfaceSupport([In] ref Guid interfaceName, out long pUMDVersion);
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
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
        [PreserveSig] int GetOutputCurrentType(uint dwOutputStreamID, out IMFMediaType ppType);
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
