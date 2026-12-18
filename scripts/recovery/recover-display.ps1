[CmdletBinding()]
param(
    [string]$SnapshotPath = "",
    [switch]$SaveSnapshot,
    [switch]$DisableVirtualDisplay,
    [switch]$Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# ==============================================================================
# WIREDSCREEN — SCRIPT SAO LƯU & KHÔI PHỤC MÀN HÌNH AN TOÀN (RECOVERY)
# MẶC ĐỊNH: DRY RUN ($DryRun = -not $Apply) — CHỈ XEM TRƯỚC, KHÔNG THAY ĐỔI HỆ THỐNG.
# Quy tắc bảo vệ phần cứng tuyệt đối:
#   - KHÔNG BAO GIỜ disable màn hình vật lý.
#   - KHÔNG BAO GIỜ disable GPU AMD, NVIDIA hoặc Intel.
#   - KHÔNG gỡ driver khác, KHÔNG tự động xóa khóa Registry.
#   - KHÔNG áp dụng snapshot của máy công ty lên máy tính ở nhà (kiểm tra MachineFingerprint).
#   - Chỉ thao tác với đúng InstanceId khớp HardwareId 'Root\MttVDD' hoặc 'MttVDD'.
# ==============================================================================

$isDryRun = -not $Apply.IsPresent
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$snapshotDir = Join-Path $repoRoot ".local\display-snapshots"
New-Item -ItemType Directory -Force -Path $snapshotDir | Out-Null

function Get-LocalMachineFingerprintSha256 {
    $machineGuid = ""
    try {
        $reg = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Cryptography" -Name "MachineGuid" -ErrorAction SilentlyContinue
        if ($null -ne $reg -and $reg.MachineGuid) {
            $machineGuid = [string]$reg.MachineGuid
        }
    } catch {}

    $raw = "WiredScreen.MachineBind.v1|$machineGuid|$($env:COMPUTERNAME)"
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($raw)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($bytes)
        return ([System.BitConverter]::ToString($hashBytes).Replace("-", "").ToLowerInvariant())
    } finally {
        $sha.Dispose()
    }
}

if (-not ("WiredScreenDisplayDiagInterop" -as [type])) {
    $src = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public sealed class ActiveScreenEntry
{
    public string GdiDeviceName;
    public string AdapterString;
    public string MonitorString;
    public string MonitorDeviceId;
    public bool IsPrimary;
    public bool IsVirtual;
    public int PosX;
    public int PosY;
    public int Width;
    public int Height;
    public int RefreshHz;
}

public static class WiredScreenDisplayDiagInterop
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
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
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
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

    public static List<ActiveScreenEntry> QueryScreens()
    {
        var list = new List<ActiveScreenEntry>();
        for (uint i = 0; i < 16; i++)
        {
            var dd = new DISPLAY_DEVICE();
            dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            if (!EnumDisplayDevices(null, i, ref dd, 0))
                break;

            if ((dd.StateFlags & 0x00000001) == 0)
                continue;

            string devName = (dd.DeviceName ?? "").Trim('\0', ' ');
            string adapterStr = (dd.DeviceString ?? "").Trim('\0', ' ');
            bool isPrim = (dd.StateFlags & 0x00000004) != 0;

            var mon = new DISPLAY_DEVICE();
            mon.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            string monStr = adapterStr;
            string monId = (dd.DeviceID ?? "").Trim('\0', ' ');
            if (EnumDisplayDevices(devName, 0, ref mon, 0))
            {
                if (!string.IsNullOrWhiteSpace(mon.DeviceString))
                    monStr = mon.DeviceString.Trim('\0', ' ');
                if (!string.IsNullOrWhiteSpace(mon.DeviceID))
                    monId = mon.DeviceID.Trim('\0', ' ');
            }

            var dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int x = 0, y = 0, w = 0, h = 0, hz = 60;
            if (EnumDisplaySettings(devName, -1, ref dm))
            {
                x = dm.dmPositionX;
                y = dm.dmPositionY;
                w = dm.dmPelsWidth;
                h = dm.dmPelsHeight;
                hz = dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : 60;
            }

            string combined = (adapterStr + " " + monStr + " " + monId).ToLowerInvariant();
            bool isVirt = combined.Contains("mttvdd") || combined.Contains("virtual display") || combined.Contains("mikethetech");

            list.Add(new ActiveScreenEntry
            {
                GdiDeviceName = devName,
                AdapterString = adapterStr,
                MonitorString = monStr,
                MonitorDeviceId = monId,
                IsPrimary = isPrim,
                IsVirtual = isVirt,
                PosX = x,
                PosY = y,
                Width = w,
                Height = h,
                RefreshHz = hz
            });
        }
        return list;
    }
}
"@
    Add-Type -TypeDefinition $src
}

