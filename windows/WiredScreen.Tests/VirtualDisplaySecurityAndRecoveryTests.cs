using System.Runtime.Versioning;
using System.Text;
using WiredScreen.Core.Models;
using WiredScreen.Display;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class VirtualDisplaySecurityAndRecoveryTests
{
    [Fact]
    public void VirtualDisplayProvider_WhenDriverNotInstalled_ReportsHonestUninstalledStatus_AndDisablesPipeControl()
    {
        var provider = new VirtualDisplayProvider();
        VirtualDriverStatus status = provider.InspectDriverStatus();

        Assert.False(status.IsControlPipeReachable);
        Assert.Equal("26.12.3", status.PinnedVersion);
        Assert.False(status.InstallationApproved);

        if (!status.IsDriverInstalled)
        {
            IReadOnlyList<DisplaySourceDescriptor> sources = provider.GetSources();
            Assert.Single(sources);
            Assert.Equal(DisplaySourceKind.VirtualDisplay, sources[0].Kind);
            Assert.False(sources[0].IsAvailable);

            DisplayOperationResult enableRes = provider.EnableVirtualDisplay(1340, 800, 60, dryRun: true);
            Assert.False(enableRes.Succeeded);
            Assert.Equal("DRIVER_NOT_INSTALLED", enableRes.StatusCode);
        }
    }

    [Fact]
    public void VddPackageVerifier_OnPinnedLocalPackage_VerifiesIntegrityAndCatalog_AndGatesOnUnapprovedFlag()
    {
        var verifier = new VddPackageVerifier();
        string defaultPkgPath = VddPackageVerifier.ResolveDefaultPackagePath("26.12.3", "VirtualDisplayDriver-x64.Driver.Only.zip");

        Assert.True(File.Exists(verifier.LockFilePath), $"Lock file phải tồn tại tại {verifier.LockFilePath}");
        if (!File.Exists(defaultPkgPath))
        {
            // Nếu chạy trên máy clone mới chưa chép .local/vendor, phải báo chính xác PackageMissing
            VddPackageVerificationReport missingRep = verifier.VerifyPackage();
            Assert.Equal(VddPackageVerificationResult.PackageMissing, missingRep.Classification);
            return;
        }

        VddPackageVerificationReport report = verifier.VerifyPackage();
        Assert.True(report.PackageExists);
        Assert.Equal("26.12.3", report.PinnedVersion);
        Assert.Equal("baae153a41ab5f2fae47a29268456116ecc12599", report.PinnedCommit);
        Assert.True(report.Sha256Matched);
        Assert.Equal("9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066", report.ActualSha256);
        Assert.Equal("26.12.3.103", report.InfDriverVersion);
        Assert.True(report.SignatureValid);
        Assert.True(report.CatalogVerified);
        Assert.False(report.InstallationApproved);
        Assert.False(report.NamedPipeControlApproved);
        Assert.Equal(VddPackageVerificationResult.ReviewRequired, report.Classification);
    }

    [Fact]
    public void VddPackageVerifier_DetectsMissingPackage_VersionMismatch_AndHashMismatch()
    {
        var verifier = new VddPackageVerifier();
        string tempDir = Path.Combine(Path.GetTempPath(), $"WiredScreen_TestPkg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Trường hợp thiếu package
            string missingPath = Path.Combine(tempDir, "VirtualDisplayDriver-x64.Driver.Only.zip");
            VddPackageVerificationReport missingReport = verifier.VerifyPackage(missingPath);
            Assert.Equal(VddPackageVerificationResult.PackageMissing, missingReport.Classification);
            Assert.False(missingReport.PackageExists);

            // 2. Trường hợp sai tên/phiên bản gói
            string wrongNamePath = Path.Combine(tempDir, "VirtualDisplayDriver-x64.FloatingLatest.zip");
            File.WriteAllBytes(wrongNamePath, "synthetic-test-payload"u8.ToArray());
            VddPackageVerificationReport wrongVerReport = verifier.VerifyPackage(wrongNamePath);
            Assert.Equal(VddPackageVerificationResult.VersionMismatch, wrongVerReport.Classification);

            // 3. Trường hợp đúng tên nhưng sai mã băm SHA-256
            File.WriteAllBytes(missingPath, "tampered-zip-binary-content"u8.ToArray());
            VddPackageVerificationReport hashMismatchReport = verifier.VerifyPackage(missingPath);
            Assert.Equal(VddPackageVerificationResult.HashMismatch, hashMismatchReport.Classification);
            Assert.False(hashMismatchReport.Sha256Matched);
            Assert.NotEqual(hashMismatchReport.ExpectedSha256, hashMismatchReport.ActualSha256);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void VddPackageVerifier_WhenInstallationApprovedInCustomLock_ReturnsVerifiedOnlyIfPackageIntact()
    {
        var baseVerifier = new VddPackageVerifier();
        string defaultPkgPath = VddPackageVerifier.ResolveDefaultPackagePath("26.12.3", "VirtualDisplayDriver-x64.Driver.Only.zip");
        if (!File.Exists(defaultPkgPath))
        {
            return;
        }

        string tempLockPath = Path.Combine(Path.GetTempPath(), $"WiredScreen_ApprovedLock_{Guid.NewGuid():N}.json");
        try
        {
            string lockJson = File.ReadAllText(baseVerifier.LockFilePath, Encoding.UTF8)
                .Replace("\"installationApproved\": false", "\"installationApproved\": true");
            File.WriteAllText(tempLockPath, lockJson, Encoding.UTF8);

            var approvedVerifier = new VddPackageVerifier(lockFilePath: tempLockPath, customPackagePath: defaultPkgPath);
            VddPackageVerificationReport report = approvedVerifier.VerifyPackage();

            Assert.Equal(VddPackageVerificationResult.Verified, report.Classification);
            Assert.True(report.InstallationApproved);
            Assert.True(report.CatalogVerified);
        }
        finally
        {
            if (File.Exists(tempLockPath))
            {
                File.Delete(tempLockPath);
            }
        }
    }

    [Fact]
    public void DisplayTopologySnapshotService_CapturesRealPhysicalMonitors_ValidatesSameMachine_BlocksCrossMachine_AndDryRunsRecovery()
    {
        string tempSnapDir = Path.Combine(Path.GetTempPath(), $"WiredScreen_TestSnap_{Guid.NewGuid():N}");
        try
        {
            var service = new DisplayTopologySnapshotService(snapshotDirectory: tempSnapDir);
            DisplayTopologySnapshot liveSnap = service.CaptureCurrentTopology();

            Assert.True(liveSnap.PhysicalDisplayCount >= 1);
            Assert.Equal(0, liveSnap.VirtualDisplayCount);
            Assert.False(string.IsNullOrWhiteSpace(liveSnap.PrimaryGdiDeviceName));

            string savedFile = service.SaveDisplaySnapshot(snapshotOverride: liveSnap);
            Assert.True(File.Exists(savedFile));

            DisplayTopologySnapshot? loaded = service.LoadSnapshot(savedFile);
            Assert.NotNull(loaded);
            Assert.True(service.ValidateDisplaySnapshot(loaded, out _));

            // Kiểm tra khôi phục Dry-Run khi topology hiện tại khớp 100%
            DisplayOperationResult cleanRes = service.RestoreDisplayConfiguration(loaded, dryRun: true, currentOverride: liveSnap);
            Assert.True(cleanRes.Succeeded);
            Assert.True(cleanRes.WasDryRun);
            Assert.Equal("ALREADY_CLEAN", cleanRes.StatusCode);

            // Mô phỏng có thêm 1 màn hình ảo mồ côi (Orphan Virtual Display) ngoài phiên streaming
            var simulatedDisplays = new List<DisplayTopologyPathSnapshot>(liveSnap.Displays)
            {
                new(
                    GdiDeviceName: @"\\.\DISPLAY_SIM_VDD",
                    MonitorDevicePath: @"\\?\DISPLAY#MttVDD#1&2345",
                    AdapterDevicePath: @"Root\MttVDD",
                    MonitorFriendlyName: "Virtual Display Driver",
                    AdapterLuid: 99999,
                    SourceId: 2,
                    TargetId: 2,
                    IsPrimary: false,
                    IsVirtualDisplay: true,
                    IsManagedByWiredScreen: true,
                    PositionX: 1920,
                    PositionY: 0,
                    Width: 1340,
                    Height: 800,
                    RefreshRateHz: 60,
                    Orientation: DisplayOrientationKind.Landscape,
                    DpiScalePercent: 100)
            };

            DisplayTopologySnapshot simulatedWithOrphan = liveSnap with
            {
                TotalActiveDisplayCount = simulatedDisplays.Count,
                VirtualDisplayCount = 1,
                Displays = simulatedDisplays
            };

            IReadOnlyList<DisplayTopologyPathSnapshot> orphans = service.DetectOrphanVirtualDisplay(simulatedWithOrphan, isWiredScreenActivelyStreamingVirtual: false);
            Assert.Single(orphans);

            DisplayOperationResult dryRunPlan = service.RestoreDisplayConfiguration(loaded, dryRun: true, currentOverride: simulatedWithOrphan);
            Assert.True(dryRunPlan.Succeeded);
            Assert.True(dryRunPlan.WasDryRun);
            Assert.Equal("DRY_RUN_READY", dryRunPlan.StatusCode);
            Assert.Contains(dryRunPlan.PlannedActions, a => a.Contains("MttVDD", StringComparison.OrdinalIgnoreCase));

            // Chặn tuyệt đối việc áp dụng snapshot từ máy công ty lên máy ở nhà (Cross-machine protection)
            DisplayTopologySnapshot foreignMachineSnap = liveSnap with
            {
                MachineFingerprintSha256 = "0000000000000000000000000000000000000000000000000000000000000000"
            };

            Assert.False(service.ValidateDisplaySnapshot(foreignMachineSnap, out string crossMachineErr));
            Assert.Contains("máy tính khác", crossMachineErr, StringComparison.OrdinalIgnoreCase);

            DisplayOperationResult blockedRestore = service.RestoreDisplayConfiguration(foreignMachineSnap, dryRun: true, currentOverride: liveSnap);
            Assert.False(blockedRestore.Succeeded);
            Assert.Equal("INVALID_SNAPSHOT", blockedRestore.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempSnapDir))
            {
                Directory.Delete(tempSnapDir, recursive: true);
            }
        }
    }

    [Fact]
    public void GenerateTabA9VddSettingsXml_ProducesMinimalSafeSdrConfig_WithFallbacksAndDisabledPipeLogs()
    {
        string xml = VirtualDisplayProvider.GenerateTabA9VddSettingsXml(monitorCount: 1);

        Assert.Contains("<count>1</count>", xml);
        Assert.Contains("<width>1340</width>", xml);
        Assert.Contains("<height>800</height>", xml);
        Assert.Contains("<width>1280</width>", xml);
        Assert.Contains("<height>720</height>", xml);
        Assert.Contains("<SendLogsThroughPipe>false</SendLogsThroughPipe>", xml);
        Assert.Contains("<HDRPlus>false</HDRPlus>", xml);
        Assert.Contains("<SDR10bit>false</SDR10bit>", xml);
        Assert.Contains("<D3D12SwapChain>false</D3D12SwapChain>", xml);
    }

    [Fact]
    public void ExistingPhysicalMonitors_Level3AndLevel4_RemainIntactAndProtectedFromVirtualResolutionChanges()
    {
        var existingProvider = new ExistingDisplayProvider();
        IReadOnlyList<DisplaySourceDescriptor> physicalMonitors = existingProvider.GetSources();

        Assert.NotEmpty(physicalMonitors);
        DisplaySourceDescriptor primary = physicalMonitors.First(m => m.IsPrimary);
        Assert.Equal(DisplaySourceKind.PhysicalMonitor, primary.Kind);

        // Xác nhận bảo vệ cứng: không bao giờ cho phép gọi ConfigureResolution hoặc ConfigureDisplayPosition lên màn hình vật lý
        var vddProvider = new VirtualDisplayProvider();
        DisplayOperationResult blockedResChange = vddProvider.ConfigureResolution(primary.DeviceName, 1280, 720, 60, dryRun: true);
        Assert.False(blockedResChange.Succeeded);
        Assert.Equal("PHYSICAL_DISPLAY_PROTECTED", blockedResChange.StatusCode);

        DisplayOperationResult blockedPosChange = vddProvider.ConfigureDisplayPosition(primary.DeviceName, 500, 0, dryRun: true);
        Assert.False(blockedPosChange.Succeeded);
        Assert.Equal("PHYSICAL_DISPLAY_PROTECTED", blockedPosChange.StatusCode);
    }
}
