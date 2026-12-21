using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public sealed record VirtualDisplayBinding(string MonitorPath, string AdapterPath, string DriverInstance, string DriverVersion, uint Connector, ushort EdidVendor, ushort EdidProduct);

public sealed record VirtualDisplayTarget(ManagedDisplayInfo Display, VirtualDisplayBinding Identity, bool IsClone, bool HasDxgiOutput)
{
    public bool CanBind => Display.TargetAvailable && !Display.IsPrimary && !IsClone;
    public string Label => Display.ConnectionState == DisplayConnectionState.Active
        ? $"{Display.FriendlyName} · {Display.Width} × {Display.Height} · {Display.RefreshRateHz:0.##} Hz"
        : $"{Display.FriendlyName} · Chưa kích hoạt";
    public override string ToString() => Label;
}

public sealed record VirtualDisplayDiscovery(string Status, IReadOnlyList<VirtualDisplayTarget> Targets,
    bool DriverPresent = false, uint ProblemCode = 0);
public sealed record CcdPathReport(string Name, uint Source, uint Target, bool Primary, uint Width, uint Height,
    int X, int Y, uint RefreshNumerator, uint RefreshDenominator, uint Rotation, bool Cloned, bool TargetAvailable);
public sealed record VirtualCcdCheck(string Scenario, int? Win32Result, string Detail,
    IReadOnlyList<CcdPathReport> Before, IReadOnlyList<CcdPathReport> Proposed);

public sealed partial class WindowsDisplayConfigurationBackend
{
    private const uint InvalidMode = uint.MaxValue;

    public VirtualDisplayDiscovery DiscoverMttDisplays()
    {
        var pnp = VirtualDisplayProvider.QueryInstalledMttVddPnpDevice();
        if (!pnp.IsPresent)
            return new("Chưa phát hiện driver", []);
        if (pnp.HasProblem)
            return new($"Driver chưa hoạt động ({pnp.ProblemCode})", [], true, pnp.ProblemCode);

        var active = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        var targets = QueryAllDisplays()
            .Where(d => !string.IsNullOrWhiteSpace(d.MonitorDevicePath) && !string.IsNullOrWhiteSpace(d.AdapterDevicePath))
            .Select(d => (Display: d, Driver: GetMttDriverForMonitor(d.MonitorDevicePath)))
            .Where(x => x.Driver is not null)
            .ToArray();
        var dxgi = targets.Any(x => x.Display.ConnectionState == DisplayConnectionState.Active)
            ? new ExistingDisplayProvider().GetSources()
            : [];
        var found = targets.Select(x =>
        {
            var d = x.Display;
            var path = active.Paths.Where(p => SameTarget(p, d)).ToArray();
            bool clone = path.Length > 1 || path.Any(p => active.Paths.Count(other => SameSource(other, p)) > 1);
            bool output = dxgi.Count(s => string.Equals(s.DeviceName, d.GdiDeviceName, StringComparison.OrdinalIgnoreCase)) == 1;
            return new VirtualDisplayTarget(d with { IsVirtualDisplay = true },
                new(d.MonitorDevicePath, d.AdapterDevicePath, x.Driver!, pnp.DeviceInstanceId?.Equals(x.Driver, StringComparison.OrdinalIgnoreCase) == true ? pnp.DriverVersion ?? "" : "",
                    d.ConnectorInstance, d.EdidManufacturerId, d.EdidProductCodeId),
                clone, output);
        }).ToArray();
        return new(found.Length == 0 ? "Driver đang chạy · Windows chưa công bố target" : "Sẵn sàng", found, true);
    }

