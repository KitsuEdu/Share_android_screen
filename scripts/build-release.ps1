param(
    [Parameter(Mandatory = $false)]
    [switch]$SkipAndroid = $false
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$version = (Get-Content (Join-Path $repoRoot "VERSION.txt") -Raw).Trim()
$outDir = Join-Path $repoRoot "dist\WiredScreen-v$version"
$stagingDir = Join-Path $repoRoot "dist\staging\win-x64"

Write-Host "====================================================="
Write-Host " WIREDSCREEN RELEASE BUILD — v$version"
Write-Host "====================================================="

# Prefer repo-local .NET SDK if present, otherwise system PATH
$localSdk = Join-Path $repoRoot ".local\dotnet-sdk"
if (Test-Path (Join-Path $localSdk "dotnet.exe")) {
    $env:PATH = "$localSdk;$env:PATH"
}
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCmd) {
    throw "Không tìm thấy .NET 8 SDK trong PATH hoặc .local\dotnet-sdk."
}
Write-Host "DOTNET=$((dotnet --version))"

# Clean output folder (never touch user AppData!)
if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# 1. Self-contained Windows Release Publish (win-x64, no trimming, no single-file for WPF safety)
Write-Host "[1/5] Publishing Windows Host self-contained (win-x64)..."
dotnet publish (Join-Path $repoRoot "windows\WiredScreen.App\WiredScreen.App.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -o $stagingDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "Windows publish thất bại." }

# Ensure zero sensitive/dev artifacts leaked into staging
$forbidden = @("*.pdb", "*.git*", "*settings.json", "*.display-snapshot.json", "*.jks", "*.keystore")
foreach ($pat in $forbidden) {
    Get-ChildItem $stagingDir -Filter $pat -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
}

# 2. Portable ZIP
Write-Host "[2/5] Creating Portable ZIP..."
$portableZip = Join-Path $outDir "WiredScreen-Portable-v$version-x64.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stagingDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 3. Inno Setup Installer (if ISCC.exe is installed)
Write-Host "[3/5] Checking Inno Setup 6..."
$iscc = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    Write-Host "Building installer with $iscc..."
    & $iscc "/DMyAppVersion=$version" "/DPublishDir=$stagingDir" "/DOutputDir=$outDir" (Join-Path $repoRoot "packaging\windows\WiredScreen.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup build thất bại." }
} else {
    Write-Warning "BLOCKED: Chưa tìm thấy Inno Setup 6 (ISCC.exe). Đã giữ sẵn script packaging/windows/WiredScreen.iss."
}

# 4. Android Release APK
if (-not $SkipAndroid) {
    Write-Host "[4/5] Building Android Release APK..."
    $javaCandidates = @(
        $env:JAVA_HOME,
        (Join-Path $repoRoot ".local\jdk17"),
        "C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot",
        "C:\Program Files\Android\Android Studio\jbr"
    ) | Where-Object { $_ -and (Test-Path (Join-Path $_ "bin\java.exe")) }
    $javaHome = $javaCandidates | Select-Object -First 1
    if ($javaHome) { $env:JAVA_HOME = $javaHome }

    Push-Location (Join-Path $repoRoot "android")
    try {
        .\gradlew.bat assembleRelease --no-daemon
        if ($LASTEXITCODE -ne 0) { throw "Android assembleRelease thất bại." }
    } finally {
        Pop-Location
    }

    $unsignedApk = Join-Path $repoRoot "android\app\build\outputs\apk\release\app-release-unsigned.apk"
    $signedApk = Join-Path $repoRoot "android\app\build\outputs\apk\release\app-release.apk"
    if (Test-Path $signedApk) {
        Copy-Item $signedApk (Join-Path $outDir "WiredScreen-Android-v$version.apk") -Force
    } elseif (Test-Path $unsignedApk) {
        Copy-Item $unsignedApk (Join-Path $outDir "WiredScreen-Android-v$version-unsigned.apk") -Force
        Write-Warning "Android Release APK chưa có release keystore — đã xuất bản unsigned (WiredScreen-Android-v$version-unsigned.apk)."
    }
}

# 5. Offline docs + THIRD-PARTY-NOTICES + CHANGELOG + SHA256SUMS
Write-Host "[5/5] Copying docs & generating SHA256SUMS.txt..."
Copy-Item (Join-Path $repoRoot "packaging\Huong-dan-su-dung.html") (Join-Path $outDir "Huong-dan-su-dung.html") -Force
Copy-Item (Join-Path $repoRoot "packaging\THIRD-PARTY-NOTICES.txt") (Join-Path $outDir "THIRD-PARTY-NOTICES.txt") -Force
Copy-Item (Join-Path $repoRoot "CHANGELOG.md") (Join-Path $outDir "CHANGELOG.txt") -Force

$sumLines = @()
Get-ChildItem $outDir -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumLines += "$hash  $($_.Name)"
}
$sumLines | Set-Content -Path (Join-Path $outDir "SHA256SUMS.txt") -Encoding UTF8

Write-Host "=== RELEASE PACKAGE READY: $outDir ==="
Get-ChildItem $outDir -File | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}} | Format-Table -AutoSize
