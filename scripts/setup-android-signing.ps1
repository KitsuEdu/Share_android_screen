<#
.SYNOPSIS
    Creates a persistent WiredScreen Android release keystore OUTSIDE the repository.
    Passwords are entered interactively using masked input, never echoed, never stored in Git.
#>
$ErrorActionPreference = "Stop"

$signingDir = Join-Path $env:LOCALAPPDATA "WiredScreen\signing"
$keystorePath = Join-Path $signingDir "wiredscreen-release.jks"
$alias = "wiredscreen-release"

if (Test-Path $keystorePath) {
    Write-Host "Release keystore đã tồn tại tại: $keystorePath"
    Write-Host "Không tạo đè để bảo vệ danh tính ký số dài hạn của WiredScreen."
    exit 0
}

$keytoolCmd = Get-Command keytool.exe -ErrorAction SilentlyContinue
$keytool = if ($keytoolCmd) { $keytoolCmd.Source } else { $null }
if (-not $keytool) {
    $candidates = @(
        "$env:JAVA_HOME\bin\keytool.exe",
        "C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot\bin\keytool.exe",
        "C:\Program Files\Android\Android Studio\jbr\bin\keytool.exe"
    )
    $keytool = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $keytool) {
    throw "Không tìm thấy keytool.exe (JDK 17+)."
}

New-Item -ItemType Directory -Path $signingDir -Force | Out-Null

Write-Host "=== TẠO RELEASE KEYSTORE CHO WIREDSCREEN ANDROID ==="
Write-Host "Vị trí lưu (ngoài repository): $keystorePath"
Write-Host "Lưu ý: Mật khẩu sẽ được che khi nhập, không lưu vào Git và không in ra màn hình."
Write-Host ""

$pw1 = Read-Host "Nhập mật khẩu keystore (tối thiểu 8 ký tự)" -AsSecureString
$pw2 = Read-Host "Xác nhận lại mật khẩu keystore" -AsSecureString

$bstr1 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pw1)
$bstr2 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pw2)
try {
    $plain1 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr1)
    $plain2 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr2)
    if ($plain1.Length -lt 8) {
        throw "Mật khẩu phải có ít nhất 8 ký tự."
    }
    if ($plain1 -ne $plain2) {
        throw "Mật khẩu xác nhận không khớp."
    }

    & $keytool -genkeypair -v `
        -keystore $keystorePath `
        -alias $alias `
        -keyalg RSA `
        -keysize 4096 `
        -validity 10000 `
        -storepass $plain1 `
        -keypass $plain1 `
        -dname "CN=WiredScreen, O=WiredScreen Project, C=VN"

    if ($LASTEXITCODE -ne 0) {
        throw "Tạo keystore thất bại."
    }

    Write-Host ""
    Write-Host "=== ĐÃ TẠO RELEASE KEYSTORE THÀNH CÔNG ==="
    Write-Host "Đường dẫn: $keystorePath"
    Write-Host "Alias:     $alias"
    Write-Host "SAO LƯU NGAY: Hãy copy tệp wiredscreen-release.jks và lưu mật khẩu vào trình quản lý mật khẩu riêng (offline/USB mã hóa)."
    Write-Host "Nếu mất khóa này, bạn sẽ không thể cập nhật đè lên APK đã phát hành trước đó."
    Write-Host ""
    Write-Host "Để ký bản build Release, đặt biến môi trường trong phiên build cục bộ (không commit):"
    Write-Host '  $env:WIREDSCREEN_KEYSTORE_PATH = "$env:LOCALAPPDATA\WiredScreen\signing\wiredscreen-release.jks"'
    Write-Host '  $env:WIREDSCREEN_KEY_ALIAS = "wiredscreen-release"'
    Write-Host '  (và WIREDSCREEN_KEYSTORE_PASSWORD / WIREDSCREEN_KEY_PASSWORD từ prompt bảo mật cục bộ)'
} finally {
    if ($bstr1 -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr1) }
    if ($bstr2 -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr2) }
    $plain1 = $null
    $plain2 = $null
}
