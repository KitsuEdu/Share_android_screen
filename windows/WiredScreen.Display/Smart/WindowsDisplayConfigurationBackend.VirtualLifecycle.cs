using System.Diagnostics;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public sealed record VirtualLifecycleActionResult(bool Ok, string Message, bool ChangedTopology = false);

public sealed partial class WindowsDisplayConfigurationBackend
{
    public bool HasStaleSessionJournal(out JournalRecoveryDecision decision, out VirtualSessionJournalEntry? entry)
    {
        decision = JournalRecoveryDecision.None;
        entry = null;
        if (!VirtualDisplaySessionJournal.TryLoad(out entry, out _))
            return false;
        decision = VirtualDisplaySessionJournal.EvaluateRecoveryNeed(
            entry, VirtualDisplaySessionJournal.GetCurrentWindowsBootUtc());
        return decision is JournalRecoveryDecision.RecoverOwnedTarget or JournalRecoveryDecision.PostRebootCheckRequired;
    }

    public VirtualLifecycleActionResult EnableVirtualDisplay(VirtualDisplayBinding binding)
    {
        lock (VirtualOperationLock)
        {
            EnsureNoTwinDesk();
            var target = ResolveMttBinding(binding, DiscoverMttDisplays().Targets);
            if (target is null)
                return new(false, "Không tìm thấy target MttVDD đã liên kết.");
            if (target.Display.ConnectionState == DisplayConnectionState.Active)
                return new(true, "Màn hình ảo đã đang bật.", false);

            var inactive = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            CcdState? toActivate = null;
            if (HasVirtualRecovery)
            {
                var parked = LoadRecovery();
                if (parked.Payload.Binding == binding && SameTopology(inactive, parked.Expected))
                    toActivate = parked.Baseline;
            }
            if (toActivate is null && File.Exists(VirtualProofFile))
            {
                var proof = LoadRecovery(VirtualProofFile);
                if (proof.Payload.Binding == binding && SameTopology(inactive, proof.Expected))
                    toActivate = proof.Baseline;
            }
            if (toActivate is null)
                return new(false, "Chưa có baseline CCD hợp lệ để bật lại trong phiên Windows hiện tại. Hãy bật màn hình trong Windows Display Settings một lần rồi làm mới.");

            var targetPaths = toActivate.Paths.Where(p => SameTarget(p, target.Display)).ToArray();
            if (targetPaths.Length != 1 || !CanChangePath(toActivate, targetPaths[0]) ||
                !CanRestoreSource(targetPaths[0], target.Display))
                return new(false, "Windows không công bố lại đúng target/source đã xác nhận.");

            WriteJournalSnapshot(binding, inactive, toActivate, ["ManualEnable"], VirtualSessionJournalStatus.Active);
            ApplyOwnedChange(inactive, toActivate);
            bool dxgi = WaitForDxgi(binding);
            return dxgi
                ? new(true, "Đã bật màn hình ảo bằng Windows CCD.", true)
                : new(false, "Đã gửi lệnh bật CCD nhưng chưa phát hiện lại output DXGI.", true);
        }
    }

