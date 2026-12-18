<#
.SYNOPSIS
    Kiểm tra an toàn trạng thái ADB, USB connection và tunnel loopback của WiredScreen.
    Không tác động đến các thiết bị không liên quan, không chạy adb kill-server hoặc --remove-all.
#>
[CmdletBinding()]
param(
    [string]$Serial = "",
    [int]$LoopbackPort = 38451
)

$ErrorActionPreference = "Continue"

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
    Write-Error "Không tìm thấy adb.exe."
    exit 1
}

Write-Host "=== PHIÊN BẢN ADB ===" -ForegroundColor Cyan
& "$AdbExe" version

Write-Host "`n=== DANH SÁCH THIẾT BỊ ADB ===" -ForegroundColor Cyan
& "$AdbExe" devices -l

Write-Host "`n=== KIỂM TRA CỔNG LOOPBACK 127.0.0.1:$LoopbackPort TRÊN WINDOWS ===" -ForegroundColor Cyan
$tcpConn = Get-NetTCPConnection -LocalPort $LoopbackPort -ErrorAction SilentlyContinue
if ($tcpConn) {
    $tcpConn | Select-Object LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess | Format-Table -AutoSize
} else {
    Write-Host "Hiện chưa có tiến trình nào lắng nghe trên cổng $LoopbackPort."
}

if ($Serial) {
    Write-Host "`n=== DANH SÁCH ADB REVERSE TUNNEL CỦA THIẾT BỊ ĐÃ CHỌN ===" -ForegroundColor Cyan
    & "$AdbExe" -s $Serial reverse --list
}
