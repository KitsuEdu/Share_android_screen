using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class Task08SmartDisplayTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DisplayIdentityService _identityService;
    private readonly DeviceProfileStore _profileStore;
    private readonly SmartSnapshotAndRecoveryService _snapshotService;

    public Task08SmartDisplayTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ws-task08-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _identityService = new DisplayIdentityService(Path.Combine(_tempDir, "bound-display.json"));
        _profileStore = new DeviceProfileStore(Path.Combine(_tempDir, "tablet-profiles.json"));
        _snapshotService = new SmartSnapshotAndRecoveryService(Path.Combine(_tempDir, "snapshots"), "test-machine-fp-001");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static ManagedDisplayInfo MakeDisplay(
        string name,
        string gdi,
        string path,
        bool isPrimary,
        DisplayConnectionState state,
        int x, int y, int w, int h,
        double hz = 60.0,
        string mfg = "DEL",
        ushort prod = 0x1001,
        string? serial = "SN001",
        string connector = "DisplayPort",
        uint targetId = 1,
        bool isVirtual = false,
        IReadOnlyList<DisplayModeInfo>? modes = null)
    {
        return new ManagedDisplayInfo(
            FriendlyName: name,
            GdiDeviceName: gdi,
            MonitorDevicePath: path,
            DeviceInstanceId: path,
            AdapterDevicePath: @"\\?\PCI#NVIDIA",
            AdapterLuid: 1,
            SourceId: targetId,
            TargetId: targetId,
            OutputTechnology: connector == "HDMI" ? 5u : 10u,
            ConnectorTypeName: connector,
            EdidManufacturerId: 0x10AC,
            EdidManufacturerCode: mfg,
            EdidProductCodeId: prod,
            EdidSerial: serial,
            ConnectorInstance: targetId,
            NativeWidth: w > 0 ? w : 1920,
            NativeHeight: h > 0 ? h : 1200,
            PositionX: x,
            PositionY: y,
            Width: w,
            Height: h,
            RefreshRateHz: hz,
            Rotation: DisplayOrientationKind.Landscape,
            DpiScalePercent: 100,
            ScalingMode: 1,
            IsPrimary: isPrimary,
            IsVirtualDisplay: isVirtual,
            TargetAvailable: state != DisplayConnectionState.Disconnected,
            ConnectionState: state,
            IsManagedByWiredScreen: false,
            SupportedModes: modes ?? [new DisplayModeInfo(1920, 1200, 60), new DisplayModeInfo(1280, 800, 60)]);
    }

    private sealed class MockDisplayBackend : IDisplayConfigurationBackend
    {
        public List<ManagedDisplayInfo> Displays { get; set; } = [];
        public Func<DisplayTopologyChangeRequest, (bool, int, string)>? ValidateHandler { get; set; }
        public Func<DisplayTopologyChangeRequest, (bool, int, string)>? ApplyHandler { get; set; }
        public Func<SmartDisplaySnapshot, string?, (bool, int, string)>? RestoreHandler { get; set; }
        public int ValidateCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public int RestoreCalls { get; private set; }

        public IReadOnlyList<ManagedDisplayInfo> QueryAllDisplays() => Displays.ToList();

        public IReadOnlyList<DisplayModeInfo> QuerySupportedModes(ManagedDisplayInfo display) => display.SupportedModes;

        public SmartDisplaySnapshot CaptureSnapshot(DisplaySnapshotKind kind, string machineFingerprint)
        {
            var entries = Displays.Select(d => new SmartSnapshotDisplayEntry(
                d.GdiDeviceName, d.MonitorDevicePath, d.AdapterDevicePath, d.FriendlyName,
                d.EdidManufacturerCode, d.EdidProductCodeId, d.EdidSerial, d.ConnectorTypeName,
                d.ConnectorInstance, d.AdapterLuid, d.SourceId, d.TargetId, d.IsPrimary,
                d.IsVirtualDisplay, d.IsManagedByWiredScreen, d.ConnectionState == DisplayConnectionState.Active,
                d.PositionX, d.PositionY, d.Width, d.Height, d.RefreshRateHz, d.Rotation, d.DpiScalePercent, d.ScalingMode)).ToList();
            var primary = entries.First(e => e.IsActive && e.IsPrimary);
            string fp = SmartDisplaySnapshot.ComputePayloadSha256("2.0", kind, machineFingerprint, "EXTEND", primary.MonitorDevicePath, primary.GdiDeviceName, entries);
            return new SmartDisplaySnapshot("2.0", kind, machineFingerprint, DateTimeOffset.UtcNow, "EXTEND", primary.MonitorDevicePath, primary.GdiDeviceName, entries, fp);
        }

        public (bool Passed, int ErrorCode, string Message) ValidateTopologyChange(DisplayTopologyChangeRequest request)
        {
            ValidateCalls++;
            if (ValidateHandler is not null) return ValidateHandler(request);
            return (true, 0, "Mock validation passed");
        }

        public (bool Succeeded, int ErrorCode, string Message) ApplyTopologyChange(DisplayTopologyChangeRequest request)
        {
            ApplyCalls++;
            if (ApplyHandler is not null) return ApplyHandler(request);
            var idx = Displays.FindIndex(d => d.MonitorDevicePath == request.TargetDisplay.MonitorDevicePath);
            if (idx >= 0)
            {
                var cur = Displays[idx];
                Displays[idx] = cur with
                {
                    ConnectionState = request.EnableTarget ? DisplayConnectionState.Active : DisplayConnectionState.InactiveConnected,
                    GdiDeviceName = request.EnableTarget ? (string.IsNullOrWhiteSpace(cur.GdiDeviceName) ? @"\\.\DISPLAY9" : cur.GdiDeviceName) : string.Empty,
                    Width = request.EnableTarget ? request.TargetWidth : 0,
                    Height = request.EnableTarget ? request.TargetHeight : 0,
                    PositionX = request.EnableTarget ? request.TargetPositionX : 0,
                    PositionY = request.EnableTarget ? request.TargetPositionY : 0,
                    RefreshRateHz = request.TargetRefreshRateHz
                };
            }
            return (true, 0, "Mock apply ok");
        }

        public (bool Succeeded, int ErrorCode, string Message) RestoreFromSnapshot(SmartDisplaySnapshot snapshot, string? targetMonitorPathOnly)
        {
            RestoreCalls++;
            if (RestoreHandler is not null) return RestoreHandler(snapshot, targetMonitorPathOnly);
            var snapTarget = snapshot.Displays.FirstOrDefault(d => d.MonitorDevicePath == targetMonitorPathOnly);
            var idx = Displays.FindIndex(d => d.MonitorDevicePath == targetMonitorPathOnly);
            if (snapTarget is not null && idx >= 0)
            {
                Displays[idx] = Displays[idx] with
                {
                    ConnectionState = snapTarget.IsActive ? DisplayConnectionState.Active : DisplayConnectionState.InactiveConnected,
                    Width = snapTarget.Width,
                    Height = snapTarget.Height,
                    PositionX = snapTarget.PositionX,
                    PositionY = snapTarget.PositionY,
                    RefreshRateHz = snapTarget.RefreshRateHz
                };
            }
            return (true, 0, "Mock restore ok");
        }
    }

    [Fact]
    public void T01_TwoPhysicalMonitors_NoDummyPlug_MatchIsNotFound()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var p2 = MakeDisplay("Side", @"\\.\DISPLAY2", @"\\?\MON2", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, prod: 0x1002, serial: "SN002", targetId: 2);
        var dummy = MakeDisplay("Dummy", @"\\.\DISPLAY3", @"\\?\DUMMY1", false, DisplayConnectionState.Active, 312, 1080, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "DMY1", targetId: 3);
        var binding = _identityService.CreateAndSaveBinding(dummy, true);

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, p2]);
        Assert.Equal(DisplayMatchConfidence.NotFound, res.Confidence);
        Assert.False(res.IsSafeForAutomation);
    }

    [Fact]
    public void T02_TwoPhysicalAndOneActiveDummyPlug_ExactMatch()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY3", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var p2 = MakeDisplay("Side", @"\\.\DISPLAY1", @"\\?\MON2", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, prod: 0x1002, serial: "SN002", targetId: 2);
        var dummy = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY1", false, DisplayConnectionState.Active, 312, 1080, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "DMY1", targetId: 3);
        var binding = _identityService.CreateAndSaveBinding(dummy, true);

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, p2, dummy]);
        Assert.Equal(DisplayMatchConfidence.ExactMatch, res.Confidence);
        Assert.True(res.IsSafeForAutomation);
    }

    [Fact]
    public void T03_DummyPlugInactiveConnected_IsStillMatchedAndSafe()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var dummy = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, serial: "DMY1", targetId: 3);
        var binding = _identityService.CreateAndSaveBinding(dummy, true);

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, dummy]);
        Assert.Equal(DisplayMatchConfidence.ExactMatch, res.Confidence);
        Assert.Equal(DisplayConnectionState.InactiveConnected, res.MatchedDisplay!.ConnectionState);
    }

    [Fact]
    public void T04_DummyPlugUnplugged_ReturnsNotFound()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var dummy = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY1", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "DMY1", targetId: 2);
        var binding = _identityService.CreateAndSaveBinding(dummy, true);
        var disconnected = dummy with { ConnectionState = DisplayConnectionState.Disconnected };

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, disconnected]);
        Assert.Equal(DisplayMatchConfidence.NotFound, res.Confidence);
    }

    [Fact]
    public void T05_TwoIdenticalDummyPlugsSameEdidNoSerial_ReturnsAmbiguous()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var oldDummy = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY_OLD", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: null, targetId: 2);
        var binding = _identityService.CreateAndSaveBinding(oldDummy, true);

        var dA = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY_A", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: null, targetId: 2);
        var dB = MakeDisplay("Dummy", @"\\.\DISPLAY3", @"\\?\DUMMY_B", false, DisplayConnectionState.Active, 3200, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: null, targetId: 3);

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, dA, dB]);
        Assert.Equal(DisplayMatchConfidence.Ambiguous, res.Confidence);
        Assert.False(res.IsSafeForAutomation);
    }

    [Fact]
    public void T06_DummyPlugMovedToDifferentGpuPort_MatchesWithHighConfidence()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var oldDummy = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY_PORT1", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "UNIQUE123", connector: "DisplayPort", targetId: 2);
        var binding = _identityService.CreateAndSaveBinding(oldDummy, true);

        var movedDummy = MakeDisplay("Dummy", @"\\.\DISPLAY4", @"\\?\DUMMY_PORT2", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, serial: "UNIQUE123", connector: "HDMI", targetId: 99);
        var res = DisplayIdentityService.MatchBoundDisplay(binding, [p1, movedDummy]);
        Assert.Equal(DisplayMatchConfidence.HighConfidence, res.Confidence);
        Assert.True(res.IsSafeForAutomation);
    }

    [Fact]
    public void T07_PrimaryMonitorChangedToBoundDisplay_BlocksAutomation()
    {
        var dummy = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY1", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "DMY1", targetId: 2);
        var binding = _identityService.CreateAndSaveBinding(dummy, true);

        var nowPrimary = dummy with { IsPrimary = true };
        var res = DisplayIdentityService.MatchBoundDisplay(binding, [nowPrimary]);
        Assert.Equal(DisplayMatchConfidence.Ambiguous, res.Confidence);
        Assert.False(res.IsSafeForAutomation);
    }

    [Fact]
    public void T08_UnsupportedResolution_SelectsClosestAspectRatioMode()
    {
        var modes = new[] { new DisplayModeInfo(1920, 1080, 60), new DisplayModeInfo(1280, 800, 60), new DisplayModeInfo(1600, 900, 60) };
        var fallback = DeviceProfileStore.SelectBestSupportedMode(2304, 1440, 60, modes);
        Assert.False(fallback.IsExactMatch);
        Assert.Equal(1280, fallback.SelectedMode.Width);
        Assert.Equal(800, fallback.SelectedMode.Height);
    }

    [Fact]
    public void T09_UnsupportedRefreshRate_SelectsSameResClosestHz()
    {
        var modes = new[] { new DisplayModeInfo(1920, 1200, 60), new DisplayModeInfo(1920, 1200, 30) };
        var fallback = DeviceProfileStore.SelectBestSupportedMode(1920, 1200, 90, modes);
        Assert.False(fallback.IsExactMatch);
        Assert.Equal(60, fallback.SelectedMode.RefreshRateHz);
    }

    [Fact]
    public void T10_NegativeMonitorPosition_LeftAndAboveSupportedWithoutOverlap()
    {
        var main = MakeDisplay("Main", @"\\.\DISPLAY3", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080);
        var (lx, ly) = DisplayPositionCalculator.ComputeTargetPosition(DisplayPositionPreset.LeftOfReference, 1280, 800, main, [main]);
        Assert.Equal(-1280, lx);
        Assert.Equal(0, ly);

        var (ax, ay) = DisplayPositionCalculator.ComputeTargetPosition(DisplayPositionPreset.AboveReference, 1280, 800, main, [main]);
        Assert.Equal(0, ax);
        Assert.Equal(-800, ay);
    }

    [Fact]
    public async Task T11_ValidationFails_DoesNotApply()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1], ValidateHandler = _ => (false, 87, "Invalid config") };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        var res = await mgr.ActivateForStreamingAsync(prof);
        Assert.False(res.Succeeded);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task T12_ApplyFails_ClearsMarkerAndReportsError()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1], ApplyHandler = _ => (false, 5, "Access denied") };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        var res = await mgr.ActivateForStreamingAsync(prof);
        Assert.False(res.Succeeded);
        Assert.Equal("APPLY_FAILED", res.StatusCode);
        Assert.Null(_snapshotService.LoadPendingCrashRecoveryMarker());
    }

    [Fact]
    public async Task T13_RollbackSucceeds_WhenPostApplyVerificationDetectsMissingTarget()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1], ApplyHandler = _ => (true, 0, "Pretend ok without activating") };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        var res = await mgr.ActivateForStreamingAsync(prof);
        Assert.False(res.Succeeded);
        Assert.True(res.RollbackAttempted);
        Assert.True(res.RollbackSucceeded);
        Assert.Equal("ROLLED_BACK", res.StatusCode);
    }

    [Fact]
    public async Task T14_RollbackFails_SetsFaultedState()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend
        {
            Displays = [p1, d1],
            ApplyHandler = _ => (true, 0, "No-op"),
            RestoreHandler = (_, _) => (false, 31, "GPU error")
        };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        var res = await mgr.ActivateForStreamingAsync(prof);
        Assert.Equal("ROLLBACK_FAILED", res.StatusCode);
        Assert.Equal(DisplayLifecycleState.Faulted, mgr.State);
    }

    [Fact]
    public void T15_CorruptedSnapshotChecksum_IsRejectedAndDoesNotOverwriteGoodBackup()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080);
        var backend = new MockDisplayBackend { Displays = [p1] };
        var goodSnap = backend.CaptureSnapshot(DisplaySnapshotKind.PreSession, _snapshotService.MachineFingerprint);
        Assert.True(_snapshotService.TrySaveSnapshotAtomic(goodSnap, out _, out _));

        var badSnap = goodSnap with { PayloadSha256 = "000000deadbeef" };
        Assert.False(_snapshotService.TrySaveSnapshotAtomic(badSnap, out _, out _));
        var reloaded = _snapshotService.LoadSnapshot(DisplaySnapshotKind.PreSession);
        Assert.Equal(goodSnap.PayloadSha256, reloaded!.PayloadSha256);
    }

    [Fact]
    public void T16_ExternalTopologyChange_DetectedAndBlocksBlindRestore()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080);
        var p2 = MakeDisplay("Side", @"\\.\DISPLAY2", @"\\?\MON2", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, prod: 0x1002, serial: "SN2", targetId: 2);
        var backend = new MockDisplayBackend { Displays = [p1, p2] };
        var snap = backend.CaptureSnapshot(DisplaySnapshotKind.PreSession, _snapshotService.MachineFingerprint);

        var p2Moved = p2 with { PositionX = 1920, PositionY = 0 };
        var diffs = SmartSnapshotAndRecoveryService.DetectExternalPhysicalChanges(snap, [p1, p2Moved], managedTargetFingerprint: null);
        Assert.NotEmpty(diffs);
    }

    [Fact]
    public void T17_T18_UsbDisconnectGracePeriod_AndReconnectCancelsDisable()
    {
        var backend = new MockDisplayBackend();
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(true, DisplayStopPolicy.DisableDummyPlug, 15, true);

        mgr.HandleUsbDisconnected(policy);
        Assert.Equal(DisplayLifecycleState.WaitingUsbGracePeriod, mgr.State);

        mgr.HandleUsbReconnected();
        Assert.Equal(DisplayLifecycleState.Streaming, mgr.State);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task T19_RapidStartStop_RemainsConsistentAndClean()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        for (int i = 0; i < 3; i++)
        {
            var a = await mgr.ActivateForStreamingAsync(prof);
            Assert.True(a.Succeeded);
            var s = await mgr.HandleStopStreamingAsync(prof.Lifecycle);
            Assert.True(s.Succeeded);
            Assert.Equal(DisplayLifecycleState.Idle, mgr.State);
        }
    }

    [Fact]
    public void T20_CrashRecoveryMarker_TracksProcessIdentityProperly()
    {
        var marker = _snapshotService.WriteCrashRecoveryMarker("snap.json", "fp123", "Test");
        Assert.True(SmartSnapshotAndRecoveryService.IsMarkerProcessStillAlive(marker));

        var deadMarker = marker with { HostProcessId = 99999999 };
        Assert.False(SmartSnapshotAndRecoveryService.IsMarkerProcessStillAlive(deadMarker));
        _snapshotService.ClearCrashRecoveryMarker();
        Assert.Null(_snapshotService.LoadPendingCrashRecoveryMarker());
    }

    [Fact]
    public void T21_TabletProfileSwitch_DistinguishesTwoTabletsSameModel_AndPreservesCustomizations()
    {
        var t1 = _profileStore.GetOrCreateProfile("SM-X510", "SERIAL_A", 2304, 1440, 90);
        var t2 = _profileStore.GetOrCreateProfile("SM-X510", "SERIAL_B", 2304, 1440, 90);
        Assert.NotEqual(t1.DeviceProfileId, t2.DeviceProfileId);

        _profileStore.SaveCustomizedProfile(t1 with { CustomName = "My Work Tab" });
        var reloadedT1 = _profileStore.GetOrCreateProfile("SM-X510", "SERIAL_A", 2304, 1440, 90);
        Assert.Equal("My Work Tab", reloadedT1.CustomName);
        Assert.True(reloadedT1.IsUserCustomized);
    }

    [Fact]
    public void T22_DuplicateMonitorIdentity_BlocksAutoSelection()
    {
        var d1 = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\SAME", false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "SAME", targetId: 2);
        var d2 = MakeDisplay("Dummy", @"\\.\DISPLAY3", @"\\?\SAME", false, DisplayConnectionState.Active, 3200, 0, 1280, 800, mfg: "DMP", prod: 0x9001, serial: "SAME", targetId: 3);
        var binding = _identityService.CreateAndSaveBinding(d1, true);

        var res = DisplayIdentityService.MatchBoundDisplay(binding, [d1, d2]);
        Assert.Equal(DisplayMatchConfidence.Ambiguous, res.Confidence);
        Assert.False(res.IsSafeForAutomation);
    }

    [Fact]
    public void T23_PhysicalMonitorsRemainUnchangedInDiffPreview()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY3", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var p2 = MakeDisplay("Side", @"\\.\DISPLAY1", @"\\?\MON2", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, prod: 0x1002, serial: "SN2", targetId: 2);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 3);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, p2, d1] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);

        var plan = mgr.BuildActivationPlan(enableTarget: true);
        Assert.All(plan.Diffs.Where(x => !x.IsManagedTarget), d => Assert.False(d.WillChange));
        Assert.True(plan.Diffs.Single(x => x.IsManagedTarget).WillChange);
    }

    [Fact]
    public void T24_PrimaryMonitorCannotBeBoundOrDisabled()
    {
        var primary = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080);
        Assert.False(DisplayIdentityService.CanBindDisplay(primary, out string reason));
        Assert.Contains("Primary Monitor", reason);
    }

    [Fact]
    public async Task T25_DisplayAlreadyActiveBeforeOpen_NoNeedlessReApply()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", @"\\.\DISPLAY2", @"\\?\DUMMY1", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with
        {
            Display = prof.Display with { PreferredPosition = DisplayPositionPreset.RememberCurrent },
            Lifecycle = prof.Lifecycle with { AutoManageDisplay = true }
        };

        var res = await mgr.ActivateForStreamingAsync(prof);
        Assert.True(res.Succeeded);
        Assert.Equal("ALREADY_ACTIVE", res.StatusCode);
        Assert.Equal(0, backend.ApplyCalls);
    }

    [Fact]
    public async Task T26_DisplayInactiveBeforeOpen_ActivatedOnStartAndRestoredOnStop()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        var act = await mgr.ActivateForStreamingAsync(prof);
        Assert.True(act.Succeeded);
        Assert.Equal(DisplayConnectionState.Active, backend.Displays[1].ConnectionState);

        var stop = await mgr.HandleStopStreamingAsync(prof.Lifecycle);
        Assert.True(stop.Succeeded);
        Assert.Equal(DisplayConnectionState.InactiveConnected, backend.Displays[1].ConnectionState);
    }

    [Fact]
    public async Task T27_StreamingInitFailureAfterActivation_RollsBackTopology()
    {
        var p1 = MakeDisplay("Main", @"\\.\DISPLAY1", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var d1 = MakeDisplay("Dummy", string.Empty, @"\\?\DUMMY1", false, DisplayConnectionState.InactiveConnected, 0, 0, 0, 0, mfg: "DMP", prod: 0x9001, targetId: 2);
        _identityService.CreateAndSaveBinding(d1, true);
        var backend = new MockDisplayBackend { Displays = [p1, d1] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with { Lifecycle = prof.Lifecycle with { AutoManageDisplay = true } };

        Assert.True((await mgr.ActivateForStreamingAsync(prof)).Succeeded);
        var rb = await mgr.NotifyStreamingStartupFailedAsync();
        Assert.True(rb.RollbackSucceeded);
        Assert.Equal(DisplayConnectionState.InactiveConnected, backend.Displays[1].ConnectionState);
    }

    [Fact]
    public void T28_ThreeMonitorNegativeCoordinates_NoOverlapAndSharedEdge()
    {
        var primary = MakeDisplay("Primary", @"\\.\DISPLAY3", @"\\?\M3", true, DisplayConnectionState.Active, 0, 0, 1920, 1080);
        var left = MakeDisplay("Left", @"\\.\DISPLAY1", @"\\?\M1", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080);
        var (tx, ty) = DisplayPositionCalculator.ComputeTargetPosition(DisplayPositionPreset.CenteredBelowReference, 1280, 800, primary, [primary, left]);

        Assert.Equal(320, tx);
        Assert.Equal(1080, ty);
        Assert.False(DisplayPositionCalculator.OverlapsAny(tx, ty, 1280, 800, [primary, left]));
        Assert.True(DisplayPositionCalculator.TouchesEdge(tx, ty, 1280, 800, [primary, left]));
    }

    [Fact]
    public void T29_NoSufficientMonitorIdentity_IdentifiedProperly()
    {
        var empty = MakeDisplay("Unknown", @"\\.\DISPLAY9", string.Empty, false, DisplayConnectionState.Active, 1920, 0, 1280, 800, mfg: string.Empty, prod: 0, serial: null);
        Assert.False(DisplayIdentityService.HasSufficientIdentity(empty));
    }

    [Fact]
    public void T30_AndroidResumePolicy_KeepGracePeriodActiveAndDoNotInstantDisable()
    {
        var backend = new MockDisplayBackend();
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(true, DisplayStopPolicy.RestorePreSession, 15, false);

        // Android Home / Surface recreation -> does NOT call HandleUsbDisconnected immediately;
        // even if transport reconnects briefly, grace period prevents teardown.
        mgr.HandleUsbDisconnected(policy);
        Assert.Equal(DisplayLifecycleState.WaitingUsbGracePeriod, mgr.State);
        Assert.Equal(0, backend.RestoreCalls);
        mgr.HandleUsbReconnected();
        Assert.Equal(DisplayLifecycleState.Streaming, mgr.State);
    }

    [Fact]
    public async Task T31_FullLifecycleDryRun_CoversABC_StrictFallback_AndBlocksSilentRelaxedApply()
    {
        var p1 = MakeDisplay("Mi Monitor", @"\\.\DISPLAY3", @"\\?\MON1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, targetId: 1);
        var p2 = MakeDisplay("LG IPS FULLHD", @"\\.\DISPLAY1", @"\\?\MON2", false, DisplayConnectionState.Active, -1920, 0, 1920, 1080, prod: 0x1002, serial: "SN2", targetId: 2);
        var dummy = MakeDisplay("UGREEN", @"\\.\DISPLAY2", @"\\?\UGREEN", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, mfg: "UGR", prod: 0xC775, serial: "U1", targetId: 3);
        _identityService.CreateAndSaveBinding(dummy, true);

        var backend = new MockDisplayBackend { Displays = [p1, p2, dummy] };
        using var mgr = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var prof = _profileStore.GetOrCreateProfile("SM-X510", "S1", 2304, 1440, 90);
        prof = prof with
        {
            Display = prof.Display with { PreferredPosition = DisplayPositionPreset.RememberCurrent },
            Lifecycle = prof.Lifecycle with { AutoManageDisplay = true, StopPolicy = DisplayStopPolicy.DisableDummyPlug, DisablePolicyConfirmedByUser = true }
        };

        DisplayLifecycleFullDryRunReport report = mgr.BuildFullLifecycleDryRunReport(
            profile: prof,
            positionOverride: DisplayPositionPreset.RememberCurrent,
            stopPolicyOverride: DisplayStopPolicy.DisableDummyPlug,
            selectedUiBitrateBps: 25_000_000);

        Assert.True(report.ScenarioAStart.NativeValidationPassed);
        Assert.True(report.ScenarioBStop.NativeValidationPassed);
        Assert.True(report.ScenarioCRestart.NativeValidationPassed);
        Assert.True(report.InactiveIdentityResolvable);
        Assert.Contains("25 Mbps", report.ProfileSyncNote);
        Assert.Contains("20 Mbps", report.ProfileSyncNote);
        Assert.Equal(0, backend.ApplyCalls);

        // Nếu chỉ validate OK khi SDC_ALLOW_CHANGES thì ActivateForStreamingAsync phải chặn không tự nới lỏng!
        var strictFailBackend = new MockStrictFailBackend([p1, p2, dummy]);
        using var strictMgr = new SmartDisplayLifecycleManager(strictFailBackend, _identityService, _snapshotService);
        var blocked = await strictMgr.ActivateForStreamingAsync(prof);
        Assert.False(blocked.Succeeded);
        Assert.Equal("STRICT_VALIDATION_REQUIRED", blocked.StatusCode);
        Assert.Equal(0, strictFailBackend.ApplyCalls);
    }

    private sealed class MockStrictFailBackend : IDisplayConfigurationBackend
    {
        private readonly List<ManagedDisplayInfo> _displays;
        public int ApplyCalls { get; private set; }
        public MockStrictFailBackend(List<ManagedDisplayInfo> d) => _displays = d;
        public IReadOnlyList<ManagedDisplayInfo> QueryAllDisplays() => _displays;
        public IReadOnlyList<DisplayModeInfo> QuerySupportedModes(ManagedDisplayInfo display) => display.SupportedModes;
        public SmartDisplaySnapshot CaptureSnapshot(DisplaySnapshotKind kind, string fp) => throw new NotSupportedException();
        public (bool, int, string) ValidateTopologyChangeStrict(DisplayTopologyChangeRequest request) => (false, 87, "Strict failed");
        public (bool, int, string) ValidateTopologyChange(DisplayTopologyChangeRequest request) => (true, 0, "AllowChanges ok");
        public (bool, int, string) ApplyTopologyChange(DisplayTopologyChangeRequest request) { ApplyCalls++; return (true, 0, "ok"); }
        public (bool, int, string) RestoreFromSnapshot(SmartDisplaySnapshot snapshot, string? targetMonitorPathOnly) => (true, 0, "ok");
    }
}
