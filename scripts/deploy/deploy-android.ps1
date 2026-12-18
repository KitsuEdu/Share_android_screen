<#
.SYNOPSIS
    Cài đặt và mở ứng dụng WiredScreen Debug APK lên đúng máy tính bảng Android đã chọn.
    Tuyệt đối không tự động cài nhầm sang điện thoại khác khi có nhiều thiết bị cùng cắm.
#>
[CmdletBinding()]
param(
    [string]$Serial = "",
    [string]$ExpectedModelFilter = "Tab|SM-X|SM-P|Samsung",
    [switch]$LaunchApp
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$ApkPath = Join-Path $RepoRoot "android\app\build\outputs\apk\debug\app-debug.apk"

if (-not (Test-Path -LiteralPath $ApkPath)) {
    throw "Chưa có tệp APK tại '$ApkPath'. Hãy chạy scripts\build\build-android.ps1 trước."
}

$AdbCmd = Get-Command adb -ErrorAction SilentlyContinue
$AdbFromPath = if ($AdbCmd) { $AdbCmd.Source } else { $null }
$AdbExe = $null
foreach ($candidate in @(
    $(if ($env:ANDROID_HOME) { Join-Path $env:ANDROID_HOME "platform-tools\adb.exe" }),
    "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe",
    $AdbFromPath
)) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) {
        $AdbExe = $candidate
        break
    }
}

if (-not $AdbExe) {
    throw "Không tìm thấy adb.exe."
}

$lines = & "$AdbExe" devices -l
$usbDevices = @()
foreach ($raw in $lines) {
    $line = $raw.Trim()
    if (-not $line -or $line -match "^List of devices" -or $line.StartsWith("*")) { continue }
    $parts = $line -split "\s+"
    if ($parts.Count -lt 2) { continue }
    $devSerial = $parts[0]
    $devState = $parts[1]
    if ($devSerial.Contains(":") -or $devSerial -match "^emulator-") { continue }
    $modelMatch = [regex]::Match($line, "model:(\S+)")
    $devModel = if ($modelMatch.Success) { $modelMatch.Groups[1].Value } else { "Unknown" }

    # Đọc thêm manufacturer qua getprop nếu đã authorized
    $mfg = ""
    if ($devState -eq "device") {
        $mfg = (& "$AdbExe" -s $devSerial shell getprop ro.product.manufacturer 2>$null).Trim()
        $mkt = (& "$AdbExe" -s $devSerial shell getprop ro.product.marketname 2>$null).Trim()
        if ($mkt) { $devModel = "$mfg $mkt" } elseif ($mfg) { $devModel = "$mfg $devModel" }
    }

    $usbDevices += [PSCustomObject]@{
        Serial = $devSerial
        State  = $devState
        Model  = $devModel
    }
}

if ($usbDevices.Count -eq 0) {
    throw "Không phát hiện thiết bị Android nào kết nối qua cáp USB. Hãy kiểm tra cáp USB, chuyển chế độ USB sang File Transfer/MTP và bật USB Debugging."
}

$target = $null
if ($Serial) {
    $target = $usbDevices | Where-Object { $_.Serial -eq $Serial } | Select-Object -First 1
    if (-not $target) {
        throw "Không tìm thấy thiết bị có serial chỉ định."
    }
} else {
    $matched = @($usbDevices | Where-Object { $_.Model -match $ExpectedModelFilter })
    if ($matched.Count -eq 1) {
        $target = $matched[0]
    } elseif ($matched.Count -gt 1) {
        throw "Phát hiện nhiều máy tính bảng khớp bộ lọc ($($matched.Model -join ', ')). Hãy truyền tham số -Serial rõ ràng."
    } else {
        $foundModels = ($usbDevices | ForEach-Object { "$($_.Model) [$($_.State)]" }) -join "; "
        throw "Không tìm thấy máy tính bảng khớp bộ lọc '$ExpectedModelFilter'. Các thiết bị đang cắm hiện tại: $foundModels. Để bảo vệ thiết bị khác, script đã dừng lại (hãy truyền -Serial nếu bạn muốn chỉ định đích danh)."
    }
}

if ($target.State -eq "unauthorized") {
    throw "Thiết bị '$($target.Model)' đang ở trạng thái UNAUTHORIZED. Vui lòng mở khóa màn hình máy tính bảng và nhấn 'Cho phép gỡ lỗi USB' (Allow USB debugging)."
}
if ($target.State -ne "device") {
    throw "Thiết bị '$($target.Model)' chưa sẵn sàng (Trạng thái: $($target.State))."
}

Write-Host "Đang cài đặt WiredScreen APK lên thiết bị: $($target.Model)..." -ForegroundColor Cyan
& "$AdbExe" -s $target.Serial install -r "$ApkPath"
if ($LASTEXITCODE -ne 0) {
    throw "Cài đặt APK thất bại với mã lỗi $LASTEXITCODE."
}

if ($LaunchApp) {
    Write-Host "Đang mở ứng dụng com.wiredscreen.client..." -ForegroundColor Cyan
    & "$AdbExe" -s $target.Serial shell am start -n "com.wiredscreen.client/.MainActivity"
}

Write-Host "Triển khai APK lên '$($target.Model)' hoàn tất!" -ForegroundColor Green
