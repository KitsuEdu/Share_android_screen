using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Phát hiện toàn bộ màn hình vật lý (và màn hình mở rộng nếu có) qua DXGI Outputs + Win32 GDI/SHCore.
/// Tuyệt đối chỉ đọc thông tin, không tự ý thay đổi cấu hình hiển thị của hệ thống.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ExistingDisplayProvider : IDisplayProvider
{
    public string ProviderName => "Windows DXGI Physical Display Provider";

    public IReadOnlyList<DisplaySourceDescriptor> GetSources()
    {
        var results = new List<DisplaySourceDescriptor>();
        var gdiMonitorMap = QueryGdiMonitorMetadata();
        // Task 08B: Bổ sung tên thân thiện thực tế từ EDID (QueryDisplayConfig) để không hiển thị "Generic PnP Monitor (DISPLAY2)"
        var ccdFriendlyByGdi = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var ccdBackend = new Smart.WindowsDisplayConfigurationBackend();
            foreach (var info in ccdBackend.QueryAllDisplays())
            {
                if (!string.IsNullOrWhiteSpace(info.GdiDeviceName) && !string.IsNullOrWhiteSpace(info.FriendlyName))
                {
                    ccdFriendlyByGdi[info.GdiDeviceName] = info.FriendlyName;
                }
            }
        }
        catch
        {
        }

        Guid iidFactory = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
        if (CreateDXGIFactory1(ref iidFactory, out IDXGIFactory1? factory) != 0 || factory is null)
        {
            return results;
        }

        try
        {
            for (uint adapterIdx = 0; adapterIdx < 8; adapterIdx++)
            {
                if (factory.EnumAdapters1(adapterIdx, out IDXGIAdapter1? adapter) != 0 || adapter is null)
                {
                    break;
                }

                try
                {
                    if (adapter.GetDesc1(out DXGI_ADAPTER_DESC1 adapterDesc) != 0)
                    {
                        continue;
                    }

                    if ((adapterDesc.Flags & 2u) != 0 || adapterDesc.VendorId == 0x1414)
                    {
                        continue;
                    }

                    for (uint outputIdx = 0; outputIdx < 8; outputIdx++)
                    {
                        if (adapter.EnumOutputs(outputIdx, out IDXGIOutput? output) != 0 || output is null)
                        {
                            break;
                        }

                        try
                        {
                            if (output.GetDesc(out DXGI_OUTPUT_DESC outDesc) != 0 || outDesc.AttachedToDesktop == 0)
                            {
                                continue;
                            }

                            string devName = outDesc.DeviceName?.Trim('\0', ' ') ?? $"\\\\.\\DISPLAY{outputIdx + 1}";
                            int width = Math.Max(1, outDesc.DesktopCoordinates.Right - outDesc.DesktopCoordinates.Left);
                            int height = Math.Max(1, outDesc.DesktopCoordinates.Bottom - outDesc.DesktopCoordinates.Top);

                            int refreshHz = 60;
                            bool isPrimary = outDesc.DesktopCoordinates.Left == 0 && outDesc.DesktopCoordinates.Top == 0;
                            string friendlyMonitorName = devName;

                            if (gdiMonitorMap.TryGetValue(devName, out var meta))
                            {
                                isPrimary = meta.IsPrimary;
                                if (meta.RefreshRateHz > 0)
                                {
                                    refreshHz = meta.RefreshRateHz;
                                }

                                if (!string.IsNullOrWhiteSpace(meta.FriendlyModel))
                                {
                                    friendlyMonitorName = meta.FriendlyModel;
                                }
                            }

                            int dpiScale = 100;
                            if (outDesc.Monitor != IntPtr.Zero && GetDpiForMonitor(outDesc.Monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                            {
                                dpiScale = (int)Math.Round((dpiX * 100.0) / 96.0);
                            }

                            DisplayOrientationKind orientation = outDesc.Rotation switch
                            {
                                2 => DisplayOrientationKind.Portrait,
                                3 => DisplayOrientationKind.LandscapeFlipped,
                                4 => DisplayOrientationKind.PortraitFlipped,
                                _ => width >= height ? DisplayOrientationKind.Landscape : DisplayOrientationKind.Portrait
                            };

                            if (ccdFriendlyByGdi.TryGetValue(devName, out string? edidFriendly) &&
                                !string.IsNullOrWhiteSpace(edidFriendly) &&
                                !edidFriendly.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase))
                            {
                                friendlyMonitorName = edidFriendly;
                            }

                            bool looksVirtual = friendlyMonitorName.Contains("VDD", StringComparison.OrdinalIgnoreCase) ||
                                                friendlyMonitorName.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                                                friendlyMonitorName.Contains("Idd", StringComparison.OrdinalIgnoreCase);

                            string roleTag = looksVirtual
                                ? "Màn hình ảo"
                                : (isPrimary ? "Màn hình chính" : "Màn hình phụ");
                            string label = $"{friendlyMonitorName} — {roleTag} ({width}x{height} · {refreshHz:0.#} Hz)";

                            results.Add(new DisplaySourceDescriptor(
                                Id: $"MONITOR:{adapterIdx}:{outputIdx}:{devName}",
                                DisplayName: label,
                                Kind: looksVirtual ? DisplaySourceKind.VirtualDisplay : DisplaySourceKind.PhysicalMonitor,
                                DeviceName: devName,
                                IsPrimary: isPrimary,
                                IsAvailable: true,
                                Width: width,
                                Height: height,
                                DesktopLeft: outDesc.DesktopCoordinates.Left,
                                DesktopTop: outDesc.DesktopCoordinates.Top,
                                RefreshRateHz: refreshHz,
                                DpiScalePercent: dpiScale,
                                Orientation: orientation,
                                DxgiAdapterIndex: (int)adapterIdx,
                                DxgiOutputIndex: (int)outputIdx));
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(output);
                        }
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

        // Ưu tiên liệt kê Màn hình chính Windows (Level 3) lên đầu, tiếp theo là Màn hình phụ vật lý (Level 4)
        return results
            .OrderBy(d => d.IsPrimary ? 0 : 1)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, (bool IsPrimary, int RefreshRateHz, string FriendlyModel)> QueryGdiMonitorMetadata()
    {
        var map = new Dictionary<string, (bool, int, string)>(StringComparer.OrdinalIgnoreCase);

        for (uint devNum = 0; devNum < 16; devNum++)
        {
            var dispDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, devNum, ref dispDev, 0))
            {
                break;
            }

            const int DISPLAY_DEVICE_ACTIVE = 0x00000001;
            const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
            if ((dispDev.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0)
            {
                continue;
            }

            string devName = dispDev.DeviceName?.Trim('\0', ' ') ?? string.Empty;
            if (string.IsNullOrEmpty(devName))
            {
                continue;
            }

            bool isPrimary = (dispDev.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
            string friendly = dispDev.DeviceString?.Trim('\0', ' ') ?? devName;

            var monDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(devName, 0, ref monDev, 0) && !string.IsNullOrWhiteSpace(monDev.DeviceString))
            {
                friendly = monDev.DeviceString.Trim('\0', ' ');
            }

            int hz = 60;
            var devMode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(devName, -1, ref devMode) && devMode.dmDisplayFrequency > 1)
            {
                hz = devMode.dmDisplayFrequency;
            }

            map[devName] = (isPrimary, hz, friendly);
        }

        return map;
    }

    #region Native Interop

    [DllImport("dxgi.dll", ExactSpelling = true)]
    [PreserveSig]
    private static extern int CreateDXGIFactory1([In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? ppFactory);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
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
        [PreserveSig] int GetDesc(IntPtr pDesc);
        [PreserveSig] int CheckInterfaceSupport([In] ref Guid interfaceName, out long pUMDVersion);
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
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

    #endregion
}