$machineFp = Get-LocalMachineFingerprintSha256
$screens = [WiredScreenDisplayDiagInterop]::QueryScreens()
$physScreens = @($screens | Where-Object { -not $_.IsVirtual })
$virtScreens = @($screens | Where-Object { $_.IsVirtual })

# Truy vấn PnP Display Adapters để tách biệt rõ GPU vật lý (AMD/NVIDIA/Intel) và MttVDD
$allDisplayAdapters = @(Get-CimInstance -ClassName Win32_PnPEntity -Filter "PNPClass='Display'" -ErrorAction SilentlyContinue)
$vddPnpNodes = @()
$protectedPhysicalGpus = @()

foreach ($dev in $allDisplayAdapters) {
    $pnpId = [string]$dev.PNPDeviceID
    $name = [string]$dev.Name
    $hwIds = @()
    if ($null -ne $dev.HardwareID) { $hwIds = @($dev.HardwareID) }
    $joinedHw = ($hwIds -join " ")

    $isExactMttVdd = ($pnpId -match "^ROOT\\MTTVDD\\") -or
                     ($pnpId -match "^ROOT\\DISPLAY\\") -and ($joinedHw -match "(?i)^(Root\\)?MttVDD$") -or
                     ($hwIds | Where-Object { $_ -ieq "Root\MttVDD" -or $_ -ieq "MttVDD" })

    $isPhysicalGpuVendor = ($pnpId -match "^PCI\\") -or ($name -match "(?i)AMD|Radeon|NVIDIA|GeForce|RTX|GTX|Intel|Arc|UHD|Iris")

    if ($isExactMttVdd -and (-not $isPhysicalGpuVendor)) {
        $vddPnpNodes += $dev
    } else {
        $protectedPhysicalGpus += $dev
    }
}

