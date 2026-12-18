[CmdletBinding()]
param(
    [string]$LockFilePath = "",
    [string]$PackagePath = "",
    [switch]$JsonOutput
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# ==============================================================================
# WIREDSCREEN — SCRIPT KIỂM TRA TÍNH TOÀN VẸN GÓI VIRTUAL DISPLAY DRIVER
# Chế độ: CHỈ ĐỌC (READ-ONLY) — Tuyệt đối KHÔNG cài đặt hay chạy tệp bên thứ ba.
# Tương thích: Windows PowerShell 5.1+
# Kết quả phân loại:
#   VERIFIED | HASH_MISMATCH | SIGNATURE_INVALID | SIGNATURE_UNKNOWN |
#   CATALOG_NOT_VERIFIED | VERSION_MISMATCH | PACKAGE_MISSING | REVIEW_REQUIRED
# ==============================================================================

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path

if ([string]::IsNullOrWhiteSpace($LockFilePath)) {
    $LockFilePath = Join-Path $repoRoot "third-party\virtual-display-driver\VERSION.lock.json"
}

if (-not (Test-Path -LiteralPath $LockFilePath)) {
    throw "Không tìm thấy tệp khóa phiên bản VERSION.lock.json tại: $LockFilePath"
}

$lock = Get-Content -LiteralPath $LockFilePath -Raw -Encoding UTF8 | ConvertFrom-Json
$pinnedVersion = [string]$lock.version
$expectedPkgName = [string]$lock.packageName
$expectedSha256 = ([string]$lock.sha256).ToLowerInvariant()

if ([string]::IsNullOrWhiteSpace($PackagePath)) {
    $PackagePath = Join-Path $repoRoot (".local\vendor\virtual-display-driver\{0}\package\{1}" -f $pinnedVersion, $expectedPkgName)
}

function Write-ResultAndExit {
    param(
        [string]$Classification,
        [int]$ExitCode,
        [hashtable]$Details
    )

    $Details["classification"] = $Classification
    $Details["automaticInstallPermitted"] = ($Classification -eq "VERIFIED" -and [bool]$lock.installationApproved)

    if ($JsonOutput) {
        $Details | ConvertTo-Json -Depth 6 | Write-Output
    } else {
        Write-Host "====================================================="
        Write-Host " WIREDSCREEN — XÁC MINH GÓI VIRTUAL DISPLAY DRIVER"
        Write-Host "====================================================="
        Write-Host ("Phiên bản khóa    : {0} (Commit: {1})" -f $lock.version, $lock.commit)
        Write-Host ("Tệp kiểm tra      : {0}" -f $Details["packageFileName"])
        Write-Host ("Trạng thái gói    : {0}" -f $(if ($Details["packageExists"]) { "CÓ TỒN TẠI" } else { "KHÔNG TÌM THẤY" }))
        if ($Details["actualSha256"]) {
            Write-Host ("SHA-256 thực tế   : {0}" -f $Details["actualSha256"])
            Write-Host ("SHA-256 đã khóa   : {0}" -f $expectedSha256)
        }
        if ($Details["infDriverVersion"]) {
            Write-Host ("Phiên bản INF     : {0}" -f $Details["infDriverVersion"])
        }
        if ($Details["signatureSummary"]) {
            Write-Host ("Chữ ký số         : {0}" -f $Details["signatureSummary"])
        }
        if ($Details["publisher"]) {
            Write-Host ("Nhà phát hành ký  : {0}" -f $Details["publisher"])
        }
        if ($null -ne $Details["catalogVerified"]) {
            Write-Host ("Xác minh Catalog  : {0}" -f $Details["catalogVerified"])
        }
        Write-Host ("Phê duyệt cài đặt : {0}" -f ([bool]$lock.installationApproved))
        Write-Host "-----------------------------------------------------"
        Write-Host ("KẾT QUẢ PHÂN LOẠI : {0}" -f $Classification)
        Write-Host ("Lý do chi tiết    : {0}" -f $Details["reason"])
        Write-Host "====================================================="
    }

    exit $ExitCode
}

$report = @{
    pinnedVersion        = $pinnedVersion
    pinnedCommit         = [string]$lock.commit
    expectedPackageName  = $expectedPkgName
    expectedSha256       = $expectedSha256
    packageFileName      = [System.IO.Path]::GetFileName($PackagePath)
    packageExists        = $false
    actualSha256         = $null
    sha256Matched        = $false
    infDriverVersion     = $null
    versionMatched       = $false
    signatureStatus      = "NOT_CHECKED"
    signatureSummary     = $null
    publisher            = $null
    issuer               = $null
    thumbprint           = $null
    chainValid           = $false
    signToolUsed         = $false
    catalogVerified      = $false
    installationApproved = [bool]$lock.installationApproved
    reason               = ""
}

# 1. Kiểm tra tồn tại package
if (-not (Test-Path -LiteralPath $PackagePath)) {
    $report["reason"] = "Không tìm thấy tệp gói driver offline tại đường dẫn cục bộ (.local/vendor/...)."
    Write-ResultAndExit -Classification "PACKAGE_MISSING" -ExitCode 2 -Details $report
}

$report["packageExists"] = $true
$actualFileName = [System.IO.Path]::GetFileName($PackagePath)

# 2. Kiểm tra đúng tên file phiên bản đã khóa
if (-not [string]::Equals($actualFileName, $expectedPkgName, [System.StringComparison]::OrdinalIgnoreCase)) {
    $report["reason"] = ("Tên gói '{0}' không khớp với tên gói đã khóa '{1}'." -f $actualFileName, $expectedPkgName)
    Write-ResultAndExit -Classification "VERSION_MISMATCH" -ExitCode 3 -Details $report
}

# 3. Tính SHA-256 và đối chiếu với VERSION.lock.json
$actualHash = (Get-FileHash -LiteralPath $PackagePath -Algorithm SHA256).Hash.ToLowerInvariant()
$report["actualSha256"] = $actualHash

if ([string]::IsNullOrWhiteSpace($expectedSha256) -or ($actualHash -ne $expectedSha256)) {
    $report["sha256Matched"] = $false
    $report["reason"] = "Mã băm SHA-256 của tệp ZIP không khớp với mã băm đã khóa trong VERSION.lock.json."
    Write-ResultAndExit -Classification "HASH_MISMATCH" -ExitCode 4 -Details $report
}
$report["sha256Matched"] = $true

# 4. Giải nén tạm thời ở chế độ chỉ đọc để kiểm tra INF, DLL, CAT
$tempVerifyDir = Join-Path ([System.IO.Path]::GetTempPath()) ("WiredScreen_VddVerify_" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tempVerifyDir | Out-Null

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($PackagePath, $tempVerifyDir)

    $infPath = Join-Path $tempVerifyDir "MttVDD.inf"
    $catPath = Join-Path $tempVerifyDir "MttVDD.cat"
    $dllPath = Join-Path $tempVerifyDir "MttVDD.dll"

    if ((-not (Test-Path -LiteralPath $infPath)) -or (-not (Test-Path -LiteralPath $catPath)) -or (-not (Test-Path -LiteralPath $dllPath))) {
        $report["reason"] = "Gói ZIP thiếu một trong các thành phần bắt buộc (MttVDD.inf, MttVDD.cat, MttVDD.dll)."
        Write-ResultAndExit -Classification "CATALOG_NOT_VERIFIED" -ExitCode 5 -Details $report
    }

    # Kiểm tra phiên bản bên trong MttVDD.inf
    $infContent = Get-Content -LiteralPath $infPath -Raw
    if ($infContent -match "DriverVer\s*=\s*([0-9/]+)\s*,\s*([0-9\.]+)") {
        $infVer = $Matches[2].Trim()
        $report["infDriverVersion"] = $infVer
        $expectedInfVer = [string]$lock.driverVersionInf
        if ((-not [string]::IsNullOrWhiteSpace($expectedInfVer)) -and ($infVer -ne $expectedInfVer)) {
            $report["reason"] = ("DriverVer trong INF ({0}) khác với phiên bản khóa ({1})." -f $infVer, $expectedInfVer)
            Write-ResultAndExit -Classification "VERSION_MISMATCH" -ExitCode 3 -Details $report
        }
        if (-not $infVer.StartsWith($pinnedVersion + ".", [System.StringComparison]::OrdinalIgnoreCase) -and ($infVer -ne $pinnedVersion)) {
            $report["reason"] = ("Phiên bản INF ({0}) không thuộc nhánh phiên bản khóa ({1})." -f $infVer, $pinnedVersion)
            Write-ResultAndExit -Classification "VERSION_MISMATCH" -ExitCode 3 -Details $report
        }
        $report["versionMatched"] = $true
    } else {
        $report["reason"] = "Không đọc được trường DriverVer hợp lệ trong MttVDD.inf."
        Write-ResultAndExit -Classification "VERSION_MISMATCH" -ExitCode 3 -Details $report
    }

    # 5. Kiểm tra chữ ký Authenticode & X509Chain trên MttVDD.cat và MttVDD.dll
    $catSig = Get-AuthenticodeSignature -LiteralPath $catPath
    $dllSig = Get-AuthenticodeSignature -LiteralPath $dllPath

    $report["signatureStatus"] = ("CAT={0}; DLL={1}" -f $catSig.Status, $dllSig.Status)

    if (($catSig.Status -eq "NotSigned") -or ($dllSig.Status -eq "NotSigned") -or ($null -eq $catSig.SignerCertificate) -or ($null -eq $dllSig.SignerCertificate)) {
        $report["signatureSummary"] = $report["signatureStatus"]
        $report["reason"] = "Tệp catalog hoặc DLL không có chữ ký số."
        Write-ResultAndExit -Classification "SIGNATURE_UNKNOWN" -ExitCode 6 -Details $report
    }

    if (($catSig.Status -eq "UnknownError") -or ($dllSig.Status -eq "UnknownError")) {
        $report["signatureSummary"] = $report["signatureStatus"]
        $report["reason"] = "Không thể xác định trạng thái chữ ký số của gói driver."
        Write-ResultAndExit -Classification "SIGNATURE_UNKNOWN" -ExitCode 6 -Details $report
    }

    if (($catSig.Status -ne "Valid") -or ($dllSig.Status -ne "Valid")) {
        $report["signatureSummary"] = $report["signatureStatus"]
        $report["reason"] = ("Chữ ký Authenticode không hợp lệ ({0})." -f $report["signatureStatus"])
        Write-ResultAndExit -Classification "SIGNATURE_INVALID" -ExitCode 7 -Details $report
    }

    $cert = $catSig.SignerCertificate
    $report["publisher"] = $cert.Subject
    $report["issuer"] = $cert.Issuer
    $report["thumbprint"] = $cert.Thumbprint

    $chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
    $chainOk = $chain.Build($cert)
    $report["chainValid"] = $chainOk

    if (-not $chainOk) {
        $report["signatureSummary"] = "Chuỗi chứng thư X509Chain không hợp lệ"
        $report["reason"] = "Không xác thực được chuỗi chứng thư gốc (Certificate Chain) của MttVDD.cat."
        Write-ResultAndExit -Classification "SIGNATURE_INVALID" -ExitCode 7 -Details $report
    }

    if ((-not [string]::IsNullOrWhiteSpace([string]$lock.certificateThumbprint)) -and
        (-not [string]::Equals($cert.Thumbprint, [string]$lock.certificateThumbprint, [System.StringComparison]::OrdinalIgnoreCase))) {
        $report["signatureSummary"] = ("Thumbprint lệch ({0})" -f $cert.Thumbprint)
        $report["reason"] = "Chứng thư ký gói driver khác với chứng thư đã khóa trong VERSION.lock.json."
        Write-ResultAndExit -Classification "SIGNATURE_INVALID" -ExitCode 7 -Details $report
    }

    # Sử dụng thêm SignTool của Windows SDK nếu máy có cài đặt (chính sách /pa phù hợp với UMDF2 user-mode driver)
    $signTool = $null
    if (Test-Path "C:\Program Files (x86)\Windows Kits\10\bin") {
        $foundSt = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin" -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -like "*\x64\signtool.exe" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($null -ne $foundSt) {
            $signTool = $foundSt.FullName
        }
    }

    if ($null -ne $signTool) {
        $report["signToolUsed"] = $true
        & $signTool verify /pa /c $catPath $dllPath *> $null
        if ($LASTEXITCODE -ne 0) {
            $report["signatureSummary"] = "SignTool catalog verify thất bại"
            $report["reason"] = "SignTool xác nhận MttVDD.dll không khớp với danh mục MttVDD.cat."
            Write-ResultAndExit -Classification "CATALOG_NOT_VERIFIED" -ExitCode 5 -Details $report
        }
    }

    $report["signatureSummary"] = ("Valid Authenticode (Thumbprint {0})" -f $cert.Thumbprint)

    # 6. Kiểm tra trực tiếp tư cách thành viên của MttVDD.inf và MttVDD.dll bên trong MttVDD.cat qua WinTrust CryptCAT API
    if (-not ("WiredScreenVddCatInterop" -as [type])) {
        $interopSrc = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

public static class WiredScreenVddCatInterop
{
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CryptCATOpen(string pwszFileName, uint fdwOpenFlags, IntPtr hProv, uint dwPublicVersion, uint dwEncodingType);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATClose(IntPtr hCatalog);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATEnumerateMember(IntPtr hCatalog, IntPtr pPrevMember);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref uint pcbHash, byte[] pbHash, uint dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CRYPTCATMEMBER
    {
        public uint cbStruct;
        public string pwszReferenceTag;
        public string pwszFileName;
        public Guid gSubjectType;
        public uint fdwMemberFlags;
        public IntPtr pIndirectData;
        public uint dwCertVersion;
        public uint dwReserved;
        public IntPtr hReserved;
    }

    public static HashSet<string> GetCatalogMemberTags(string catPath)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr hCat = CryptCATOpen(catPath, 0, IntPtr.Zero, 0, 0);
        if (hCat == IntPtr.Zero || hCat == new IntPtr(-1))
            return tags;
        try
        {
            IntPtr pMem = IntPtr.Zero;
            while ((pMem = CryptCATEnumerateMember(hCat, pMem)) != IntPtr.Zero)
            {
                var m = (CRYPTCATMEMBER)Marshal.PtrToStructure(pMem, typeof(CRYPTCATMEMBER));
                if (!string.IsNullOrWhiteSpace(m.pwszReferenceTag))
                    tags.Add(m.pwszReferenceTag.Trim());
            }
        }
        finally
        {
            CryptCATClose(hCat);
        }
        return tags;
    }

    public static string ComputeCatalogFileHash(string filePath, string alg)
    {
        IntPtr hAdmin;
        if (!CryptCATAdminAcquireContext2(out hAdmin, IntPtr.Zero, alg, IntPtr.Zero, 0))
            return string.Empty;
        try
        {
            using (var fs = File.OpenRead(filePath))
            {
                uint cb = 0;
                CryptCATAdminCalcHashFromFileHandle2(hAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref cb, null, 0);
                if (cb == 0) return string.Empty;
                byte[] buf = new byte[cb];
                if (!CryptCATAdminCalcHashFromFileHandle2(hAdmin, fs.SafeFileHandle.DangerousGetHandle(), ref cb, buf, 0))
                    return string.Empty;
                return BitConverter.ToString(buf).Replace("-", "");
            }
        }
        finally
        {
            CryptCATAdminReleaseContext(hAdmin, 0);
        }
    }
}
"@
        Add-Type -TypeDefinition $interopSrc
    }

    $catTags = [WiredScreenVddCatInterop]::GetCatalogMemberTags($catPath)
    $dllCatSha256 = [WiredScreenVddCatInterop]::ComputeCatalogFileHash($dllPath, "SHA256")
    $infCatSha256 = [WiredScreenVddCatInterop]::ComputeCatalogFileHash($infPath, "SHA256")

    $dllInCat = (-not [string]::IsNullOrWhiteSpace($dllCatSha256)) -and $catTags.Contains($dllCatSha256)
    $infInCat = (-not [string]::IsNullOrWhiteSpace($infCatSha256)) -and $catTags.Contains($infCatSha256)

    if ((-not $dllInCat) -or (-not $infInCat)) {
        $report["catalogVerified"] = $false
        $report["reason"] = ("Tệp MttVDD.dll (InCat={0}) hoặc MttVDD.inf (InCat={1}) không khớp băm thành viên trong MttVDD.cat." -f $dllInCat, $infInCat)
        Write-ResultAndExit -Classification "CATALOG_NOT_VERIFIED" -ExitCode 5 -Details $report
    }

    $report["catalogVerified"] = $true

    # 7. Phân biệt rạch ròi giữa XÁC MINH TÍNH TOÀN VẸN và PHÊ DUYỆT CÀI ĐẶT
    if (-not [bool]$lock.installationApproved) {
        $report["reason"] = "Gói driver khớp 100% SHA-256, chữ ký Authenticode hợp lệ và MttVDD.cat xác thực đầy đủ INF+DLL; tuy nhiên installationApproved=false (Chưa phê duyệt cài đặt / Bị chặn trên máy công ty)."
        Write-ResultAndExit -Classification "REVIEW_REQUIRED" -ExitCode 0 -Details $report
    }

    $report["reason"] = "Gói driver đã xác minh toàn vẹn SHA-256, chữ ký Authenticode, danh mục MttVDD.cat và đã được phê duyệt."
    Write-ResultAndExit -Classification "VERIFIED" -ExitCode 0 -Details $report
}
finally {
    if (Test-Path -LiteralPath $tempVerifyDir) {
        Remove-Item -LiteralPath $tempVerifyDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