    public static VirtualDisplayTarget? ResolveMttBinding(VirtualDisplayBinding binding, IEnumerable<VirtualDisplayTarget> candidates)
    {
        var matches = candidates.Where(t =>
            string.Equals(t.Identity.MonitorPath, binding.MonitorPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.Identity.AdapterPath, binding.AdapterPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.Identity.DriverInstance, binding.DriverInstance, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(binding.DriverVersion) && t.Identity.DriverVersion == binding.DriverVersion &&
            t.Identity.Connector == binding.Connector &&
            t.Identity.EdidVendor == binding.EdidVendor && t.Identity.EdidProduct == binding.EdidProduct).ToArray();
        return matches.Length == 1 && matches[0].CanBind ? matches[0] : null;
    }

    public IReadOnlyList<VirtualCcdCheck> PreviewMttDisplay(VirtualDisplayBinding binding)
    {
        var discovery = DiscoverMttDisplays();
        var target = ResolveMttBinding(binding, discovery.Targets)
            ?? throw new InvalidOperationException("Cần liên kết lại đúng một màn hình ảo phụ.");
        var active = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        var all = ReadVirtualCcd(QDC_ALL_PATHS);
        var before = Describe(active);
        var indices = active.Paths.Select((p, i) => (p, i)).Where(x => SameTarget(x.p, target.Display)).ToArray();
        var checks = new List<VirtualCcdCheck>();
        checks.Add(Check("A · Giữ nguyên", active, active, "Topology hiện tại"));
        if (indices.Length != 1 || active.Paths.Length < 2)
        {
            checks.Add(new("B–E", null, "Cần target active và ít nhất một path khác để tạo baseline chính xác.", before, []));
            return checks;
        }

        var (original, index) = indices[0];
        if (!CanChangePath(active, original))
            throw new InvalidOperationException("Topology có clone hoặc target trùng màn hình chính.");
        var disabled = WithoutTarget(active, index);
        checks.Add(Check("B · Tắt riêng target", active, disabled, "Strict disable"));
        bool availableAgain = all.Paths.Any(p => SameTarget(p, target.Display) && SameSource(p, original) && p.targetInfo.targetAvailable != 0);
        checks.Add(availableAgain
            ? Check("C · Bật lại (mô phỏng)", disabled, active, "Tái dùng source và timing đã được Windows công bố khi target còn active.")
            : new("C · Bật lại (mô phỏng)", null, "Windows không công bố source/target phù hợp.", Describe(disabled), []));
        checks.Add(Check("D · Khôi phục baseline", disabled, active, "Baseline dùng để khôi phục (mô phỏng)"));
        if (Has60Hz(target))
        {
            checks.Add(Check("E · 60 Hz", active, With60Hz(active, index), "Strict 60/1 Hz, Windows chọn signal timing phù hợp."));
        }
        else
        {
            checks.Add(new("E · 60 Hz", null, "Windows chưa công bố mode 60 Hz ở độ phân giải hiện tại.", before, []));
        }
        if (!SameTopology(active, ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS)))
            throw new InvalidOperationException("Topology đã thay đổi trong lúc xem trước. Hãy làm mới và thử lại.");
        return checks;
    }

    private static bool Has60Hz(VirtualDisplayTarget target) => target.Display.SupportedModes.Any(m =>
        m.Width == target.Display.Width && m.Height == target.Display.Height && m.RefreshRateHz == 60);

    private static CcdState WithoutTarget(CcdState state, int index) =>
        CompactCcd(state.Paths.Where((_, i) => i != index).ToArray(), state.Modes);

    private static CcdState With60Hz(CcdState state, int index) => WithMttMode(state, index, 60);

    private static CcdState WithMttMode(CcdState state, int index, uint hz, uint width = 0, uint height = 0)
    {
        var paths = state.Paths.ToArray();
        var modes = state.Modes.ToArray();
        if (width != 0 && height != 0)
        {
            var mode = paths[index].sourceInfo.modeInfoIdx;
            modes[mode].modeInfo.sourceMode.width = width;
            modes[mode].modeInfo.sourceMode.height = height;
        }
        paths[index].targetInfo.modeInfoIdx = InvalidMode;
        paths[index].targetInfo.refreshRate = new() { Numerator = hz, Denominator = 1 };
        return CompactCcd(paths, modes);
    }

    private static bool CanChangePath(CcdState state, DISPLAYCONFIG_PATH_INFO path) =>
        state.Paths.Count(p => SameSource(p, path)) == 1 &&
        state.Paths.Any(p => !SameSource(p, path)) &&
        path.sourceInfo.modeInfoIdx < state.Modes.Length &&
        state.Modes[path.sourceInfo.modeInfoIdx].infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE &&
        (state.Modes[path.sourceInfo.modeInfoIdx].modeInfo.sourceMode.position.x != 0 ||
         state.Modes[path.sourceInfo.modeInfoIdx].modeInfo.sourceMode.position.y != 0);

    private static VirtualCcdCheck Check(string label, CcdState before, CcdState proposed, string detail) =>
        new(label, Submit(proposed, SDC_VALIDATE), detail, Describe(before), Describe(proposed));

    private static int Submit(CcdState state, uint operation) => SetDisplayConfig(
        (uint)state.Paths.Length, state.Paths, (uint)state.Modes.Length, state.Modes, operation | SDC_USE_SUPPLIED_DISPLAY_CONFIG);

