using WiredScreen.Core.Models;

namespace WiredScreen.Display.Smart;

public enum VirtualDisplayStopPolicy { RestorePreSession, DisableVirtualDisplay, KeepAlwaysActive }

public sealed partial class WindowsDisplayConfigurationBackend
{
    private VirtualSession? _virtualSession;
    private sealed record VirtualSession(VirtualDisplayBinding Binding, CcdState Before, CcdState Active,
        bool Activated, VirtualDisplayStopPolicy StopPolicy);

    public bool HasVerifiedMttLifecycle(VirtualDisplayBinding binding)
    {
        if (!File.Exists(VirtualProofFile)) return false;
        try { return LoadRecovery(VirtualProofFile).Payload.Binding == binding; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or FormatException)
        {
            return false;
        }
    }

    public void BeginMttSession(VirtualDisplayBinding binding, VirtualDisplayStopPolicy policy)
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
                var (_, current, _) = ReadActiveOwnedTarget(binding);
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

            SaveRecovery(binding, inactive, toActivate, replace: HasVirtualRecovery);
            _virtualSession = new(binding, inactive, toActivate, true, policy);
            try
            {
                ApplyOwnedChange(inactive, toActivate);
                if (!SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), toActivate) || !WaitForDxgi(binding))
                    throw new InvalidOperationException("Target chưa sẵn sàng cho DXGI sau khi bật bằng CCD.");
            }
            catch
            {
                EndMttSession(rollbackOnly: true);
                throw;
            }
        }
    }

    public void EndMttSession(bool rollbackOnly = false)
    {
        lock (VirtualOperationLock)
        {
            if (_virtualSession is not { } session) return;
            var policy = rollbackOnly ? VirtualDisplayStopPolicy.RestorePreSession : session.StopPolicy;
            if (policy == VirtualDisplayStopPolicy.RestorePreSession && !session.Activated)
            {
                _virtualSession = null;
                return;
            }

            if (policy == VirtualDisplayStopPolicy.KeepAlwaysActive)
            {
                if (session.Activated)
                {
                    var marker = LoadRecovery();
                    if (marker.Payload.Binding != session.Binding ||
                        !SameTopology(ReadVirtualCcd(QDC_ONLY_ACTIVE_PATHS), marker.Expected))
                        throw new InvalidOperationException("Topology khác phiên đã xác nhận. Marker được giữ lại.");
                    File.Delete(VirtualRecoveryFile);
                }
            }
            else if (session.Activated)
            {
                EnsureNoTwinDesk();
                RestoreMttDisplayCore();
            }
            else
            {
                EnsureVirtualChangesAllowed();
                var (_, active, index) = ReadActiveOwnedTarget(session.Binding);
                if (!SameTopology(active, session.Before))
                    throw new InvalidOperationException("Topology đã thay đổi bên ngoài phiên. Không tắt target.");
                var inactive = WithoutTarget(active, index);
                SaveRecovery(session.Binding, active, inactive, parked: true);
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
