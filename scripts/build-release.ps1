param(
    [Parameter(Mandatory = $false)]
    [switch]$SkipAndroid = $false,
    [Parameter(Mandatory = $false)]
    [switch]$PromptSigningPassword = $false
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$version = (Get-Content (Join-Path $repoRoot "VERSION.txt") -Raw).Trim()
$gitCommit = (git -C $repoRoot rev-parse HEAD).Trim()
$gitShort = $gitCommit.Substring(0, 7)
$buildTimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
$outDir = Join-Path $repoRoot "dist\WiredScreen-v$version"
$stagingDir = Join-Path $repoRoot "dist\staging\win-x64"

Write-Host "====================================================="
Write-Host " WIREDSCREEN RELEASE BUILD — v$version ($gitShort)"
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
Write-Host "[1/6] Publishing Windows Host self-contained (win-x64, SourceRevisionId=$gitShort)..."
dotnet publish (Join-Path $repoRoot "windows\WiredScreen.App\WiredScreen.App.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -p:SourceRevisionId=$gitCommit `
    -o $stagingDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "Windows publish thất bại." }

# Ensure zero sensitive/dev artifacts leaked into staging
$forbidden = @("*.pdb", "*.git*", "*settings.json", "*.display-snapshot.json", "*.jks", "*.keystore", "*.log")
foreach ($pat in $forbidden) {
    Get-ChildItem $stagingDir -Filter $pat -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
}

$exePath = Join-Path $stagingDir "WiredScreen.App.exe"
$exeVerInfo = (Get-Item $exePath).VersionInfo
$windowsFileVersion = $exeVerInfo.FileVersion
$windowsProductVersion = $exeVerInfo.ProductVersion

# 2. Portable ZIP + archive audit
Write-Host "[2/6] Creating and auditing Portable ZIP..."
$portableZip = Join-Path $outDir "WiredScreen-Portable-v$version-x64.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stagingDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$zipCheck = [System.IO.Compression.ZipFile]::OpenRead($portableZip)
try {
    $badEntries = $zipCheck.Entries | Where-Object {
        $_.Name -match '\.(pdb|jks|keystore|log)$' -or
        $_.Name -like '*settings.json' -or
        $_.Name -like '*.display-snapshot.json'
    }
    if ($badEntries) {
        throw "Phát hiện file bị cấm trong Portable ZIP: $($badEntries.Name -join ', ')"
    }
} finally {
    $zipCheck.Dispose()
}

# 3. Inno Setup Installer (supports Inno Setup 6 or 7 via common paths, PATH, and Registry)
Write-Host "[3/6] Checking Inno Setup..."
$isccCandidates = @(
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
)
$isccFromPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($isccFromPath) { $isccCandidates += $isccFromPath.Source }
$innoReg = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -like '*Inno Setup*' -and $_.InstallLocation }
foreach ($r in $innoReg) {
    $isccCandidates += (Join-Path $r.InstallLocation 'ISCC.exe')
}
$iscc = $isccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

$installerStatus = "BLOCKED_INNO_SETUP_NOT_INSTALLED"
if ($iscc) {
    Write-Host "Building installer with $iscc..."
    & $iscc "/DMyAppVersion=$version" "/DPublishDir=$stagingDir" "/DOutputDir=$outDir" (Join-Path $repoRoot "packaging\windows\WiredScreen.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup build thất bại." }
    $installerStatus = "ARTIFACT_CREATED"
} else {
    Write-Warning "BLOCKED: Chưa tìm thấy Inno Setup 6/7 (ISCC.exe). Tải chính thức: https://jrsoftware.org/isdl.php"
}

# 4. Android Release APK (NEVER place unsigned APK inside end-user dist folder!)
$androidStatus = "SKIPPED"
$androidSigned = $false
$androidCertSha256 = $null
$androidDebuggable = $null
$androidVersionCode = 12
$androidVersionName = $version
$gradleText = Get-Content (Join-Path $repoRoot "android\app\build.gradle.kts") -Raw
if ($gradleText -match 'versionCode\s*=\s*(\d+)') { $androidVersionCode = [int]$Matches[1] }
if ($gradleText -match 'versionName\s*=\s*"([^"]+)"') { $androidVersionName = $Matches[1] }

$defaultKeystore = Join-Path $env:USERPROFILE "WiredScreen-Signing\wiredscreen-release.jks"
$promptedBstr = [IntPtr]::Zero
$createdTempEnv = $false