    private static CcdState ReadVirtualCcd(uint qdc)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int rc = GetDisplayConfigBufferSizes(qdc, out uint pathCount, out uint modeCount);
            if (rc != 0) throw new Win32Exception(rc);
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            rc = QueryDisplayConfig(qdc, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (rc == 0) return new(paths[..(int)pathCount], modes[..(int)modeCount]);
            if (rc != 122) throw new Win32Exception(rc);
        }
        throw new Win32Exception(122);
    }

    private static CcdState CompactCcd(DISPLAYCONFIG_PATH_INFO[] paths, DISPLAYCONFIG_MODE_INFO[] modes)
    {
        var indices = new Dictionary<uint, uint>();
        var result = new List<DISPLAYCONFIG_MODE_INFO>();
        for (int i = 0; i < paths.Length; i++)
        {
            paths[i].sourceInfo.modeInfoIdx = Remap(paths[i].sourceInfo.modeInfoIdx);
            paths[i].targetInfo.modeInfoIdx = Remap(paths[i].targetInfo.modeInfoIdx);
        }
        return new(paths, result.ToArray());

        uint Remap(uint index)
        {
            if (index == InvalidMode) return InvalidMode;
            if (index >= modes.Length) throw new InvalidOperationException("CCD mode index ngoài phạm vi.");
            if (indices.TryGetValue(index, out uint mapped)) return mapped;
            mapped = (uint)result.Count;
            indices.Add(index, mapped);
            result.Add(modes[index]);
            return mapped;
        }
    }

    private static CcdPathReport[] Describe(CcdState state) => state.Paths.Select(p =>
    {
        var src = p.sourceInfo.modeInfoIdx < state.Modes.Length
            ? state.Modes[p.sourceInfo.modeInfoIdx].modeInfo.sourceMode : default;
        var name = QueryTargetDeviceInfo(p.targetInfo.adapterId, p.targetInfo.id).FriendlyName;
        return new CcdPathReport(name, p.sourceInfo.id, p.targetInfo.id, src.width > 0 && src.position.x == 0 && src.position.y == 0,
            src.width, src.height, src.position.x, src.position.y, p.targetInfo.refreshRate.Numerator,
            p.targetInfo.refreshRate.Denominator, p.targetInfo.rotation,
            state.Paths.Count(other => SameSource(other, p)) > 1, p.targetInfo.targetAvailable != 0);
    }).ToArray();

    private static bool SameTopology(CcdState a, CcdState b) => TopologyKey(a) == TopologyKey(b);

    private static string TopologyKey(CcdState state) => string.Join("\n", state.Paths.Select(p =>
    {
        string Mode(uint i) => i >= state.Modes.Length ? "-" : ModeKey(state.Modes[i]);
        return $"{LuidValue(p.sourceInfo.adapterId)}:{p.sourceInfo.id}:{LuidValue(p.targetInfo.adapterId)}:{p.targetInfo.id}:" +
            $"{p.targetInfo.rotation}:{p.targetInfo.scaling}:{p.targetInfo.outputTechnology}:{p.targetInfo.scanLineOrdering}:" +
            $"{p.targetInfo.refreshRate.Numerator}/{p.targetInfo.refreshRate.Denominator}:" +
            $"{Mode(p.sourceInfo.modeInfoIdx)}:{Mode(p.targetInfo.modeInfoIdx)}";
    }).Order(StringComparer.Ordinal));

    private static string ModeKey(DISPLAYCONFIG_MODE_INFO mode)
    {
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref mode, 1));
        // Source modes use 20 bytes of the union. Target modes use the complete video signal record.
        return Convert.ToHexString(bytes.Slice(16, mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE ? 20 : 48));
    }

    private static long LuidValue(LUID luid) => ((long)luid.HighPart << 32) | luid.LowPart;
    private static bool SameSource(DISPLAYCONFIG_PATH_INFO a, DISPLAYCONFIG_PATH_INFO b) =>
        a.sourceInfo.id == b.sourceInfo.id && LuidValue(a.sourceInfo.adapterId) == LuidValue(b.sourceInfo.adapterId);
    private static bool SameTarget(DISPLAYCONFIG_PATH_INFO p, ManagedDisplayInfo d) =>
        p.targetInfo.id == d.TargetId && LuidValue(p.targetInfo.adapterId) == d.AdapterLuid;

    private sealed record CcdState(DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes);

    private static string? GetMttDriverForMonitor(string path)
    {
        // The CCD monitor interface encodes the PnP instance ID in its first three segments.
        string[] parts = path.Split('#');
        if (parts.Length < 4 || !string.Equals(parts[0], @"\\?\DISPLAY", StringComparison.OrdinalIgnoreCase) ||
            CM_Locate_DevNodeW(out uint monitor, string.Join('\\', "DISPLAY", parts[1], parts[2]), 0) != 0 ||
            CM_Get_Parent(out uint adapter, monitor, 0) != 0)
            return null;

        if (CM_Get_DevNode_Status(out uint status, out uint problem, adapter, 0) != 0 ||
            (status & 0x8) == 0 || problem != 0)
            return null;

        string[] hardwareIds = ReadNodeProperty(adapter, 2).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (!hardwareIds.Any(id => id.Equals(@"Root\MttVDD", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("MttVDD", StringComparison.OrdinalIgnoreCase)) ||
            !ReadNodeProperty(adapter, 0x0C).TrimEnd('\0').Equals("MikeTheTech", StringComparison.OrdinalIgnoreCase))
            return null;

        var instance = new char[260];
        return CM_Get_Device_IDW(adapter, instance, (uint)instance.Length, 0) == 0
            ? new string(instance).TrimEnd('\0') : null;
    }

    private static string ReadNodeProperty(uint node, uint property)
    {
        var buffer = new byte[2048];
        uint size = (uint)buffer.Length;
        return CM_Get_DevNode_Registry_PropertyW(node, property, out _, buffer, ref size, 0) == 0 && size <= buffer.Length
            ? Encoding.Unicode.GetString(buffer, 0, (int)size) : string.Empty;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_IDW(uint node, [Out] char[] instance, uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, [Out] byte[] data, ref uint size, uint flags);
}