    public VirtualLifecycleActionResult DisableVirtualDisplay(VirtualDisplayBinding binding)
    {
        lock (VirtualOperationLock)
        {
            EnsureNoTwinDesk();
            var target = ResolveMttBinding(binding, DiscoverMttDisplays().Targets);
            if (target is null)
                return new(false, "Không tìm thấy target MttVDD đã liên kết.");
            if (target.Display.ConnectionState != DisplayConnectionState.Active)
                return new(true, "Màn hình ảo đã đang tắt.", false);

            var (_, active, index) = ReadActiveOwnedTarget(binding);
            var inactive = WithoutTarget(active, index);
            WriteJournalSnapshot(binding, active, inactive, ["ManualDisable"], VirtualSessionJournalStatus.Active, parked: true);
            SaveRecovery(binding, active, inactive, replace: HasVirtualRecovery, parked: true);
            ApplyOwnedChange(active, inactive);
            if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), inactive))
                return new(false, "Topology sau khi tắt khác dự kiến. Đã giữ journal để khôi phục.", true);
            DisplayLifecycleFileLogger.Write("VIRTUAL_CCD", "ManualDisable=Success VerifiedInactive=True");
            return new(true, "Đã tắt màn hình ảo bằng Windows CCD.", true);
        }
    }

    public VirtualLifecycleActionResult CleanupStaleVirtualDisplays(VirtualDisplayBinding? binding)
    {
        lock (VirtualOperationLock)
        {
            if (HasTwinDeskConflict())
                return new(false, "TwinDesk đang chạy. Không thể dọn màn hình ảo khi ứng dụng khác đang quản lý.");

            var discovery = DiscoverMttDisplays();
            if (!discovery.DriverPresent)
            {
                VirtualDisplaySessionJournal.Delete();
                return new(true, "Không có driver màn hình ảo trên máy.");
            }

            VirtualDisplayTarget? target = null;
            if (binding is not null)
            {
                target = ResolveMttBinding(binding, discovery.Targets);
            }
            else if (VirtualDisplaySessionJournal.TryLoad(out var entry, out _) && entry is not null)
            {
                target = ResolveMttBinding(entry.MonitorIdentity, discovery.Targets);
            }

            if (target is null)
            {
                return new(false, "Chưa xác định được target màn hình ảo thuộc WiredScreen. Không tác động tới màn hình chưa rõ quyền quản lý.");
            }

            if (target.Display.ConnectionState != DisplayConnectionState.Active)
            {
                if (HasVirtualRecovery)
                {
                    try { File.Delete(VirtualRecoveryFile); } catch { }
                }
                VirtualDisplaySessionJournal.Delete();
                return new(true, "Màn hình ảo đã ở trạng thái tắt. Đã dọn journal phiên cũ.");
            }

            var active = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            int index = Array.FindIndex(active.Paths, p => SameTarget(p, target.Display));
            if (index < 0 || !CanChangePath(active, active.Paths[index]))
                return new(false, "Target là màn hình chính, đang clone hoặc không thể tách riêng an toàn.");

            var inactive = WithoutTarget(active, index);
            ApplyOwnedChange(active, inactive);
            if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), inactive))
                return new(false, "Topology sau khi dọn khác dự kiến. Giữ lại journal để kiểm tra thủ công.");

            if (HasVirtualRecovery)
            {
                try { File.Delete(VirtualRecoveryFile); } catch { }
            }
            VirtualDisplaySessionJournal.Delete();
            DisplayLifecycleFileLogger.Write("VIRTUAL_CCD", "StaleCleanup=Success VerifiedInactive=True");
            return new(true, $"Đã tắt màn hình ảo tồn đọng ({target.Display.FriendlyName}) và xác minh màn hình vật lý giữ nguyên.", true);
        }
    }

    public VirtualLifecycleActionResult RecoverFromSessionJournal(VirtualDisplayBinding? binding)
    {
        lock (VirtualOperationLock)
        {
            if (HasTwinDeskConflict())
                return new(false, "TwinDesk đang chạy. Không thể tự động khôi phục khi ứng dụng khác đang quản lý.");

            if (VirtualDisplaySessionJournal.TryLoad(out var entry, out var loadError) && entry is not null)
            {
                var decision = VirtualDisplaySessionJournal.EvaluateRecoveryNeed(
                    entry, VirtualDisplaySessionJournal.GetCurrentWindowsBootUtc());
                if (decision == JournalRecoveryDecision.CorruptOrUnowned)
                    return new(false, "Journal không thuộc quyền sở hữu của WiredScreen.");
                if (decision == JournalRecoveryDecision.OwnerStillRunning)
                    return new(false, "Tiến trình WiredScreen sở hữu phiên này vẫn đang chạy.");

                if (decision == JournalRecoveryDecision.PostRebootCheckRequired)
                {
                    // Never apply old LUID/source/target CCD snapshots across a reboot.
                    // Safely deactivate only the owned virtual target if it is still active.
                    return CleanupStaleVirtualDisplays(entry.MonitorIdentity);
                }

                // Same-boot abnormal termination: prefer exact baseline recovery if unchanged, else safe target disable.
                if (HasVirtualRecovery)
                {
                    try
                    {
                        RestoreMttDisplayCore();
                        VirtualDisplaySessionJournal.Delete();
                        return new(true, "Đã khôi phục topology về đúng trạng thái trước phiên.", true);
                    }
                    catch (InvalidOperationException ex)
                    {
                        DisplayLifecycleFileLogger.Write("VIRTUAL_RECOVERY", $"ExactRestoreBlocked='{ex.Message}', trying safe disable.");
                        return new(false, ex.Message);
                    }
                }
                return CleanupStaleVirtualDisplays(entry.MonitorIdentity);
            }

            if (!string.IsNullOrWhiteSpace(loadError))
                return new(false, loadError);

            if (HasVirtualRecovery)
            {
                RestoreMttDisplayCore();
                return new(true, "Đã khôi phục topology từ recovery marker.", true);
            }

            return new(true, "Không có phiên chưa được dọn dẹp cần khôi phục.");
        }
    }

    public IReadOnlyList<RecoveryPreviewItem> PreviewRecoveryAffectedDisplays(VirtualDisplayBinding? binding)
    {
        var items = new List<RecoveryPreviewItem>();
        var all = QueryAllDisplays();
        var mttTargets = DiscoverMttDisplays().Targets;
        var owned = binding is null ? null : ResolveMttBinding(binding, mttTargets);
        if (owned is null && VirtualDisplaySessionJournal.TryLoad(out var entry, out _) && entry is not null)
            owned = ResolveMttBinding(entry.MonitorIdentity, mttTargets);

        foreach (var d in all)
        {
            if (d.ConnectionState != DisplayConnectionState.Active && !d.TargetAvailable) continue;
            bool isMtt = mttTargets.Any(t => string.Equals(t.Display.MonitorDevicePath, d.MonitorDevicePath, StringComparison.OrdinalIgnoreCase));
            bool isOwned = owned is not null && string.Equals(owned.Display.MonitorDevicePath, d.MonitorDevicePath, StringComparison.OrdinalIgnoreCase);
            bool isUgreen = string.Equals(d.EdidManufacturerCode, "UGR", StringComparison.OrdinalIgnoreCase) ||
                            d.FriendlyName.Contains("UGREEN", StringComparison.OrdinalIgnoreCase);

            string role = d.IsPrimary ? "Màn hình chính"
                : isUgreen ? "UGREEN Dummy Plug"
                : isMtt ? (isOwned ? "Màn hình ảo (WiredScreen)" : "Màn hình ảo (chưa liên kết)")
                : "Màn hình vật lý";

            bool willAffect = isOwned && !d.IsPrimary && d.ConnectionState == DisplayConnectionState.Active;
            string action = willAffect
                ? "Sẽ tắt đầu ra ảo bằng CCD"
                : d.ConnectionState == DisplayConnectionState.Active
                    ? "Giữ nguyên (được bảo vệ)"
                    : "Đang tắt (không thay đổi)";

            items.Add(new RecoveryPreviewItem(
                string.IsNullOrWhiteSpace(d.FriendlyName) ? d.GdiDeviceName : d.FriendlyName,
                role,
                action,
                willAffect));
        }

        return items;
    }

    private static void WriteJournalSnapshot(
        VirtualDisplayBinding binding,
        CcdState before,
        CcdState expected,
        IReadOnlyList<string> changes,
        VirtualSessionJournalStatus status,
        bool timingMayBeSelected = false,
        bool parked = false)
    {
        using var proc = Process.GetCurrentProcess();
        var now = DateTimeOffset.UtcNow;
        var entry = new VirtualSessionJournalEntry(
            SessionId: Guid.NewGuid().ToString("N"),
            HostPid: proc.Id,
            HostProcessStartUtcTicks: proc.StartTime.ToUniversalTime().Ticks,
            DriverFingerprint: $"{binding.DriverInstance}|{binding.DriverVersion}",
            MonitorIdentity: binding,
            Ownership: VirtualDisplaySessionJournal.WiredScreenOwner,
            PreSessionPathsBase64: Pack(before.Paths),
            PreSessionModesBase64: Pack(before.Modes),
            ExpectedPathsBase64: Pack(expected.Paths),
            ExpectedModesBase64: Pack(expected.Modes),
            SessionChanges: changes,
            RecoveryStatus: status,
            CapturedAtUtc: now,
            UpdatedAtUtc: now,
            TimingMayBeSelected: timingMayBeSelected,
            Parked: parked);
        VirtualDisplaySessionJournal.WriteAtomic(entry);
    }
}
