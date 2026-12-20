<#
.SYNOPSIS
    Creates and verifies a persistent WiredScreen Android release keystore at
    %USERPROFILE%\WiredScreen-Signing\wiredscreen-release.jks (outside repo & AppData).
    Passwords are entered interactively using masked input, never echoed, never saved in Git.
#>
$ErrorActionPreference = "Stop"

$signingDir = Join-Path $env:USERPROFILE "WiredScreen-Signing"
$keystorePath = Join-Path $signingDir "wiredscreen-release.jks"
$alias = "wiredscreen-release"
$validityDays = 10958  # ~30 years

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

if (Test-Path $keystorePath) {
    Write-Host "Release keystore đã tồn tại tại: $keystorePath"
    Write-Host "KHÔNG tạo đè để bảo vệ danh tính ký số dài hạn của WiredScreen."
    exit 0
}

New-Item -ItemType Directory -Path $signingDir -Force | Out-Null

Write-Host "========================================================="
Write-Host " TẠO RELEASE KEYSTORE CHO WIREDSCREEN ANDROID (30 NĂM)"
Write-Host "========================================================="
Write-Host "Đường dẫn: $keystorePath"
Write-Host "Alias:     $alias"
Write-Host "Thuật toán: RSA 4096-bit | Thời hạn: $validityDays ngày (~30 năm)"
Write-Host "Mật khẩu được che ký tự cục bộ, KHÔNG lưu plaintext và KHÔNG gửi đi đâu."
Write-Host ""

$pw1 = Read-Host "Nhập mật khẩu keystore (tối thiểu 12 ký tự khuyến nghị)" -AsSecureString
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

    & $keytool -genkeypair `
        -keystore $keystorePath `
        -alias $alias `
        -keyalg RSA `
        -keysize 4096 `
        -validity $validityDays `
        -storetype JKS `
        -storepass $plain1 `
        -keypass $plain1 `
        -dname "CN=WiredScreen, O=WiredScreen Project, C=VN"

    if ($LASTEXITCODE -ne 0) {
        throw "Tạo keystore thất bại."
    }

    Write-Host ""
    Write-Host "=== XÁC MINH KEYSTORE & CHỨNG CHỈ ==="
    & $keytool -list -v -keystore $keystorePath -alias $alias -storepass $plain1 |
        Select-String -Pattern "Alias name:|Valid from:|SHA256:|Signature algorithm name:"

    Write-Host ""
    Write-Host "=== HOÀN TẤT — SAO LƯU NGAY ==="
    Write-Host "Vị trí cần sao lưu: $keystorePath"
    Write-Host "Hãy sao chép tệp này ra USB/ổ đĩa offline mã hóa và lưu mật khẩu vào trình quản lý mật khẩu."
    Write-Host "Thư mục %USERPROFILE%\WiredScreen-Signing độc lập hoàn toàn với bộ cài/gỡ WiredScreen."
} finally {
    if ($bstr1 -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr1) }
    if ($bstr2 -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr2) }
    $plain1 = $null
    $plain2 = $null
}
