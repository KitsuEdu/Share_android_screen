using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public sealed record VirtualCcdTrialResult(bool Passed, bool InactiveTargetAvailable, bool DxgiRestored,
    string Detail, IReadOnlyList<VirtualCcdCheck> Checks);

public sealed partial class WindowsDisplayConfigurationBackend
{
    private static readonly object VirtualOperationLock = new();
    private static string VirtualRecoveryFile => Path.Combine(
        WiredScreen.Core.Services.AppDataPaths.Root, "display-snapshots", "virtual-ccd.recovery-marker.json");
    private static string VirtualProofFile => Path.Combine(Path.GetDirectoryName(VirtualRecoveryFile)!, "virtual-ccd.verified.json");
    public static bool HasVirtualRecovery => File.Exists(VirtualRecoveryFile);

    public VirtualCcdTrialResult TestMttDisplayRoundTrip(VirtualDisplayBinding binding)
    {
        lock (VirtualOperationLock)
        {
            EnsureVirtualChangesAllowed();
            var preview = PreviewMttDisplay(binding);
            if (preview.Take(4).Count(c => c.Win32Result == 0) != 4)
                return new(false, false, false, "Strict validation chưa đạt cho kịch bản A–D.", preview);

            var (_, baseline, index) = ReadActiveOwnedTarget(binding);
            var disabled = WithoutTarget(baseline, index);
            SaveRecovery(binding, baseline, disabled);
            var checks = preview.ToList();
            try
            {
                ApplyOwnedChange(baseline, disabled);
                var inactive = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
                if (!SameTopology(inactive, disabled))
                    return new(false, false, false, "Topology thực tế khác dự kiến. Đã giữ marker để kiểm tra khôi phục.", checks);
                var resolved = ResolveMttBinding(binding, DiscoverMttDisplays().Targets);
                if (resolved is null || resolved.Display.ConnectionState != DisplayConnectionState.InactiveConnected ||
                    !CanRestoreSource(baseline.Paths[index], resolved.Display))
                    return new(false, false, false, "Windows không còn công bố đúng target/source inactive. Dừng thử nghiệm.", checks);

                var live = Check("C · Bật lại (inactive thực tế)", inactive, baseline, "Strict validation sau khi tắt.");
                checks.Add(live);
                if (live.Win32Result != 0)
                    return new(false, true, false, $"Windows từ chối bật lại, Win32={live.Win32Result}.", checks);

                RestoreMttDisplayCore();
                bool dxgi = WaitForDxgi(binding);
                if (dxgi) SaveRecovery(binding, baseline, disabled, replace: true, path: VirtualProofFile);
                return new(dxgi, true, dxgi, dxgi ? "Đã tắt và bật lại đúng target. Topology ban đầu đã được xác minh."
                    : "Đã khôi phục CCD. Chưa tìm thấy lại output DXGI.", checks);
            }
            catch (Exception ex)
            {
                return new(false, false, false, ex.Message, checks);
            }
        }
    }

    public void ApplyMttDisplay60Hz(VirtualDisplayBinding binding)
    {
        lock (VirtualOperationLock)
        {
            EnsureVirtualChangesAllowed();
            var (target, baseline, index) = ReadActiveOwnedTarget(binding);
            if (!Has60Hz(target)) throw new InvalidOperationException("Windows chưa công bố mode 60 Hz cho target.");
            if (baseline.Paths[index].targetInfo.refreshRate is { Numerator: 60, Denominator: 1 }) return;
            var proposed = With60Hz(baseline, index);
            SaveRecovery(binding, baseline, proposed, timingMayBeSelected: true);
            ApplyOwnedChange(baseline, proposed);
            var current = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            if (!MatchesExpected(current, proposed, binding, true))
                throw new InvalidOperationException("Windows trả về topology khác dự kiến. Hãy kiểm tra marker khôi phục.");
            // Record the complete actual timing so later recovery detects an external change.
            SaveRecovery(binding, baseline, current, replace: true);
        }
    }

    public void RestoreMttDisplay()
    {
        lock (VirtualOperationLock)
        {
            EnsureNoTwinDesk();
            RestoreMttDisplayCore();
        }
    }

