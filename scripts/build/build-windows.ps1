<#
.SYNOPSIS
    Build và chạy unit test cho ứng dụng WiredScreen Windows Host (.NET 8 LTS).
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$WindowsDir = Join-Path $RepoRoot "windows"
$SlnPath = Join-Path $WindowsDir "WiredScreen.sln"

$DotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
$DotnetExe = if ($DotnetCmd) { $DotnetCmd.Source } else { $null }
if (-not $DotnetExe) {
    foreach ($candidate in @("$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe", "C:\Program Files\dotnet\dotnet.exe")) {
        if (Test-Path -LiteralPath $candidate) {
            $DotnetExe = $candidate
            break
        }
    }
}

if (-not $DotnetExe) {
    throw "Không tìm thấy .NET 8 SDK. Hãy cài đặt .NET 8 LTS SDK hoặc chạy dotnet-install.ps1 vào %LOCALAPPDATA%\Microsoft\dotnet."
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
Write-Host "Đang build WiredScreen Windows ($Configuration)..." -ForegroundColor Cyan
& $DotnetExe build "$SlnPath" -c $Configuration
if ($LASTEXITCODE -ne 0) {
    throw "Build Windows thất bại với mã lỗi $LASTEXITCODE."
}

if (-not $SkipTests) {
    $TestProj = Join-Path $WindowsDir "WiredScreen.Tests\WiredScreen.Tests.csproj"
    Write-Host "Đang chạy bộ kiểm thử tự động WiredScreen.Tests..." -ForegroundColor Cyan
    & $DotnetExe test "$TestProj" -c $Configuration --no-build --logger "console;verbosity=normal"
    if ($LASTEXITCODE -ne 0) {
        throw "Kiểm thử tự động Windows thất bại với mã lỗi $LASTEXITCODE."
    }
}

$ExePath = Join-Path $WindowsDir "WiredScreen.App\bin\$Configuration\net8.0-windows\WiredScreen.App.exe"
Write-Host "Build Windows hoàn tất: $ExePath" -ForegroundColor Green