if (-not $SkipAndroid) {
    Write-Host "[4/6] Building Android Release APK..."
    if ($PromptSigningPassword -and (Test-Path $defaultKeystore) -and [string]::IsNullOrWhiteSpace($env:WIREDSCREEN_KEYSTORE_PASSWORD)) {
        $secPw = Read-Host "Nhập mật khẩu release keystore ($defaultKeystore)" -AsSecureString
        $promptedBstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secPw)
        $plainPw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($promptedBstr)
        $env:WIREDSCREEN_KEYSTORE_PATH = $defaultKeystore
        $env:WIREDSCREEN_KEY_ALIAS = "wiredscreen-release"
        $env:WIREDSCREEN_KEYSTORE_PASSWORD = $plainPw
        $env:WIREDSCREEN_KEY_PASSWORD = $plainPw
        $plainPw = $null
        $createdTempEnv = $true
    }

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
        if ($createdTempEnv) {
            Remove-Item Env:WIREDSCREEN_KEYSTORE_PASSWORD -ErrorAction SilentlyContinue
            Remove-Item Env:WIREDSCREEN_KEY_PASSWORD -ErrorAction SilentlyContinue
        }
        if ($promptedBstr -ne [IntPtr]::Zero) {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($promptedBstr)
        }
    }

    $signedApk = Join-Path $repoRoot "android\app\build\outputs\apk\release\app-release.apk"
    if (Test-Path $signedApk) {
        $sdkRoots = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA "Android\Sdk")) | Where-Object { $_ } | Select-Object -Unique
        $apksigner = $null
        $aapt2 = $null
        foreach ($r in $sdkRoots) {
            $btDir = Join-Path $r "build-tools"
            if (Test-Path $btDir) {
                $apksigner = Get-ChildItem $btDir -Directory | Sort-Object Name -Descending | ForEach-Object {
                    Join-Path $_.FullName "apksigner.bat"
                } | Where-Object { Test-Path $_ } | Select-Object -First 1
                $aapt2 = Get-ChildItem $btDir -Directory | Sort-Object Name -Descending | ForEach-Object {
                    Join-Path $_.FullName "aapt2.exe"
                } | Where-Object { Test-Path $_ } | Select-Object -First 1
                if ($apksigner) { break }
            }
        }
        if ($apksigner) {
            $verifyOut = & $apksigner verify --print-certs $signedApk 2>&1
            if ($LASTEXITCODE -ne 0) {
                throw "apksigner verify thất bại cho $signedApk"
            }
            $certLine = $verifyOut | Select-String -Pattern "SHA-256 digest:\s*([0-9a-fA-F:]+)" | Select-Object -First 1
            if ($certLine) {
                $androidCertSha256 = $certLine.Matches[0].Groups[1].Value
            }
        }
        if ($aapt2) {
            $badging = & $aapt2 dump badging $signedApk 2>&1
            $androidDebuggable = [bool]($badging | Select-String -Pattern "application-debuggable")
        }
        Copy-Item $signedApk (Join-Path $outDir "WiredScreen-Android-v$version.apk") -Force
        $androidSigned = $true
        $androidStatus = "SIGNED_ARTIFACT_CREATED"
    } else {
        $androidStatus = "BLOCKED_NO_RELEASE_KEYSTORE"
        Write-Warning "Chưa cấu hình release keystore — KHÔNG đưa unsigned APK vào thư mục phát hành cuối cùng."
    }
}

# 5. Offline docs + THIRD-PARTY-NOTICES + CHANGELOG
Write-Host "[5/6] Copying docs..."
Copy-Item (Join-Path $repoRoot "packaging\Huong-dan-su-dung.html") (Join-Path $outDir "Huong-dan-su-dung.html") -Force
Copy-Item (Join-Path $repoRoot "packaging\THIRD-PARTY-NOTICES.txt") (Join-Path $outDir "THIRD-PARTY-NOTICES.txt") -Force
Copy-Item (Join-Path $repoRoot "CHANGELOG.md") (Join-Path $outDir "CHANGELOG.txt") -Force

# 6. RELEASE-MANIFEST.json + SHA256SUMS.txt
Write-Host "[6/6] Writing RELEASE-MANIFEST.json & SHA256SUMS.txt..."
$artifactEntries = @()
Get-ChildItem $outDir -File | Where-Object { $_.Name -notin @("SHA256SUMS.txt", "RELEASE-MANIFEST.json") } | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $artifactEntries += [ordered]@{
        name = $_.Name
        sizeBytes = $_.Length
        sha256 = $h
    }
}

$manifest = [ordered]@{
    product = "WiredScreen"
    version = $version
    sourceCommit = $gitCommit
    buildTimestampUtc = $buildTimestampUtc
    targetArchitecture = "win-x64"
    windows = [ordered]@{
        selfContained = $true
        requiresDotNetRuntime = $false
        fileVersion = $windowsFileVersion
        productVersion = $windowsProductVersion
        installerStatus = $installerStatus
        codeSigned = $false
    }
    android = [ordered]@{
        applicationId = "com.wiredscreen.client"
        versionCode = $androidVersionCode
        versionName = $androidVersionName
        signed = $androidSigned
        debuggable = $androidDebuggable
        signingCertificateSha256 = $androidCertSha256
        status = $androidStatus
    }
    dependencies = @(
        [ordered]@{ name = ".NET 8 Desktop Runtime"; bundled = $true; note = "Self-contained win-x64" },
        [ordered]@{ name = "Android SDK Platform Tools (ADB)"; bundled = $false; note = "Not redistributed; user downloads from Google official URL during onboarding" },
        [ordered]@{ name = "Media Foundation / DXGI / D3D11"; bundled = $false; note = "Built into Windows 10/11" }
    )
    artifacts = $artifactEntries
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $outDir "RELEASE-MANIFEST.json") -Encoding UTF8

$sumLines = @()
Get-ChildItem $outDir -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumLines += "$hash  $($_.Name)"
}
$sumLines | Set-Content -Path (Join-Path $outDir "SHA256SUMS.txt") -Encoding ascii

Write-Host "=== RELEASE PACKAGE READY: $outDir ==="
Get-ChildItem $outDir -File | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}} | Format-Table -AutoSize
if ($androidSigned) {
    Write-Host "ANDROID_CERT_SHA256=$androidCertSha256"
    Write-Host "ANDROID_DEBUGGABLE=$androidDebuggable"
}