    public void RestoreCurrentExperimentOnExit()
    {
        lock (VirtualOperationLock)
        {
            if (!HasVirtualRecovery) return;
            var marker = LoadRecovery().Payload;
            using var process = Process.GetCurrentProcess();
            if (marker.Parked || marker.OwnerPid != process.Id || marker.OwnerStarted != process.StartTime.ToUniversalTime().Ticks)
                return;
            EnsureNoTwinDesk();
            RestoreMttDisplayCore();
        }
    }

    private void RestoreMttDisplayCore()
    {
        var (payload, baseline, expected) = LoadRecovery();
        var current = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        if (SameTopology(current, baseline))
        {
            File.Delete(VirtualRecoveryFile);
            return;
        }

        if (!MatchesExpected(current, expected, payload.Binding, payload.TimingMayBeSelected))
            throw new InvalidOperationException("Topology đã thay đổi bên ngoài phiên. Khôi phục tự động bị chặn.");

        var target = ResolveMttBinding(payload.Binding, DiscoverMttDisplays().Targets)
            ?? throw new InvalidOperationException("Không còn định danh được target đã liên kết để khôi phục.");
        var original = baseline.Paths.Where(p => SameTarget(p, target.Display)).ToArray();
        if (original.Length > 1 || (original.Length == 1 && !CanRestoreSource(original[0], target.Display)))
            throw new InvalidOperationException("Windows không còn công bố source duy nhất của target ban đầu.");
        if (original.Length == 0 && !current.Paths.Any(p => SameTarget(p, target.Display) && CanChangePath(current, p)))
            throw new InvalidOperationException("Không thể tách riêng target để trở về trạng thái ban đầu.");
        ApplyOwnedChange(current, baseline);
        if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), baseline))
            throw new InvalidOperationException("Topology sau khôi phục chưa khớp baseline.");
        File.Delete(VirtualRecoveryFile);
    }

    private bool WaitForDxgi(VirtualDisplayBinding binding)
    {
        for (int i = 0; i < 12; i++)
        {
            if (ResolveMttBinding(binding, DiscoverMttDisplays().Targets)?.HasDxgiOutput == true)
                return true;
            Thread.Sleep(150);
        }
        return false;
    }

    private bool CanRestoreSource(DISPLAYCONFIG_PATH_INFO original, ManagedDisplayInfo target) =>
        ReadVirtualCcd(QDC_ALL_PATHS).Paths.Any(p => SameTarget(p, target) && SameSource(p, original) &&
            p.targetInfo.targetAvailable != 0);

    private bool MatchesExpected(CcdState current, CcdState expected, VirtualDisplayBinding binding, bool unspecifiedTargetTiming)
    {
        if (!unspecifiedTargetTiming)
            return SameTopology(current, expected);
        var target = ResolveMttBinding(binding, DiscoverMttDisplays().Targets)?.Display;
        if (target is null) return false;
        var matching = current.Paths.Where(p => SameTarget(p, target)).ToArray();
        if (matching.Length != 1) return false;
        // Check the requested rational separately before ignoring target-mode indices.
        var refresh = matching[0].targetInfo.refreshRate;
        var intended = expected.Paths.Single(p => SameTarget(p, target)).targetInfo.refreshRate;
        if (refresh.Denominator == 0 || intended.Denominator != 1 || refresh.Numerator != (ulong)intended.Numerator * refresh.Denominator)
            return false;
        int index = Array.FindIndex(current.Paths, p => SameTarget(p, target));
        return SameTopology(WithMttMode(current, index, intended.Numerator), expected);
    }

    private (VirtualDisplayTarget Target, CcdState State, int Index) ReadActiveOwnedTarget(VirtualDisplayBinding binding)
    {
        var target = ResolveMttBinding(binding, DiscoverMttDisplays().Targets)
            ?? throw new InvalidOperationException("Cần liên kết lại đúng một target MttVDD.");
        if (!target.HasDxgiOutput)
            throw new InvalidOperationException("Target cần hoạt động và xuất hiện trong DXGI.");
        var state = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
        int index = Array.FindIndex(state.Paths, p => SameTarget(p, target.Display));
        if (index < 0 || state.Paths.Count(p => SameTarget(p, target.Display)) != 1 ||
            !CanChangePath(state, state.Paths[index]))
            throw new InvalidOperationException("Target là màn hình chính, dùng clone hoặc đã đổi topology.");
        return (target, state, index);
    }

    private static void EnsureVirtualChangesAllowed()
    {
        EnsureNoTwinDesk();
        if (HasVirtualRecovery)
            throw new InvalidOperationException("Còn marker khôi phục. Hãy khôi phục phiên trước.");
    }

    public static bool HasTwinDeskConflict()
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.ProcessName.Contains("TwinDesk", StringComparison.OrdinalIgnoreCase) ||
                    process.ProcessName.StartsWith("macshare", StringComparison.OrdinalIgnoreCase))
                    return true;
                try
                {
                    if (process.MainModule?.FileName.Contains(@"\TwinDesk\", StringComparison.OrdinalIgnoreCase) == true)
                        return true;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        return false;
    }

    private static void EnsureNoTwinDesk()
    {
        if (HasTwinDeskConflict())
            throw new InvalidOperationException("TwinDesk đang chạy. Màn hình ảo chỉ dùng làm nguồn phát.");
    }

    private static void ApplyOwnedChange(CcdState expectedBefore, CcdState proposed)
    {
        EnsureNoTwinDesk();
        int validation = Submit(proposed, SDC_VALIDATE);
        if (validation != 0) throw new InvalidOperationException($"Strict SDC_VALIDATE thất bại, Win32={validation}.");
        if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), expectedBefore))
            throw new InvalidOperationException("Topology đã thay đổi từ lúc lập kế hoạch.");
        int result = Submit(proposed, SDC_APPLY);
        if (result != 0) throw new InvalidOperationException($"SDC_APPLY thất bại, Win32={result}.");
    }

    private sealed record RecoveryPayload(VirtualDisplayBinding Binding, int OwnerPid, long OwnerStarted, DateTimeOffset CapturedAt,
        string BaselinePaths, string BaselineModes, string ExpectedPaths, string ExpectedModes, bool TimingMayBeSelected, bool Parked);
    private sealed record RecoveryEnvelope(string Payload, string Sha256);

    private static void SaveRecovery(VirtualDisplayBinding binding, CcdState baseline, CcdState expected,
        bool timingMayBeSelected = false, bool replace = false, string? path = null, bool parked = false)
    {
        path ??= VirtualRecoveryFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var process = Process.GetCurrentProcess();
        var data = new RecoveryPayload(binding, process.Id, process.StartTime.ToUniversalTime().Ticks,
            DateTimeOffset.UtcNow, Pack(baseline.Paths), Pack(baseline.Modes), Pack(expected.Paths), Pack(expected.Modes),
            timingMayBeSelected, parked);
        string payload = JsonSerializer.Serialize(data);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new RecoveryEnvelope(payload, Checksum(payload))));
            File.Move(temp, path, replace);
            var verified = LoadRecovery(path);
            if (!SameTopology(baseline, verified.Baseline) || !SameTopology(expected, verified.Expected))
                throw new InvalidDataException("Marker không khớp topology đã chụp.");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static (RecoveryPayload Payload, CcdState Baseline, CcdState Expected) LoadRecovery(string? path = null)
    {
        var envelope = JsonSerializer.Deserialize<RecoveryEnvelope>(File.ReadAllText(path ?? VirtualRecoveryFile));
        if (envelope is null || envelope.Sha256 != Checksum(envelope.Payload))
            throw new InvalidDataException("Không xác minh được checksum của marker.");
        var data = JsonSerializer.Deserialize<RecoveryPayload>(envelope.Payload)
            ?? throw new InvalidDataException("Marker không hợp lệ.");
        // LUID and source/target IDs are Windows-session state. Never apply a marker across a reboot.
        var boot = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (data.CapturedAt < boot)
            throw new InvalidOperationException("Marker thuộc trước lần khởi động Windows hiện tại.");
        return (data, new(Unpack<DISPLAYCONFIG_PATH_INFO>(data.BaselinePaths), Unpack<DISPLAYCONFIG_MODE_INFO>(data.BaselineModes)),
            new(Unpack<DISPLAYCONFIG_PATH_INFO>(data.ExpectedPaths), Unpack<DISPLAYCONFIG_MODE_INFO>(data.ExpectedModes)));
    }

    private static string Checksum(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Pack<T>(T[] values) where T : struct =>
        Convert.ToBase64String(MemoryMarshal.AsBytes(values.AsSpan()));
    private static T[] Unpack<T>(string encoded) where T : struct =>
        MemoryMarshal.Cast<byte, T>(Convert.FromBase64String(encoded)).ToArray();
}
