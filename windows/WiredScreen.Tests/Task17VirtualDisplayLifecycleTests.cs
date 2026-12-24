using System.IO;
using WiredScreen.Display.Smart;
using Xunit;

namespace WiredScreen.Tests;

public sealed class Task17VirtualDisplayLifecycleTests
{
    private static VirtualDisplayBinding SampleBinding => new(
        MonitorPath: @"\\?\DISPLAY#MTT1337#1&15ecd195&0&UID256#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
        AdapterPath: @"\\?\ROOT#DISPLAY#0001#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}",
        DriverInstance: @"ROOT\DISPLAY\0001",
        DriverVersion: "11.30.4.434",
        Connector: 0,
        EdidVendor: 0x9436,
        EdidProduct: 0x1337);

    private static VirtualSessionJournalEntry CreateEntry(
        int pid,
        long startTicks,
        DateTimeOffset capturedAt,
        string owner = VirtualDisplaySessionJournal.WiredScreenOwner,
        VirtualSessionJournalStatus status = VirtualSessionJournalStatus.Active,
        bool parked = false) =>
        new(
            SessionId: Guid.NewGuid().ToString("N"),
            HostPid: pid,
            HostProcessStartUtcTicks: startTicks,
            DriverFingerprint: "ROOT\\DISPLAY\\0001|11.30.4.434",
            MonitorIdentity: SampleBinding,
            Ownership: owner,
            PreSessionPathsBase64: "",
            PreSessionModesBase64: "",
            ExpectedPathsBase64: "",
            ExpectedModesBase64: "",
            SessionChanges: ["ActivatedVirtualTarget"],
            RecoveryStatus: status,
            CapturedAtUtc: capturedAt,
            UpdatedAtUtc: capturedAt,
            TimingMayBeSelected: false,
            Parked: parked);

