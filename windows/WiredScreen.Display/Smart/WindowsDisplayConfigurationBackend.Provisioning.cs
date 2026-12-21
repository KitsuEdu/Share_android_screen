namespace WiredScreen.Display.Smart;

public sealed record MttVddDisplaySnapshot(VirtualDisplayBinding Binding, string PhysicalTopology,
    IReadOnlyList<DisplayModeInfo> Modes, IReadOnlyList<CcdPathReport> ActivePaths);

public sealed partial class WindowsDisplayConfigurationBackend
{
    public bool ActivateMttProvisioningTarget(VirtualDisplayBinding? binding)
    {
        EnsureVirtualChangesAllowed();
        var discovery = DiscoverMttDisplays();
        if (discovery.Targets.Count != 1 || discovery.Targets[0] is not { CanBind: true } target ||
            (binding is not null && target.Identity != binding))
            throw new InvalidOperationException("Không xác minh được đúng một màn hình ảo an toàn.");
        if (target.HasDxgiOutput) return false;
        if (binding is null)
            throw new InvalidOperationException("Hãy liên kết màn hình ảo trước khi thiết lập từ trạng thái tắt.");
        BeginMttSession(binding, VirtualDisplayStopPolicy.KeepAlwaysActive);
        EndMttSession();
        return true;
    }

    public void DeactivateMttProvisioningTarget(MttVddDisplaySnapshot baseline, InstalledMttVdd driver)
    {
        EnsureVirtualChangesAllowed();
        if (ResolveMttBinding(baseline.Binding, DiscoverMttDisplays().Targets) is
            { Display.ConnectionState: DisplayConnectionState.InactiveConnected })
            return;
        if (ReadMttProvisioningSnapshot(driver, baseline.Binding).PhysicalTopology != baseline.PhysicalTopology)
            throw new InvalidOperationException("Topology vật lý đã đổi. Giữ màn hình ảo để kiểm tra.");
        var (_, active, index) = ReadActiveOwnedTarget(baseline.Binding);
        var proposed = WithoutTarget(active, index);
        ApplyOwnedChange(active, proposed);
        if (!SameTopology(proposed, ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS)))
            throw new InvalidOperationException("Chưa xác minh được trạng thái tắt của màn hình ảo.");
        SaveRecovery(baseline.Binding, active, proposed, replace: true, path: VirtualProofFile);
    }

    public MttVddDisplaySnapshot ReadMttProvisioningSnapshot(InstalledMttVdd driver, VirtualDisplayBinding? binding)
    {
        EnsureNoTwinDesk();
        var discovery = DiscoverMttDisplays();
        if (discovery.Targets.Count != 1 || discovery.Targets[0] is not { CanBind: true, HasDxgiOutput: true } target ||
            target.Identity.DriverInstance != driver.InstanceId || target.Identity.DriverVersion != driver.Version ||
            (binding is not null && target.Identity != binding))
            throw new InvalidOperationException("Cần một target MttVDD phụ, riêng biệt, đang hoạt động và có đầu ra DXGI.");

        var active = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        var index = Array.FindIndex(active.Paths, p => SameTarget(p, target.Display));
        if (index < 0 || !CanChangePath(active, active.Paths[index]))
            throw new InvalidOperationException("Không thể tách màn hình ảo khỏi topology vật lý.");

        var physical = WithoutTarget(active, index);
        var dpi = QueryAllDisplays().Where(d => d.ConnectionState == DisplayConnectionState.Active &&
            d.MonitorDevicePath != target.Display.MonitorDevicePath).Select(d => $"{d.MonitorDevicePath}:{d.DpiScalePercent}:{d.IsPrimary}");
        return new(target.Identity, TopologyKey(physical) + "\n" + string.Join("\n", dpi.Order(StringComparer.Ordinal)),
            target.Display.SupportedModes, Describe(active));
    }

    public void ValidateMttProvisionedModes(MttVddDisplaySnapshot baseline, InstalledMttVdd driver,
        IReadOnlyList<DisplayModeInfo> required)
    {
        var latest = ReadMttProvisioningSnapshot(driver, baseline.Binding);
        if (baseline.PhysicalTopology != latest.PhysicalTopology)
            throw new InvalidOperationException("Topology hoặc DPI của màn hình vật lý đã thay đổi.");

        var state = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        var target = ResolveMttBinding(latest.Binding, DiscoverMttDisplays().Targets)
            ?? throw new InvalidOperationException("Không xác minh lại được màn hình ảo.");
        int index = Array.FindIndex(state.Paths, p => SameTarget(p, target.Display));
        if (index < 0 || !CanChangePath(state, state.Paths[index]) || Submit(state, SDC_VALIDATE) != 0)
            throw new InvalidOperationException("Strict CCD validation của topology hiện tại thất bại.");
        foreach (var mode in required)
        {
            if (!latest.Modes.Any(m => m.Width == mode.Width && m.Height == mode.Height && Math.Abs(m.RefreshRateHz - 60) < 0.01))
                throw new InvalidOperationException($"Windows chưa công bố {mode.DisplayText}.");
            int result = Submit(WithMttMode(state, index, 60, (uint)mode.Width, (uint)mode.Height), SDC_VALIDATE);
            if (result != 0)
                throw new InvalidOperationException($"Strict CCD validation thất bại cho {mode.DisplayText} (Win32 {result}).");
        }
        if (!SameTopology(state, ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS)))
            throw new InvalidOperationException("Topology thay đổi trong lúc xác minh.");
    }
}
