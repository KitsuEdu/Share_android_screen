<#
.SYNOPSIS
    Khởi chạy ứng dụng WiredScreen Windows Host. Tự động build nếu chưa có file thực thi.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$ExePath = Join-Path $RepoRoot "windows\WiredScreen.App\bin\$Configuration\net8.0-windows\WiredScreen.App.exe"

if (-not (Test-Path -LiteralPath $ExePath)) {
    & (Join-Path $PSScriptRoot "build-windows.ps1") -Configuration $Configuration -SkipTests
}

Write-Host "Đang mở WiredScreen Host: $ExePath" -ForegroundColor Cyan
Start-Process -FilePath "$ExePath"
