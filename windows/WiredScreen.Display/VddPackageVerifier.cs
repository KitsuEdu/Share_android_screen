using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Kiểm tra tính toàn vẹn của gói Virtual Display Driver đã khóa (<c>VERSION.lock.json</c>) hoàn toàn ở chế độ chỉ đọc:
/// - Đối chiếu tên gói và SHA-256 thực tế.
/// - Đối chiếu phiên bản <c>DriverVer</c> trong <c>MttVDD.inf</c>.
/// - Xác thực chữ ký Authenticode X.509 (<c>WinVerifyTrust</c> + <c>X509Chain</c> + Thumbprint) trên <c>MttVDD.cat</c> và <c>MttVDD.dll</c>.
/// - Xác thực băm thành viên mật mã của <c>MttVDD.inf</c> và <c>MttVDD.dll</c> bên trong danh mục <c>MttVDD.cat</c> qua <c>CryptCAT*</c>.
/// - Phân biệt rõ giữa <see cref="VddPackageVerificationResult.ReviewRequired"/> (toàn vẹn đạt nhưng <c>installationApproved=false</c>)
///   và <see cref="VddPackageVerificationResult.Verified"/> (chỉ khi đã phê duyệt).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VddPackageVerifier
{
    private readonly string _lockFilePath;
    private readonly string? _customPackagePath;

    public string LockFilePath => _lockFilePath;

    public VddPackageVerifier(string? lockFilePath = null, string? customPackagePath = null)
    {
        _lockFilePath = string.IsNullOrWhiteSpace(lockFilePath)
            ? ResolveDefaultLockFilePath()
            : lockFilePath;
        _customPackagePath = customPackagePath;
    }

    public static string ResolveDefaultLockFilePath()
    {
        string? repoRoot = DisplayTopologySnapshotService.TryFindRepoRoot();
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            return Path.Combine(repoRoot, "third-party", "virtual-display-driver", "VERSION.lock.json");
        }

        return Path.Combine(AppContext.BaseDirectory, "third-party", "virtual-display-driver", "VERSION.lock.json");
    }

    public static string ResolveDefaultPackagePath(string pinnedVersion, string packageName)
    {
        string? repoRoot = DisplayTopologySnapshotService.TryFindRepoRoot();
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            return Path.Combine(repoRoot, ".local", "vendor", "virtual-display-driver", pinnedVersion, "package", packageName);
        }

        return Path.Combine(AppContext.BaseDirectory, ".local", "vendor", "virtual-display-driver", pinnedVersion, "package", packageName);
    }

    public VddPackageVerificationReport VerifyPackage(string? packagePathOverride = null)
    {
        if (!File.Exists(_lockFilePath))
        {
            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.PackageMissing,
                PinnedVersion: "UNKNOWN",
                PinnedCommit: string.Empty,
                ExpectedPackageName: string.Empty,
                ExpectedSha256: string.Empty,
                ActualSha256: null,
                InfDriverVersion: null,
                Publisher: null,
                CertificateThumbprint: null,
                PackageExists: false,
                Sha256Matched: false,
                SignatureValid: false,
                CatalogVerified: false,
                InstallationApproved: false,
                NamedPipeControlApproved: false,
                Reason: $"Không tìm thấy tệp khóa phiên bản VERSION.lock.json tại '{_lockFilePath}'.",
                KnownIssues: Array.Empty<string>(),
                RequiredConditions: Array.Empty<string>());
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_lockFilePath));
        JsonElement root = doc.RootElement;

        string pinnedVersion = GetStr(root, "version", "26.12.3");
        string pinnedCommit = GetStr(root, "commit", string.Empty);
        string expectedPkgName = GetStr(root, "packageName", "VirtualDisplayDriver-x64.Driver.Only.zip");
        string expectedSha256 = GetStr(root, "sha256", string.Empty).ToLowerInvariant();
        string expectedInfVer = GetStr(root, "driverVersionInf", string.Empty);
        string expectedThumbprint = GetStr(root, "certificateThumbprint", string.Empty);
        bool installationApproved = GetBool(root, "installationApproved", false);
        bool namedPipeApproved = GetBool(root, "namedPipeControlApproved", false);
        IReadOnlyList<string> knownIssues = GetStringList(root, "knownIssues");
        IReadOnlyList<string> requiredConditions = GetStringList(root, "requiredConditions");

        string targetPkgPath = !string.IsNullOrWhiteSpace(packagePathOverride)
            ? packagePathOverride
            : (!string.IsNullOrWhiteSpace(_customPackagePath)
                ? _customPackagePath
                : ResolveDefaultPackagePath(pinnedVersion, expectedPkgName));

        if (!File.Exists(targetPkgPath))
        {
            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.PackageMissing,
                PinnedVersion: pinnedVersion,
                PinnedCommit: pinnedCommit,
                ExpectedPackageName: expectedPkgName,
                ExpectedSha256: expectedSha256,
                ActualSha256: null,
                InfDriverVersion: null,
                Publisher: null,
                CertificateThumbprint: null,
                PackageExists: false,
                Sha256Matched: false,
                SignatureValid: false,
                CatalogVerified: false,
                InstallationApproved: installationApproved,
                NamedPipeControlApproved: namedPipeApproved,
                Reason: "Chưa có gói driver offline trong thư mục cục bộ (.local/vendor/virtual-display-driver/...).",
                KnownIssues: knownIssues,
                RequiredConditions: requiredConditions);
        }

        string actualFileName = Path.GetFileName(targetPkgPath);
        if (!string.Equals(actualFileName, expectedPkgName, StringComparison.OrdinalIgnoreCase))
        {
            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.VersionMismatch,
                PinnedVersion: pinnedVersion,
                PinnedCommit: pinnedCommit,
                ExpectedPackageName: expectedPkgName,
                ExpectedSha256: expectedSha256,
                ActualSha256: null,
                InfDriverVersion: null,
                Publisher: null,
                CertificateThumbprint: null,
                PackageExists: true,
                Sha256Matched: false,
                SignatureValid: false,
                CatalogVerified: false,
                InstallationApproved: installationApproved,
                NamedPipeControlApproved: namedPipeApproved,
                Reason: $"Tên tệp '{actualFileName}' không khớp với tên gói đã khóa '{expectedPkgName}'.",
                KnownIssues: knownIssues,
                RequiredConditions: requiredConditions);
        }

        string actualSha256 = ComputeFileSha256Hex(targetPkgPath);
        if (string.IsNullOrWhiteSpace(expectedSha256) || !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.HashMismatch,
                PinnedVersion: pinnedVersion,
                PinnedCommit: pinnedCommit,
                ExpectedPackageName: expectedPkgName,
                ExpectedSha256: expectedSha256,
                ActualSha256: actualSha256,
                InfDriverVersion: null,
                Publisher: null,
                CertificateThumbprint: null,
                PackageExists: true,
                Sha256Matched: false,
                SignatureValid: false,
                CatalogVerified: false,
                InstallationApproved: installationApproved,
                NamedPipeControlApproved: namedPipeApproved,
                Reason: "Mã băm SHA-256 của gói driver không khớp với mã băm đã khóa trong VERSION.lock.json.",
                KnownIssues: knownIssues,
                RequiredConditions: requiredConditions);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"WiredScreen_VddVerify_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            ZipFile.ExtractToDirectory(targetPkgPath, tempDir);
            string infPath = Path.Combine(tempDir, "MttVDD.inf");
            string catPath = Path.Combine(tempDir, "MttVDD.cat");
            string dllPath = Path.Combine(tempDir, "MttVDD.dll");

            if (!File.Exists(infPath) || !File.Exists(catPath) || !File.Exists(dllPath))
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.CatalogNotVerified,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: null,
                    Publisher: null,
                    CertificateThumbprint: null,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: false,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Gói ZIP thiếu tệp bắt buộc (MttVDD.inf, MttVDD.cat hoặc MttVDD.dll).",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            string infText = File.ReadAllText(infPath);
            Match verMatch = Regex.Match(infText, @"DriverVer\s*=\s*([0-9/]+)\s*,\s*([0-9\.]+)", RegexOptions.IgnoreCase);
            if (!verMatch.Success)
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.VersionMismatch,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: null,
                    Publisher: null,
                    CertificateThumbprint: null,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: false,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Không tìm thấy trường DriverVer hợp lệ trong MttVDD.inf.",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            string infVer = verMatch.Groups[2].Value.Trim();
            if ((!string.IsNullOrWhiteSpace(expectedInfVer) && !string.Equals(infVer, expectedInfVer, StringComparison.OrdinalIgnoreCase)) ||
                (!infVer.StartsWith(pinnedVersion + ".", StringComparison.OrdinalIgnoreCase) && !string.Equals(infVer, pinnedVersion, StringComparison.OrdinalIgnoreCase)))
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.VersionMismatch,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: infVer,
                    Publisher: null,
                    CertificateThumbprint: null,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: false,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: $"DriverVer trong INF ({infVer}) không khớp với phiên bản đã khóa ({expectedInfVer}).",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            // Kiểm tra chữ ký Authenticode (WinVerifyTrust + X509Certificate2) trên MttVDD.cat và MttVDD.dll
            var catTrust = VerifyAuthenticodeFile(catPath);
            var dllTrust = VerifyAuthenticodeFile(dllPath);

            if (catTrust.IsUnsigned || dllTrust.IsUnsigned)
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.SignatureUnknown,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: infVer,
                    Publisher: catTrust.Subject,
                    CertificateThumbprint: catTrust.Thumbprint,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: false,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Tệp catalog hoặc DLL không có chữ ký Authenticode.",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            if (!catTrust.IsValid || !dllTrust.IsValid ||
                (!string.IsNullOrWhiteSpace(expectedThumbprint) &&
                 !string.Equals(catTrust.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase)))
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.SignatureInvalid,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: infVer,
                    Publisher: catTrust.Subject,
                    CertificateThumbprint: catTrust.Thumbprint,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: false,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Chữ ký Authenticode hoặc Thumbprint chứng thư số không khớp với chứng thư đã khóa.",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            // Kiểm tra băm thành viên trong MttVDD.cat
            HashSet<string> catMemberTags = GetCatalogMemberTags(catPath);
            string dllCatHash = ComputeCatalogFileHash(dllPath, "SHA256");
            string infCatHash = ComputeCatalogFileHash(infPath, "SHA256");

            bool catalogOk = !string.IsNullOrWhiteSpace(dllCatHash) &&
                             !string.IsNullOrWhiteSpace(infCatHash) &&
                             catMemberTags.Contains(dllCatHash) &&
                             catMemberTags.Contains(infCatHash);

            if (!catalogOk)
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.CatalogNotVerified,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: infVer,
                    Publisher: catTrust.Subject,
                    CertificateThumbprint: catTrust.Thumbprint,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: true,
                    CatalogVerified: false,
                    InstallationApproved: installationApproved,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Tệp MttVDD.dll hoặc MttVDD.inf không khớp băm thành viên bên trong MttVDD.cat.",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            if (!installationApproved)
            {
                return new VddPackageVerificationReport(
                    Classification: VddPackageVerificationResult.ReviewRequired,
                    PinnedVersion: pinnedVersion,
                    PinnedCommit: pinnedCommit,
                    ExpectedPackageName: expectedPkgName,
                    ExpectedSha256: expectedSha256,
                    ActualSha256: actualSha256,
                    InfDriverVersion: infVer,
                    Publisher: catTrust.Subject,
                    CertificateThumbprint: catTrust.Thumbprint,
                    PackageExists: true,
                    Sha256Matched: true,
                    SignatureValid: true,
                    CatalogVerified: true,
                    InstallationApproved: false,
                    NamedPipeControlApproved: namedPipeApproved,
                    Reason: "Đã xác minh khớp 100% SHA-256, chữ ký Authenticode (SignPath Foundation) và danh mục MttVDD.cat; nhưng installationApproved=false (Chưa phê duyệt cài đặt).",
                    KnownIssues: knownIssues,
                    RequiredConditions: requiredConditions);
            }

            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.Verified,
                PinnedVersion: pinnedVersion,
                PinnedCommit: pinnedCommit,
                ExpectedPackageName: expectedPkgName,
                ExpectedSha256: expectedSha256,
                ActualSha256: actualSha256,
                InfDriverVersion: infVer,
                Publisher: catTrust.Subject,
                CertificateThumbprint: catTrust.Thumbprint,
                PackageExists: true,
                Sha256Matched: true,
                SignatureValid: true,
                CatalogVerified: true,
                InstallationApproved: true,
                NamedPipeControlApproved: namedPipeApproved,
                Reason: "Gói driver đã xác minh toàn vẹn SHA-256, chữ ký số, catalog và đã được phê duyệt.",
                KnownIssues: knownIssues,
                RequiredConditions: requiredConditions);
        }
        catch (InvalidDataException)
        {
            return new VddPackageVerificationReport(
                Classification: VddPackageVerificationResult.CatalogNotVerified,
                PinnedVersion: pinnedVersion,
                PinnedCommit: pinnedCommit,
                ExpectedPackageName: expectedPkgName,
                ExpectedSha256: expectedSha256,
                ActualSha256: actualSha256,
                InfDriverVersion: null,
                Publisher: null,
                CertificateThumbprint: null,
                PackageExists: true,
                Sha256Matched: true,
                SignatureValid: false,
                CatalogVerified: false,
                InstallationApproved: installationApproved,
                NamedPipeControlApproved: namedPipeApproved,
                Reason: "Tệp ZIP không thể giải nén để kiểm tra catalog.",
                KnownIssues: knownIssues,
                RequiredConditions: requiredConditions);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup contention
            }
        }
    }

    internal static bool VerifyInstalledCatalog(string catalog, string inf, string dll)
    {
        var trust = VerifyAuthenticodeFile(catalog);
        if (!trust.IsValid || trust.Subject?.Contains("O=SignPath Foundation", StringComparison.Ordinal) != true)
            return false;

        var members = GetCatalogMemberTags(catalog);
        return members.Contains(ComputeCatalogFileHash(inf, "SHA256")) &&
               members.Contains(ComputeCatalogFileHash(dll, "SHA256"));
    }

    internal static string ComputeFileSha256Hex(string filePath)
    {
        using FileStream fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static (bool IsValid, bool IsUnsigned, string? Subject, string? Thumbprint) VerifyAuthenticodeFile(string filePath)
    {
        string? subject = null;
        string? thumbprint = null;
        bool chainOk = false;

        try
        {
            X509Certificate certRaw = X509Certificate.CreateFromSignedFile(filePath);
            using var cert2 = new X509Certificate2(certRaw);
            subject = cert2.Subject;
            thumbprint = cert2.Thumbprint;

            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chainOk = chain.Build(cert2);
        }
        catch (CryptographicException)
        {
            return (false, true, null, null);
        }

        int trustResult = VerifyEmbeddedWinTrust(filePath);
        const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
        if (trustResult == TRUST_E_NOSIGNATURE)
        {
            return (false, true, subject, thumbprint);
        }

        return (trustResult == 0 && chainOk, false, subject, thumbprint);
    }

    private static int VerifyEmbeddedWinTrust(string filePath)
    {
        IntPtr filePtr = Marshal.StringToCoTaskMemUni(filePath);
        IntPtr fileInfoPtr = IntPtr.Zero;
        try
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePtr,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            var trustData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE (100% offline capable)
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 0,          // WTD_STATEACTION_IGNORE
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = IntPtr.Zero,
                dwProvFlags = 0x00000010,   // WTD_CACHE_ONLY_URL_RETRIEVAL
                dwUIContext = 0
            };

            Guid actionGenericVerifyV2 = new("00aac56b-cd44-11d0-8cc2-00c04fc295ee");
            return WinVerifyTrust(new IntPtr(-1), ref actionGenericVerifyV2, ref trustData);
        }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(fileInfoPtr);
            }

            if (filePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(filePtr);
            }
        }
    }

    private static HashSet<string> GetCatalogMemberTags(string catPath)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr hCat = CryptCATOpen(catPath, 0, IntPtr.Zero, 0, 0);
        if (hCat == IntPtr.Zero || hCat == new IntPtr(-1))
        {
            return tags;
        }

        try
        {
            IntPtr pMember = IntPtr.Zero;
            while ((pMember = CryptCATEnumerateMember(hCat, pMember)) != IntPtr.Zero)
            {
                CRYPTCATMEMBER member = Marshal.PtrToStructure<CRYPTCATMEMBER>(pMember);
                if (!string.IsNullOrWhiteSpace(member.pwszReferenceTag))
                {
                    tags.Add(member.pwszReferenceTag.Trim());
                }
            }
        }
        finally
        {
            CryptCATClose(hCat);
        }

        return tags;
    }

    private static string ComputeCatalogFileHash(string filePath, string alg)
    {
        if (!CryptCATAdminAcquireContext2(out IntPtr hAdmin, IntPtr.Zero, alg, IntPtr.Zero, 0))
        {
            return string.Empty;
        }

        try
        {
            using FileStream fs = File.OpenRead(filePath);
            IntPtr hFile = fs.SafeFileHandle.DangerousGetHandle();
            uint cb = 0;
            CryptCATAdminCalcHashFromFileHandle2(hAdmin, hFile, ref cb, null, 0);
            if (cb == 0)
            {
                return string.Empty;
            }

            byte[] buffer = new byte[cb];
            if (!CryptCATAdminCalcHashFromFileHandle2(hAdmin, hFile, ref cb, buffer, 0))
            {
                return string.Empty;
            }

            return Convert.ToHexString(buffer);
        }
        finally
        {
            CryptCATAdminReleaseContext(hAdmin, 0);
        }
    }

    private static string GetStr(JsonElement el, string prop, string fallback) =>
        el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? fallback)
            : fallback;

    private static bool GetBool(JsonElement el, string prop, bool fallback) =>
        el.TryGetProperty(prop, out JsonElement v) && (v.ValueKind is JsonValueKind.True or JsonValueKind.False)
            ? v.GetBoolean()
            : fallback;

    private static IReadOnlyList<string> GetStringList(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                list.Add(item.GetString()!);
            }
        }

        return list;
    }

    #region WinTrust & CryptCAT Interop

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [In] ref Guid pgActionID, [In] ref WINTRUST_DATA pWVTData);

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
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref uint pcbHash, byte[]? pbHash, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
    }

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

    #endregion
}