Write-Host "====================================================="
Write-Host " WIREDSCREEN — CHẨN ĐOÁN & KHÔI PHỤC MÀN HÌNH AN TOÀN"
Write-Host "====================================================="
Write-Host ("Chế độ thực thi     : {0}" -f $(if ($isDryRun) { "DRY RUN (Chỉ xem trước — Không thay đổi hệ thống)" } else { "APPLY (Thực thi khôi phục đã kiểm chứng)" }))
Write-Host ("Định danh máy (SHA) : {0}..." -f $machineFp.Substring(0, 16))
Write-Host ("Màn hình vật lý     : {0}" -f $physScreens.Count)
foreach ($ps in $physScreens) {
    Write-Host ("  + [VẬT LÝ - ĐƯỢC BẢO VỆ] {0} ({1}): {2}x{3} @ {4}Hz | Tọa độ=({5},{6}) | Primary={7}" -f `
        $ps.MonitorString, $ps.GdiDeviceName, $ps.Width, $ps.Height, $ps.RefreshHz, $ps.PosX, $ps.PosY, $ps.IsPrimary)
}
Write-Host ("GPU vật lý bảo vệ   : {0}" -f (($protectedPhysicalGpus | ForEach-Object { $_.Name }) -join "; "))
Write-Host ("Node PnP MttVDD     : {0}" -f $vddPnpNodes.Count)
foreach ($vn in $vddPnpNodes) {
    Write-Host ("  + [MTTVDD] Name='{0}' | InstanceId='{1}' | Status='{2}'" -f $vn.Name, $vn.PNPDeviceID, $vn.Status)
}

if ($SaveSnapshot.IsPresent) {
    $snapFile = if ([string]::IsNullOrWhiteSpace($SnapshotPath)) {
        Join-Path $snapshotDir "latest-clean-physical.display-snapshot.json"
    } else {
        $SnapshotPath
    }

    $displayPayload = @()
    foreach ($s in $screens) {
        $displayPayload += @{
            gdiDeviceName         = $s.GdiDeviceName
            monitorDevicePath     = $s.MonitorDeviceId
            adapterDevicePath     = $s.AdapterString
            monitorFriendlyName   = $s.MonitorString
            adapterLuid           = 0
            sourceId              = 0
            targetId              = 0
            isPrimary             = $s.IsPrimary
            isVirtualDisplay      = $s.IsVirtual
            isManagedByWiredScreen = $s.IsVirtual
            positionX             = $s.PosX
            positionY             = $s.PosY
            width                 = $s.Width
            height                = $s.Height
            refreshRateHz         = [double]$s.RefreshHz
            orientation           = "Landscape"
            dpiScalePercent       = 100
        }
    }

    $primaryGdi = ($screens | Where-Object { $_.IsPrimary } | Select-Object -First 1).GdiDeviceName
    $snapObj = @{
        schemaVersion            = "1.0"
        machineFingerprintSha256 = $machineFp
        capturedAtUtc            = [DateTimeOffset]::UtcNow.ToString("o")
        topologyKind             = $(if ($screens.Count -gt 1) { "EXTEND" } else { "SINGLE" })
        totalActiveDisplayCount  = $screens.Count
        physicalDisplayCount     = $physScreens.Count
        virtualDisplayCount      = $virtScreens.Count
        primaryGdiDeviceName     = [string]$primaryGdi
        displays                 = $displayPayload
    }

    $snapObj | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $snapFile -Encoding UTF8
    Write-Host "-----------------------------------------------------"
    Write-Host ("ĐÃ LƯU SNAPSHOT CỤC BỘ : {0}" -f $snapFile)
    Write-Host "====================================================="
    exit 0
}

# Kiểm tra đối chiếu với Snapshot nếu có
if ([string]::IsNullOrWhiteSpace($SnapshotPath)) {
    $candidate = Join-Path $snapshotDir "latest-clean-physical.display-snapshot.json"
    if (Test-Path -LiteralPath $candidate) {
        $SnapshotPath = $candidate
    }
}

if ((-not [string]::IsNullOrWhiteSpace($SnapshotPath)) -and (Test-Path -LiteralPath $SnapshotPath)) {
    $snap = Get-Content -LiteralPath $SnapshotPath -Raw -Encoding UTF8 | ConvertFrom-Json
    Write-Host "-----------------------------------------------------"
    Write-Host ("Đối chiếu Snapshot  : {0}" -f (Split-Path $SnapshotPath -Leaf))
    if ([string]$snap.machineFingerprintSha256 -ne $machineFp) {
        Write-Host "CHẶN AN TOÀN: Snapshot thuộc về máy tính khác (ví dụ máy công ty). Từ chối áp dụng cấu hình chéo máy!"
        exit 5
    }
    Write-Host ("Xác thực cùng máy   : HỢP LỆ (Snapshot có {0} màn hình vật lý, Primary={1})" -f $snap.physicalDisplayCount, $snap.primaryGdiDeviceName)
} else {
    Write-Host "-----------------------------------------------------"
    Write-Host "Đối chiếu Snapshot  : Chưa có tệp snapshot đã lưu (Có thể dùng -SaveSnapshot để tạo baseline)."
}

# Lập kế hoạch hành động khôi phục
Write-Host "-----------------------------------------------------"
Write-Host "KẾ HOẠCH HÀNH ĐỘNG KHÔI PHỤC:"
if (($vddPnpNodes.Count -eq 0) -and ($virtScreens.Count -eq 0)) {
    Write-Host "  -> Hệ thống hiện KHÔNG có màn hình ảo MttVDD nào đang cài hoặc hoạt động."
    Write-Host "  -> Toàn bộ màn hình vật lý và GPU vật lý đang ở trạng thái nguyên bản. Không cần can thiệp."
    Write-Host "====================================================="
    exit 0
}

foreach ($vn in $vddPnpNodes) {
    $instId = [string]$vn.PNPDeviceID
    if ($instId -match "^PCI\\") {
        throw "PHÁT HIỆN BẤT THƯỜNG: Từ chối thao tác trên thiết bị PCI phần cứng ($instId)."
    }

    if ($isDryRun) {
        Write-Host ("  -> [DRY RUN] Sẽ vô hiệu hóa an toàn node màn hình ảo: pnputil /disable-device `"{0}`"" -f $instId)
    } elseif ($DisableVirtualDisplay.IsPresent) {
        Write-Host ("  -> [APPLY] Đang vô hiệu hóa node màn hình ảo MttVDD: {0}" -f $instId)
        & pnputil.exe /disable-device "$instId"
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "pnputil /disable-device trả về mã $LASTEXITCODE (Cần chạy PowerShell với quyền Administrator trên PC ở nhà khi dùng -Apply)."
            exit $LASTEXITCODE
        }
    } else {
        Write-Host ("  -> Phát hiện node '{0}'. Truyền thêm -DisableVirtualDisplay -Apply nếu muốn tắt thực sự." -f $instId)
    }
}

Write-Host "====================================================="
exit 0
