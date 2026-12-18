<#
.SYNOPSIS
    Build Android Debug APK cho WiredScreen Client bằng Gradle Wrapper.
    Tự động tạo local.properties cục bộ (đã gitignore) từ ANDROID_HOME / ANDROID_SDK_ROOT / SDK mặc định.
#>
[CmdletBinding()]
param(
    [switch]$RunUnitTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$AndroidDir = Join-Path $RepoRoot "android"
$GradlewPath = Join-Path $AndroidDir "gradlew.bat"

$SdkDir = $null
foreach ($candidate in @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk", "C:\Android\Sdk")) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) {
        $SdkDir = $candidate
        break
    }
}

if (-not $SdkDir) {
    throw "Không tìm thấy Android SDK. Vui lòng thiết lập biến môi trường ANDROID_HOME trỏ tới thư mục Android SDK."
}

$env:ANDROID_HOME = $SdkDir
$env:ANDROID_SDK_ROOT = $SdkDir

$LocalPropsPath = Join-Path $AndroidDir "local.properties"
if (-not (Test-Path -LiteralPath $LocalPropsPath)) {
    $Escaped = $SdkDir.Replace("\", "\\").Replace(":", "\:")
    Set-Content -LiteralPath $LocalPropsPath -Value "sdk.dir=$Escaped" -Encoding ASCII
}

Push-Location -LiteralPath $AndroidDir
try {
    $tasks = @("assembleDebug")
    if ($RunUnitTests) { $tasks += "testDebugUnitTest" }
    Write-Host "Đang chạy Gradle Wrapper: $($tasks -join ' ')..." -ForegroundColor Cyan
    & "$GradlewPath" @tasks --no-daemon
    if ($LASTEXITCODE -ne 0) {
        throw "Build Android APK thất bại với mã lỗi $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

$ApkPath = Join-Path $AndroidDir "app\build\outputs\apk\debug\app-debug.apk"
Write-Host "Build Android Debug APK hoàn tất: $ApkPath" -ForegroundColor Green