    [Fact]
    public void Journal_WriteReadAndTamperDetection_WorksAtomically()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"ws-journal-{Guid.NewGuid():N}.json");
        try
        {
            var entry = CreateEntry(1234, 999999, DateTimeOffset.UtcNow);
            VirtualDisplaySessionJournal.WriteAtomic(entry, tempPath);

            Assert.True(VirtualDisplaySessionJournal.TryLoad(out var loaded, out var error, tempPath));
            Assert.Null(error);
            Assert.NotNull(loaded);
            Assert.Equal(entry.SessionId, loaded!.SessionId);
            Assert.Equal(entry.DriverFingerprint, loaded.DriverFingerprint);
            Assert.Equal(VirtualDisplaySessionJournal.WiredScreenOwner, loaded.Ownership);

            // Tamper file -> checksum must fail.
            string raw = File.ReadAllText(tempPath);
            File.WriteAllText(tempPath, raw.Replace("1234", "9999"));
            Assert.False(VirtualDisplaySessionJournal.TryLoad(out var tampered, out var tamperErr, tempPath));
            Assert.Null(tampered);
            Assert.NotNull(tamperErr);

            VirtualDisplaySessionJournal.Delete(tempPath);
            Assert.False(VirtualDisplaySessionJournal.Exists(tempPath));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void Journal_DetectsStalePidReuse_AndPowerLossPreReboot()
    {
        var boot = DateTimeOffset.UtcNow.AddHours(-2);

        // Same PID but process start time does NOT match (PID reused by OS) -> RecoverOwnedTarget!
        var pidReused = CreateEntry(Environment.ProcessId, startTicks: 123456789L, capturedAt: boot.AddMinutes(30));
        var decisionPidReuse = VirtualDisplaySessionJournal.EvaluateRecoveryNeed(
            pidReused, boot, isOwnerAlive: (_, _) => false);
        Assert.Equal(JournalRecoveryDecision.RecoverOwnedTarget, decisionPidReuse);

        // Owner still alive with matching PID + start ticks -> OwnerStillRunning (never steal active session!).
        var aliveEntry = CreateEntry(Environment.ProcessId, startTicks: 987654321L, capturedAt: boot.AddMinutes(30));
        Assert.Equal(JournalRecoveryDecision.OwnerStillRunning,
            VirtualDisplaySessionJournal.EvaluateRecoveryNeed(aliveEntry, boot, isOwnerAlive: (_, _) => true));

        // Power loss / reboot simulation: journal captured BEFORE current boot -> PostRebootCheckRequired!
        var preReboot = CreateEntry(1234, startTicks: 111L, capturedAt: boot.AddMinutes(-15));
        Assert.Equal(JournalRecoveryDecision.PostRebootCheckRequired,
            VirtualDisplaySessionJournal.EvaluateRecoveryNeed(preReboot, boot, isOwnerAlive: (_, _) => false));

        // Unowned journal -> CorruptOrUnowned.
        var unowned = CreateEntry(1234, startTicks: 111L, capturedAt: boot.AddMinutes(10), owner: "TwinDesk");
        Assert.Equal(JournalRecoveryDecision.CorruptOrUnowned,
            VirtualDisplaySessionJournal.EvaluateRecoveryNeed(unowned, boot, isOwnerAlive: (_, _) => false));
    }

    [Fact]
    public void Journal_TenCycleStartStop_DoesNotLeaveStaleActiveState()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"ws-10cycle-{Guid.NewGuid():N}.json");
        try
        {
            for (int i = 0; i < 10; i++)
            {
                var active = CreateEntry(Environment.ProcessId, 1000 + i, DateTimeOffset.UtcNow);
                VirtualDisplaySessionJournal.WriteAtomic(active, tempPath);
                Assert.True(VirtualDisplaySessionJournal.Exists(tempPath));

                VirtualDisplaySessionJournal.Delete(tempPath);
                Assert.False(VirtualDisplaySessionJournal.Exists(tempPath));
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void LifecycleUiStates_ReturnExpectedVietnameseLabels()
    {
        Assert.Equal("Chưa cài driver", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.NotInstalled));
        Assert.Equal("Driver đã bị vô hiệu hóa", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.DriverDisabled));
        Assert.Equal("Driver sẵn sàng", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.DriverReady));
        Assert.Equal("Màn hình ảo đang bật", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.Active));
        Assert.Equal("Màn hình ảo đang tắt", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.Inactive));
        Assert.Equal("Đang trình chiếu", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.Streaming));
        Assert.Equal("Ứng dụng khác đang quản lý", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.ManagedByOtherApp));
        Assert.Equal("Phát hiện phiên chưa được dọn dẹp", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.StaleSessionDetected));
        Assert.Equal("Cần khôi phục", VirtualDisplayLifecycleText.Describe(VirtualDisplayUiState.RecoveryRequired));
    }

    [Fact]
    public void LifecycleUiStates_ResolvePriority_IsDeterministic()
    {
        // RecoveryRequired takes top priority
        Assert.Equal(VirtualDisplayUiState.RecoveryRequired,
            VirtualDisplayLifecycleText.Resolve(true, 0, true, true, true, true, true, true));
        // ManagedByOtherApp (TwinDesk) blocks normal active/streaming state
        Assert.Equal(VirtualDisplayUiState.ManagedByOtherApp,
            VirtualDisplayLifecycleText.Resolve(true, 0, true, false, true, true, true, true));
        // Stale session detected before normal ready/active
        Assert.Equal(VirtualDisplayUiState.StaleSessionDetected,
            VirtualDisplayLifecycleText.Resolve(true, 0, false, false, true, false, true, true));
        // Driver missing / disabled
        Assert.Equal(VirtualDisplayUiState.NotInstalled,
            VirtualDisplayLifecycleText.Resolve(false, 0, false, false, false, false, false, false));
        Assert.Equal(VirtualDisplayUiState.DriverDisabled,
            VirtualDisplayLifecycleText.Resolve(true, 22, false, false, false, false, false, false));
        // Normal states
        Assert.Equal(VirtualDisplayUiState.Streaming,
            VirtualDisplayLifecycleText.Resolve(true, 0, false, false, false, true, true, true));
        Assert.Equal(VirtualDisplayUiState.Active,
            VirtualDisplayLifecycleText.Resolve(true, 0, false, false, false, false, true, true));
        Assert.Equal(VirtualDisplayUiState.Inactive,
            VirtualDisplayLifecycleText.Resolve(true, 0, false, false, false, false, true, false));
        Assert.Equal(VirtualDisplayUiState.DriverReady,
            VirtualDisplayLifecycleText.Resolve(true, 0, false, false, false, false, false, false));
    }
}
