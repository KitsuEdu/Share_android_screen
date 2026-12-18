<#
.SYNOPSIS
    Kiểm tra toàn diện môi trường phát triển cho dự án WiredScreen (Windows + Android).
    Hỗ trợ đường dẫn có khoảng trắng và không can thiệp cài đặt hệ thống.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Continue"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host " WIREDSCREEN — KIỂM TRA MÔI TRƯỜNG PHÁT TRIỂN" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "Thư mục dự án : $RepoRoot"

function Resolve-DotnetExe {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe",
        "C:\Program Files\dotnet\dotnet.exe"
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { return $c }
    }
    return $null
}

function Resolve-AndroidSdk {
    if ($env:ANDROID_HOME -and (Test-Path -LiteralPath $env:ANDROID_HOME)) { return $env:ANDROID_HOME }
    if ($env:ANDROID_SDK_ROOT -and (Test-Path -LiteralPath $env:ANDROID_SDK_ROOT)) { return $env:ANDROID_SDK_ROOT }
    $defaultSdk = "$env:LOCALAPPDATA\Android\Sdk"
    if (Test-Path -LiteralPath $defaultSdk) { return $defaultSdk }
    return $null
}

function Resolve-AdbExe($sdkDir) {
    if ($sdkDir) {
        $p = Join-Path $sdkDir "platform-tools\adb.exe"
        if (Test-Path -LiteralPath $p) { return $p }
    }
    $cmd = Get-Command adb -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

$os = Get-CimInstance Win32_OperatingSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$gpus = Get-CimInstance Win32_VideoController

Write-Host "`n[1] HỆ ĐIỀU HÀNH & PHẦN CỨNG" -ForegroundColor Yellow
Write-Host "  OS   : $($os.Caption) (Build $($os.BuildNumber), $($os.OSArchitecture))"
Write-Host "  CPU  : $($cpu.Name.Trim()) ($($cpu.NumberOfCores) nhân / $($cpu.NumberOfLogicalProcessors) luồng)"
foreach ($g in $gpus) {
    Write-Host "  GPU  : $($g.Name) | Driver $($g.DriverVersion)"
}

Write-Host "`n[2] CÔNG CỤ PHÁT TRIỂN" -ForegroundColor Yellow
$gitCmd = Get-Command git -ErrorAction SilentlyContinue
Write-Host ("  Git           : " + $(if ($gitCmd) { (& git --version) } else { "MISSING" }))

$dotnetExe = Resolve-DotnetExe
Write-Host ("  .NET SDK      : " + $(if ($dotnetExe) { "$(& $dotnetExe --version) ($dotnetExe)" } else { "MISSING (Cài bằng dotnet-install.ps1 -Channel 8.0)" }))

$javaCmd = Get-Command java -ErrorAction SilentlyContinue
Write-Host ("  Java / JDK    : " + $(if ($javaCmd) { $javaCmd.Source } else { "MISSING (Cần JDK 17)" }))

$sdkDir = Resolve-AndroidSdk
Write-Host ("  Android SDK   : " + $(if ($sdkDir) { $sdkDir } else { "MISSING" }))

$adbExe = Resolve-AdbExe $sdkDir
Write-Host ("  ADB           : " + $(if ($adbExe) { $adbExe } else { "MISSING" }))

$gradlew = Join-Path $RepoRoot "android\gradlew.bat"
Write-Host ("  Gradle Wrapper: " + $(if (Test-Path -LiteralPath $gradlew) { "AVAILABLE ($gradlew)" } else { "MISSING" }))

if ($adbExe) {
    Write-Host "`n[3] THIẾT BỊ ANDROID QUA USB" -ForegroundColor Yellow
    & $adbExe devices -l
}
