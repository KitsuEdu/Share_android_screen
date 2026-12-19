using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.Tests;

public sealed class Task09StateManagementTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DisplayIdentityService _identityService;
    private readonly SmartSnapshotAndRecoveryService _snapshotService;

    public Task09StateManagementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ws-task09-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _identityService = new DisplayIdentityService(Path.Combine(_tempDir, "bound-display.json"));
        _snapshotService = new SmartSnapshotAndRecoveryService(Path.Combine(_tempDir, "snapshots"), "task09-test-machine");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class SimpleMockBackend : IDisplayConfigurationBackend
    {
        public List<ManagedDisplayInfo> Displays { get; set; } = [];
        public int ApplyCalls { get; private set; }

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

        public (bool Passed, int ErrorCode, string Message) ValidateTopologyChange(DisplayTopologyChangeRequest request) =>
            (true, 0, "OK");

        public (bool Passed, int ErrorCode, string Message) ValidateTopologyChangeStrict(DisplayTopologyChangeRequest request) =>
            (true, 0, "OK");

        public (bool StrictPassed, int StrictError, bool AllowChangesPassed, int AllowChangesError, string Message) ValidateRestartFromInactiveSimulation(DisplayTopologyChangeRequest request) =>
            (true, 0, true, 0, "OK");

        public (bool Succeeded, int ErrorCode, string Message) ApplyTopologyChange(DisplayTopologyChangeRequest request)
        {
            ApplyCalls++;
            for (int i = 0; i < Displays.Count; i++)
            {
                if (string.Equals(Displays[i].MonitorDevicePath, request.TargetDisplay.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))
                {
                    Displays[i] = Displays[i] with
                    {
                        ConnectionState = request.EnableTarget ? DisplayConnectionState.Active : DisplayConnectionState.InactiveConnected,
                        GdiDeviceName = request.EnableTarget ? (string.IsNullOrEmpty(Displays[i].GdiDeviceName) ? @"\\.\DISPLAY9" : Displays[i].GdiDeviceName) : string.Empty,
                        Width = request.EnableTarget ? request.TargetWidth : 0,
                        Height = request.EnableTarget ? request.TargetHeight : 0,
                    };
                }
            }
            return (true, 0, "Applied");
        }

        public (bool Succeeded, int ErrorCode, string Message) RestoreFromSnapshot(SmartDisplaySnapshot snapshot, string? targetMonitorPathOnly) =>
            (true, 0, "Restored");
    }

    private static ManagedDisplayInfo MakeDisplay(string name, string gdi, string path, bool primary, DisplayConnectionState state, int x, int y, int w, int h, string mfg, ushort prod, string serial, uint targetId) =>
        new(
            FriendlyName: name,
            GdiDeviceName: gdi,
            MonitorDevicePath: path,
            DeviceInstanceId: path,
            AdapterDevicePath: @"\\?\PCI#GPU",
            AdapterLuid: 1,
            SourceId: targetId,
            TargetId: targetId,
            OutputTechnology: 4u,
            ConnectorTypeName: "DVI",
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
            RefreshRateHz: 60.0,
            Rotation: DisplayOrientationKind.Landscape,
            DpiScalePercent: 100,
            ScalingMode: 1,
            IsPrimary: primary,
            IsVirtualDisplay: false,
            TargetAvailable: true,
            ConnectionState: state,
            IsManagedByWiredScreen: false,
            SupportedModes: [new DisplayModeInfo(1920, 1200, 60), new DisplayModeInfo(1280, 800, 60)]);

    private (SmartDisplayLifecycleManager Manager, SimpleMockBackend Backend, DisplayLifecyclePolicy Policy) SetupManager(bool autoManage = true)
    {
        var primary = MakeDisplay("Mi Monitor", @"\\.\DISPLAY1", @"\\?\DISPLAY#XMI#1", true, DisplayConnectionState.Active, 0, 0, 1920, 1080, "XMI", 0x23C3, "MI01", 1);
        var dummy = MakeDisplay("UGREEN", @"\\.\DISPLAY2", @"\\?\DISPLAY#UGR#2", false, DisplayConnectionState.Active, 0, 1080, 1920, 1200, "UGR", 0xC775, "UGR01", 2);
        var backend = new SimpleMockBackend { Displays = [primary, dummy] };
        _identityService.CreateAndSaveBinding(dummy, true);
        var manager = new SmartDisplayLifecycleManager(backend, _identityService, _snapshotService);
        var policy = new DisplayLifecyclePolicy(
            AutoManageDisplay: autoManage,
            StopPolicy: DisplayStopPolicy.DisableDummyPlug,
            DisconnectGracePeriodSeconds: 1,
            DisablePolicyConfirmedByUser: true);
        return (manager, backend, policy);
    }

    [Fact]
    public async Task GracePeriod_TicksDown_AndFiresExpiredExactlyOnce()
    {
        var (manager, _, policy) = SetupManager();
        var ticks = new List<int>();
        var expiredCount = 0;
        var expiredTcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);

        manager.GraceCountdownUpdated += (_, args) => ticks.Add(args.RemainingSeconds);
        manager.GracePeriodExpired += (_, gen) =>
        {
            Interlocked.Increment(ref expiredCount);
            expiredTcs.TrySetResult(gen);
        };

        manager.HandleUsbDisconnected(policy);
        long expiredGen = await expiredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Task.Delay(250);
        Assert.Equal(1, expiredCount);
        Assert.Equal(manager.CurrentGraceGeneration, expiredGen);
        Assert.Equal(0, manager.GraceRemainingSeconds);
        Assert.Contains(0, ticks);
        Assert.DoesNotContain(ticks, t => t < 0);
    }

    [Fact]
    public async Task UsbReconnect_BeforeExpiry_CancelsGraceTimer_AndNeverExpires()
    {
        var (manager, _, _) = SetupManager();
        var policy = new DisplayLifecyclePolicy(
            AutoManageDisplay: true,
            StopPolicy: DisplayStopPolicy.DisableDummyPlug,
            DisconnectGracePeriodSeconds: 2,
            DisablePolicyConfirmedByUser: true);

        bool expired = false;
        manager.GracePeriodExpired += (_, _) => expired = true;

        manager.HandleUsbDisconnected(policy);
        long initialGen = manager.CurrentGraceGeneration;
        await Task.Delay(400);

        manager.HandleUsbReconnected();
        Assert.True(manager.CurrentGraceGeneration > initialGen);
        Assert.Equal(0, manager.GraceRemainingSeconds);
        Assert.Equal(DisplayLifecycleState.Streaming, manager.State);

        await Task.Delay(2300);
        Assert.False(expired);
    }

    [Fact]
    public async Task CancelGracePeriod_IsIdempotent_AndAdvancesGenerationToken()
    {
        var (manager, _, _) = SetupManager();
        var policy = new DisplayLifecyclePolicy(
            AutoManageDisplay: true,
            StopPolicy: DisplayStopPolicy.DisableDummyPlug,
            DisconnectGracePeriodSeconds: 3,
            DisablePolicyConfirmedByUser: true);

        bool expired = false;
        manager.GracePeriodExpired += (_, _) => expired = true;

        manager.HandleUsbDisconnected(policy);
        long gen1 = manager.CurrentGraceGeneration;

        manager.CancelGracePeriod();
        long gen2 = manager.CurrentGraceGeneration;
        manager.CancelGracePeriod();
        long gen3 = manager.CurrentGraceGeneration;

        Assert.True(gen2 > gen1);
        Assert.True(gen3 >= gen2);
        Assert.Equal(0, manager.GraceRemainingSeconds);

        await Task.Delay(500);
        Assert.False(expired);
    }

    [Fact]
    public async Task DuplicateDisconnect_DoesNotCreateParallelGraceTimers()
    {
        var (manager, _, policy) = SetupManager();
        int expiredCount = 0;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        manager.GracePeriodExpired += (_, _) =>
        {
            Interlocked.Increment(ref expiredCount);
            tcs.TrySetResult();
        };

        manager.HandleUsbDisconnected(policy);
        long genAfterFirst = manager.CurrentGraceGeneration;

        // Second call during active grace countdown should not start a second timer
        manager.HandleUsbDisconnected(policy);
        Assert.Equal(genAfterFirst, manager.CurrentGraceGeneration);

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(350);
        Assert.Equal(1, expiredCount);
    }

    [Fact]
    public async Task AppExitDuringGracePeriod_CancelsTimer_AndDisablesDummyPlugOnce()
    {
        var (manager, backend, _) = SetupManager();
        var policy = new DisplayLifecyclePolicy(
            AutoManageDisplay: true,
            StopPolicy: DisplayStopPolicy.DisableDummyPlug,
            DisconnectGracePeriodSeconds: 5,
            DisablePolicyConfirmedByUser: true);

        bool expired = false;
        manager.GracePeriodExpired += (_, _) => expired = true;

        manager.HandleUsbDisconnected(policy);
        await Task.Delay(200);

        DisplayTopologyOpResult result = await manager.HandleAppExitAsync(policy);
        Assert.True(result.Succeeded);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(DisplayConnectionState.InactiveConnected, backend.Displays[1].ConnectionState);

        await Task.Delay(600);
        Assert.False(expired);
    }

    [Fact]
    public async Task AutoManageOff_StillCountsDownAndExpires_SoUiNeverHangs()
    {
        var (manager, _, policy) = SetupManager(autoManage: false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.GracePeriodExpired += (_, _) => tcs.TrySetResult(true);

        manager.HandleUsbDisconnected(policy);
        bool fired = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fired);
    }
}
