using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class Task08BHotfixTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DisplayIdentityService _identityService;
    private readonly DeviceProfileStore _profileStore;
    private readonly SmartSnapshotAndRecoveryService _snapshotService;

    public Task08BHotfixTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ws-task08b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _identityService = new DisplayIdentityService(Path.Combine(_tempDir, "bound-display.json"));
        _profileStore = new DeviceProfileStore(Path.Combine(_tempDir, "tablet-profiles.json"));
        _snapshotService = new SmartSnapshotAndRecoveryService(Path.Combine(_tempDir, "snapshots"), "fp-08b-test");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static ManagedDisplayInfo Make(
        string name,
        string gdi,
        string path,
        bool isPrimary,
        DisplayConnectionState state,
        int x, int y, int w, int h,
        string mfg = "UGR",
        ushort prod = 0xC775,
        string? serial = "UID4358",
        uint targetId = 2)
    {
        return new ManagedDisplayInfo(
            FriendlyName: name,
            GdiDeviceName: gdi,
            MonitorDevicePath: path,
            DeviceInstanceId: path,
            AdapterDevicePath: @"\\?\PCI#NV",
            AdapterLuid: 1,
            SourceId: targetId,
            TargetId: targetId,
            OutputTechnology: 4,
            ConnectorTypeName: "DVI",
            EdidManufacturerId: 0xF254,
            EdidManufacturerCode: mfg,
            EdidProductCodeId: prod,
            EdidSerial: serial,
            ConnectorInstance: targetId,
            NativeWidth: 1920,
            NativeHeight: 1200,
            PositionX: x,
            PositionY: y,
            Width: w,
            Height: h,
            RefreshRateHz: 60,
            Rotation: DisplayOrientationKind.Landscape,
            DpiScalePercent: 100,
            ScalingMode: 1,
            IsPrimary: isPrimary,
            IsVirtualDisplay: false,
            TargetAvailable: state != DisplayConnectionState.Disconnected,
            ConnectionState: state,
            IsManagedByWiredScreen: false,
            SupportedModes: [new DisplayModeInfo(1920, 1200, 60)]);
    }

    private sealed class FakeBackend : IDisplayConfigurationBackend
    {
        public List<ManagedDisplayInfo> Displays { get; set; } = [];
        public int ApplyCalls { get; private set; }
        public Func<DisplayTopologyChangeRequest, (bool, int, string)>? ApplyOverride { get; set; }

        public IReadOnlyList<ManagedDisplayInfo> QueryAllDisplays() => Displays.ToList();
        public IReadOnlyList<DisplayModeInfo> QuerySupportedModes(ManagedDisplayInfo d) => d.SupportedModes;

        public SmartDisplaySnapshot CaptureSnapshot(DisplaySnapshotKind kind, string fp)
        {
            var entries = Displays.Select(d => new SmartSnapshotDisplayEntry(
                d.GdiDeviceName, d.MonitorDevicePath, d.AdapterDevicePath, d.FriendlyName,
                d.EdidManufacturerCode, d.EdidProductCodeId, d.EdidSerial, d.ConnectorTypeName,
                d.ConnectorInstance, d.AdapterLuid, d.SourceId, d.TargetId, d.IsPrimary,
                d.IsVirtualDisplay, d.IsManagedByWiredScreen, d.ConnectionState == DisplayConnectionState.Active,
                d.PositionX, d.PositionY, d.Width, d.Height, d.RefreshRateHz, d.Rotation, d.DpiScalePercent, d.ScalingMode)).ToList();
            var primary = entries.First(e => e.IsActive && e.IsPrimary);
            string hash = SmartDisplaySnapshot.ComputePayloadSha256("2.0", kind, fp, "EXTEND", primary.MonitorDevicePath, primary.GdiDeviceName, entries);
            return new SmartDisplaySnapshot("2.0", kind, fp, DateTimeOffset.UtcNow, "EXTEND", primary.MonitorDevicePath, primary.GdiDeviceName, entries, hash);
        }

        public (bool, int, string) ValidateTopologyChange(DisplayTopologyChangeRequest r) => (true, 0, "ok");
        public (bool, int, string) ValidateTopologyChangeStrict(DisplayTopologyChangeRequest r) => (true, 0, "strict ok");

        public (bool, int, string) ApplyTopologyChange(DisplayTopologyChangeRequest r)
        {
            ApplyCalls++;
            if (ApplyOverride is not null) return ApplyOverride(r);
            int idx = Displays.FindIndex(d => d.MonitorDevicePath == r.TargetDisplay.MonitorDevicePath);
            if (idx >= 0)
            {
                Displays[idx] = Displays[idx] with
                {
                    ConnectionState = r.EnableTarget ? DisplayConnectionState.Active : DisplayConnectionState.InactiveConnected,
                    GdiDeviceName = r.EnableTarget ? Displays[idx].GdiDeviceName : string.Empty,
                    Width = r.EnableTarget ? r.TargetWidth : 0,
                    Height = r.EnableTarget ? r.TargetHeight : 0
                };
            }
            return (true, 0, "applied");
        }

        public (bool, int, string) RestoreFromSnapshot(SmartDisplaySnapshot s, string? path) => (true, 0, "restored");
    }

    [Fact]
    public async Task H01_CloseWithDisableDummyPlug_WhenAlreadyActiveBeforeStart_StillDisablesTargetAndVerifiesPhysical()
    {
        var main = Make("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MI", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI1", 1);
        var side = Make("LG IPS FULLHD", @"\\.\DISPLAY1", @"\\?\LG", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, "GSM", 0x5AB8, "LG1", 2);
        var ugreen = Make("UGREEN", @"\\.\DISPLAY2", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);
        _identityService.CreateAndSaveBinding(ugreen, true);
        _snapshotService.WriteCrashRecoveryMarker("pre.json", ugreen.ComputeFingerprintSha256(), "Streaming activation");

        var backend = new FakeBackend { Displays = [main, side, ugreen] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(AutoManageDisplay: true, StopPolicy: DisplayStopPolicy.DisableDummyPlug, DisconnectGracePeriodSeconds: 15, DisablePolicyConfirmedByUser: true);

        // Chú ý: KHÔNG gọi ActivateForStreamingAsync trước (mô phỏng UGREEN đã Active sẵn từ trước khi mở app!)
        var res = await mgr.HandleAppExitAsync(policy);

        Assert.True(res.Succeeded);
        Assert.Equal("DISABLED_DUMMY", res.StatusCode);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(DisplayConnectionState.InactiveConnected, backend.Displays[2].ConnectionState);
        Assert.Equal(DisplayConnectionState.Active, backend.Displays[0].ConnectionState);
        Assert.Equal(DisplayConnectionState.Active, backend.Displays[1].ConnectionState);
        Assert.Null(_snapshotService.LoadPendingCrashRecoveryMarker());
    }

    [Fact]
    public async Task H02_DisableDummyPlug_WhenVerificationStillShowsActive_KeepsRecoveryMarkerAndReportsFailure()
    {
        var main = Make("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MI", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI1", 1);
        var ugreen = Make("UGREEN", @"\\.\DISPLAY2", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);
        _identityService.CreateAndSaveBinding(ugreen, true);
        _snapshotService.WriteCrashRecoveryMarker("pre.json", ugreen.ComputeFingerprintSha256(), "Streaming activation");

        // Fake Apply trả ok=true nhưng không thực sự tắt UGREEN
        var backend = new FakeBackend { Displays = [main, ugreen], ApplyOverride = _ => (true, 0, "no-op") };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(true, DisplayStopPolicy.DisableDummyPlug, 15, true);

        var res = await mgr.HandleAppExitAsync(policy);
        Assert.False(res.Succeeded);
        Assert.Equal("DISABLE_VERIFY_FAILED", res.StatusCode);
        Assert.NotNull(_snapshotService.LoadPendingCrashRecoveryMarker());
    }

    [Fact]
    public async Task H03_DoubleExit_IsIdempotent_AndDoesNotReApplyAfterAlreadyInactive()
    {
        var main = Make("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MI", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI1", 1);
        var ugreen = Make("UGREEN", @"\\.\DISPLAY2", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);
        _identityService.CreateAndSaveBinding(ugreen, true);
        var backend = new FakeBackend { Displays = [main, ugreen] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(true, DisplayStopPolicy.DisableDummyPlug, 15, true);

        var r1 = await mgr.HandleAppExitAsync(policy);
        var r2 = await mgr.HandleAppExitAsync(policy);
        Assert.True(r1.Succeeded);
        Assert.True(r2.Succeeded);
        Assert.Equal("ALREADY_INACTIVE", r2.StatusCode);
        Assert.Equal(1, backend.ApplyCalls);
    }

    [Fact]
    public void H04_DisplayIdChanged_FromDISPLAY2ToDISPLAY4_StillMatchesUgreenAndNotReassignedPhysical()
    {
        var oldUgreen = Make("UGREEN", @"\\.\DISPLAY2", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);
        var binding = _identityService.CreateAndSaveBinding(oldUgreen, true);

        // Windows gán lại DISPLAY2 cho LG IPS FULLHD và cấp DISPLAY4 cho UGREEN!
        var main = Make("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MI", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI1", 1);
        var lgNowDisplay2 = Make("LG IPS FULLHD", @"\\.\DISPLAY2", @"\\?\LG", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, "GSM", 0x5AB8, "LG1", 2);
        var ugreenNowDisplay4 = Make("UGREEN", @"\\.\DISPLAY4", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);

        var match = DisplayIdentityService.MatchBoundDisplay(binding, [main, lgNowDisplay2, ugreenNowDisplay4]);
        Assert.Equal(DisplayMatchConfidence.ExactMatch, match.Confidence);
        Assert.Equal(@"\\.\DISPLAY4", match.MatchedDisplay!.GdiDeviceName);
        Assert.Equal("UGREEN", match.MatchedDisplay.FriendlyName);
    }

    [Fact]
    public void H05_MissingDummyPlug_NeverFallsBackToPrimaryOrPhysical()
    {
        var ugreen = Make("UGREEN", @"\\.\DISPLAY2", @"\\?\UGR", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR1", 3);
        var binding = _identityService.CreateAndSaveBinding(ugreen, true);
        var main = Make("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MI", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI1", 1);
        var lg = Make("LG IPS FULLHD", @"\\.\DISPLAY1", @"\\?\LG", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, "GSM", 0x5AB8, "LG1", 2);

        var match = DisplayIdentityService.MatchBoundDisplay(binding, [main, lg]);
        Assert.Equal(DisplayMatchConfidence.NotFound, match.Confidence);
        Assert.Null(match.MatchedDisplay);
        Assert.False(match.IsSafeForAutomation);
    }

    [Fact]
    public void H06_PersistentSettings_AutoManageAndDisablePolicySurviveStoreReload()
    {
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "SER123", 2304, 1440, 90);
        var updated = prof with
        {
            Lifecycle = prof.Lifecycle with
            {
                AutoManageDisplay = true,
                StopPolicy = DisplayStopPolicy.DisableDummyPlug,
                DisablePolicyConfirmedByUser = true
            }
        };
        _profileStore.SaveCustomizedProfile(updated);

        var reloadedStore = new DeviceProfileStore(_profileStore.ProfilesFilePath);
        var loaded = reloadedStore.GetAllProfiles().Single();
        Assert.True(loaded.Lifecycle.AutoManageDisplay);
        Assert.Equal(DisplayStopPolicy.DisableDummyPlug, loaded.Lifecycle.StopPolicy);
        Assert.True(loaded.Lifecycle.DisablePolicyConfirmedByUser);
    }

    [Fact]
    public void H07_LifecycleFileLogger_WritesDiagnosticEntrySafely()
    {
        DisplayLifecycleFileLogger.Write("TEST", "Task08BLoggerCheck=OK");
        Assert.True(File.Exists(DisplayLifecycleFileLogger.LogFilePath));
    }
}
