using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public enum VirtualDisplayStopPolicy { RestorePreSession, DisableVirtualDisplay, KeepAlwaysActive }

public sealed partial class WindowsDisplayConfigurationBackend
{
    private VirtualSession? _virtualSession;

    public string SelectMttSessionMode(VirtualDisplayBinding binding, int width, int height, int hz, bool automatic, int maximumWidth = 3840, int maximumHeight = 2160)
    {
        lock (VirtualOperationLock)
        {
            if (_virtualSession is not { } session || session.Binding != binding)
                throw new InvalidOperationException("Chưa có phiên quản lý màn hình ảo.");
            var (target, current, index) = ReadActiveOwnedTarget(binding);
            if (!SameTopology(current, session.Active)) throw new InvalidOperationException("Topology vừa thay đổi.");
            var d = target.Display;
            var mode = VirtualDisplayModeSelector.Select(d.SupportedModes, width, height,
                hz > 0 ? hz : d.RefreshRateHz, automatic, maximumWidth, maximumHeight);
            string fallback = mode is null
                ? " · Giữ độ phân giải hiện tại vì Windows chưa công bố mode phù hợp giới hạn phiên."
                : mode.Width == width && mode.Height == height ? ""
                : (long)mode.Width * height == (long)mode.Height * width
                    ? " · Mode cùng tỷ lệ do Windows công bố."
                    : " · Mode tương thích có độ chi tiết cao hơn. Video giữ tỷ lệ nguồn.";
            mode ??= VirtualDisplayModeSelector.Select(d.SupportedModes, d.Width, d.Height,
                hz > 0 ? hz : d.RefreshRateHz, false, maximumWidth, maximumHeight);
            if (mode is null) return $"Windows: {d.Width} × {d.Height} · {d.RefreshRateHz:0.##} Hz" + fallback;
            if (mode.Width != d.Width || mode.Height != d.Height || mode.RefreshRateHz != d.RefreshRateHz)
            {
                var proposed = WithMttMode(current, index, (uint)mode.RefreshRateHz, (uint)mode.Width, (uint)mode.Height);
                int rc = Submit(proposed, SDC_VALIDATE);
                if (rc != 0) return $"Giữ {d.Width} × {d.Height}. Windows từ chối mode yêu cầu (Win32 {rc}).";
                SaveRecovery(binding, session.Before, proposed, timingMayBeSelected: true, replace: HasVirtualRecovery);
                _virtualSession = session with { Active = proposed };
                if (!SameTopology(current, ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS)))
                    throw new InvalidOperationException("Topology thay đổi trước khi áp dụng mode.");
                try { ApplyOwnedChange(current, proposed); }
                catch
                {
                    if (SameTopology(current, ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS)))
                    {
                        _virtualSession = session;
                        if (SameTopology(session.Before, current)) File.Delete(VirtualRecoveryFile);
                        else SaveRecovery(binding, session.Before, current, replace: true);
                    }
                    throw;
                }
                var actual = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
                if (!MatchesExpected(actual, proposed, binding, true) || !WaitForDxgi(binding))
                    throw new InvalidOperationException("Windows hoặc DXGI chưa xác nhận mode đã chọn.");
                SaveRecovery(binding, session.Before, actual, replace: true);
                _virtualSession = session with { Active = actual };
            }
            return $"Windows: {mode.Width} × {mode.Height} · {mode.RefreshRateHz:0.##} Hz" +
                (fallback.Length > 0 ? fallback : ".");
        }
    }
    private sealed record VirtualSession(VirtualDisplayBinding Binding, CcdState Before, CcdState Active,
        bool Activated, VirtualDisplayStopPolicy StopPolicy);

    public bool HasVerifiedMttLifecycle(VirtualDisplayBinding binding)
    {
        if (!File.Exists(VirtualProofFile)) return false;
        try
        {
            var proof = LoadRecovery(VirtualProofFile);
            if (proof.Payload.Binding != binding) return false;
            var current = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            if (SameTopology(current, proof.Baseline) || SameTopology(current, proof.Expected)) return true;
            var owned = ResolveMttBinding(binding, DiscoverMttDisplays().Targets);
            if (owned is null) return false;
            int actualIndex = Array.FindIndex(current.Paths, p => SameTarget(p, owned.Display));
            int proofIndex = Array.FindIndex(proof.Baseline.Paths, p => SameTarget(p, owned.Display));
            // A refresh-only change can reuse the verified path after fresh strict validation.
            return actualIndex >= 0 && proofIndex >= 0 &&
                SameTopology(With60Hz(current, actualIndex), With60Hz(proof.Baseline, proofIndex)) &&
                Submit(current, SDC_VALIDATE) == 0 && Submit(WithoutTarget(current, actualIndex), SDC_VALIDATE) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or FormatException)
        {
            return false;
        }
    }

    public void BeginMttSession(VirtualDisplayBinding binding, VirtualDisplayStopPolicy policy, int preferredRefreshHz = 0)
    {
        lock (VirtualOperationLock)
        {
            EnsureNoTwinDesk();
            if (!HasVerifiedMttLifecycle(binding))
                throw new InvalidOperationException("Chưa kiểm chứng vòng đời CCD cho target này trong phiên Windows hiện tại.");
            if (_virtualSession is not null)
            {
                if (_virtualSession.Binding != binding ||
                    !SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), _virtualSession.Active))
                    throw new InvalidOperationException("Topology đã thay đổi trong phiên trình chiếu.");
                return;
            }

            var target = ResolveMttBinding(binding, DiscoverMttDisplays().Targets)
                ?? throw new InvalidOperationException("Không tìm thấy target MttVDD đã liên kết.");
            if (target.Display.ConnectionState == DisplayConnectionState.Active)
            {
                EnsureVirtualChangesAllowed();
                var (_, current, index) = ReadActiveOwnedTarget(binding);
                if (preferredRefreshHz == 60 && target.Display.RefreshRateHz != 60)
                {
                    if (!Has60Hz(target)) throw new InvalidOperationException("Windows chưa công bố 60 Hz cho độ phân giải hiện tại.");
                    ApplySessionTopology(binding, current, With60Hz(current, index), false, policy, true);
                }
                else
                    _virtualSession = new(binding, current, current, false, policy);
                return;
            }

            var inactive = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            CcdState toActivate;
            if (HasVirtualRecovery)
            {
                var parked = LoadRecovery();
                if (!parked.Payload.Parked || parked.Payload.Binding != binding || !SameTopology(inactive, parked.Expected))
                    throw new InvalidOperationException("Cần khôi phục phiên trước trước khi bật target.");
                toActivate = parked.Baseline;
            }
            else
            {
                var proof = LoadRecovery(VirtualProofFile);
                if (!SameTopology(inactive, proof.Expected))
                    throw new InvalidOperationException("Topology hiện tại khác baseline đã kiểm chứng. Hãy bật target trong Windows rồi kiểm tra lại.");
                toActivate = proof.Baseline;
            }

            var targetPaths = toActivate.Paths.Where(p => SameTarget(p, target.Display)).ToArray();
            if (targetPaths.Length != 1 || !CanChangePath(toActivate, targetPaths[0]) ||
                !CanRestoreSource(targetPaths[0], target.Display))
                throw new InvalidOperationException("Windows không công bố lại đúng target/source đã xác nhận.");

            bool tune60 = preferredRefreshHz == 60 && targetPaths[0].targetInfo.refreshRate is not { Numerator: 60, Denominator: 1 };
            if (tune60)
                toActivate = With60Hz(toActivate, Array.FindIndex(toActivate.Paths, p => SameTarget(p, target.Display)));
            ApplySessionTopology(binding, inactive, toActivate, true, policy, tune60);
        }
    }

    private void ApplySessionTopology(VirtualDisplayBinding binding, CcdState before, CcdState proposed,
        bool activated, VirtualDisplayStopPolicy policy, bool tune60)
    {
        var changes = new List<string>();
        if (activated) changes.Add("ActivatedVirtualTarget");
        if (tune60) changes.Add("TunedRefresh60Hz");
        WriteJournalSnapshot(binding, before, proposed, changes, VirtualSessionJournalStatus.Active, timingMayBeSelected: tune60);
        SaveRecovery(binding, before, proposed, timingMayBeSelected: tune60, replace: HasVirtualRecovery);
        _virtualSession = new(binding, before, proposed, activated, policy);
        try
        {
            ApplyOwnedChange(before, proposed);
            var actual = ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS);
            if (!MatchesExpected(actual, proposed, binding, tune60) || !WaitForDxgi(binding))
                throw new InvalidOperationException("Màn hình ảo chưa sẵn sàng cho DXGI sau khi áp dụng CCD.");
            if (tune60)
            {
                SaveRecovery(binding, before, actual, replace: true);
                WriteJournalSnapshot(binding, before, actual, changes, VirtualSessionJournalStatus.Active);
            }
            _virtualSession = new(binding, before, actual, activated, policy);
        }
        catch
        {
            EndMttSession(rollbackOnly: true);
            throw;
        }
    }

    public void EndMttSession(bool rollbackOnly = false)
    {
        lock (VirtualOperationLock)
        {
            if (_virtualSession is not { } session) return;
            var policy = rollbackOnly ? VirtualDisplayStopPolicy.RestorePreSession : session.StopPolicy;
            bool changed = !SameTopology(session.Before, session.Active);
            if (policy == VirtualDisplayStopPolicy.RestorePreSession && !changed)
            {
                _virtualSession = null;
                return;
            }

            if (policy == VirtualDisplayStopPolicy.KeepAlwaysActive)
            {
                if (changed)
                {
                    var marker = LoadRecovery();
                    if (marker.Payload.Binding != session.Binding ||
                        !SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), marker.Expected))
                        throw new InvalidOperationException("Topology khác phiên đã xác nhận. Marker được giữ lại.");
                    File.Delete(VirtualRecoveryFile);
                }
                VirtualDisplaySessionJournal.Delete();
            }
            else if (session.Activated || (changed && policy == VirtualDisplayStopPolicy.RestorePreSession))
            {
                EnsureNoTwinDesk();
                RestoreMttDisplayCore();
                VirtualDisplaySessionJournal.Delete();
            }
            else
            {
                EnsureNoTwinDesk();
                if (!changed) EnsureVirtualChangesAllowed();
                var (_, active, index) = ReadActiveOwnedTarget(session.Binding);
                if (!SameTopology(active, session.Active))
                    throw new InvalidOperationException("Topology đã thay đổi bên ngoài phiên. Không tắt target.");
                var inactive = WithoutTarget(active, index);
                SaveRecovery(session.Binding, active, inactive, replace: changed, parked: true);
                WriteJournalSnapshot(session.Binding, active, inactive, ["ParkedVirtualTarget"], VirtualSessionJournalStatus.Active, parked: true);
                try
                {
                    ApplyOwnedChange(active, inactive);
                    if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), inactive))
                        throw new InvalidOperationException("Topology sau khi tắt khác dự kiến. Marker được giữ lại.");
                }
                catch
                {
                    // Hand the recovery marker over to the explicit Restore UI.
                    _virtualSession = null;
                    throw;
                }
            }
            _virtualSession = null;
        }
    }
}
