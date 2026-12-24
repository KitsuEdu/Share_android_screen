using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WiredScreen.Core.Services;

namespace WiredScreen.Display.Smart;

public enum VirtualSessionJournalStatus
{
    Active,
    NeedsRecovery,
    StalePreReboot,
    Recovered,
    BlockedExternalChange,
    Cleared
}

public enum JournalRecoveryDecision
{
    None,
    OwnerStillRunning,
    RecoverOwnedTarget,
    PostRebootCheckRequired,
    CorruptOrUnowned
}

public sealed record VirtualSessionJournalEntry(
    string SessionId,
    int HostPid,
    long HostProcessStartUtcTicks,
    string DriverFingerprint,
    VirtualDisplayBinding MonitorIdentity,
    string Ownership,
    string PreSessionPathsBase64,
    string PreSessionModesBase64,
    string ExpectedPathsBase64,
    string ExpectedModesBase64,
    IReadOnlyList<string> SessionChanges,
    VirtualSessionJournalStatus RecoveryStatus,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    bool TimingMayBeSelected = false,
    bool Parked = false);

internal sealed record VirtualSessionJournalEnvelope(string Payload, string Sha256);

/// <summary>
/// Crash- and power-loss-safe persistent session journal for WiredScreen virtual display changes.
/// Written atomically before any topology modification; validated with SHA-256 and host process start time
/// so PID reuse or cross-reboot LUID changes can never corrupt physical displays.
/// </summary>
public static class VirtualDisplaySessionJournal
{
    public const string WiredScreenOwner = "WiredScreen";

    public static string DefaultPath => Path.Combine(
        AppDataPaths.Root, "display-snapshots", "virtual-session.journal.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static bool Exists(string? path = null) => File.Exists(path ?? DefaultPath);

    public static void WriteAtomic(VirtualSessionJournalEntry entry, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string target = path ?? DefaultPath;
        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        string payload = JsonSerializer.Serialize(entry, JsonOptions);
        var envelope = new VirtualSessionJournalEnvelope(payload, ComputeSha256(payload));
        string temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(envelope, JsonOptions), Encoding.UTF8);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static bool TryLoad(out VirtualSessionJournalEntry? entry, out string? error, string? path = null)
    {
        entry = null;
        error = null;
        string target = path ?? DefaultPath;
        if (!File.Exists(target))
        {
            return false;
        }

        try
        {
            string raw = File.ReadAllText(target, Encoding.UTF8);
            var envelope = JsonSerializer.Deserialize<VirtualSessionJournalEnvelope>(raw, JsonOptions);
            if (envelope is null || string.IsNullOrWhiteSpace(envelope.Payload) ||
                !string.Equals(envelope.Sha256, ComputeSha256(envelope.Payload), StringComparison.OrdinalIgnoreCase))
            {
                error = "Checksum của journal phiên màn hình ảo không hợp lệ.";
                return false;
            }

            var parsed = JsonSerializer.Deserialize<VirtualSessionJournalEntry>(envelope.Payload, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.SessionId))
            {
                error = "Dữ liệu journal không hợp lệ.";
                return false;
            }

            entry = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void Delete(string? path = null)
    {
        string target = path ?? DefaultPath;
        if (File.Exists(target))
            File.Delete(target);
    }

    /// <summary>
    /// Verifies both PID existence and exact UTC start timestamp to defend against Windows PID reuse.
    /// </summary>
    public static bool IsProcessStillAlive(int pid, long expectedStartUtcTicks)
    {
        if (pid <= 0 || expectedStartUtcTicks <= 0) return false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            if (proc.HasExited) return false;
            return proc.StartTime.ToUniversalTime().Ticks == expectedStartUtcTicks;
        }
        catch
        {
            return false;
        }
    }

    public static DateTimeOffset GetCurrentWindowsBootUtc() =>
        DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static JournalRecoveryDecision EvaluateRecoveryNeed(
        VirtualSessionJournalEntry? entry,
        DateTimeOffset currentBootUtc,
        Func<int, long, bool>? isOwnerAlive = null)
    {
        if (entry is null) return JournalRecoveryDecision.None;
        if (!string.Equals(entry.Ownership, WiredScreenOwner, StringComparison.Ordinal))
            return JournalRecoveryDecision.CorruptOrUnowned;
        if (entry.RecoveryStatus is VirtualSessionJournalStatus.Recovered or VirtualSessionJournalStatus.Cleared)
            return JournalRecoveryDecision.None;
        if (entry.Parked && entry.RecoveryStatus == VirtualSessionJournalStatus.Active)
            return JournalRecoveryDecision.None;

        // Session was created before current Windows boot (power loss, hard shutdown, or reboot).
        // LUID and CCD source/target IDs from before reboot are NOT valid; check target by identity instead.
        if (entry.CapturedAtUtc < currentBootUtc)
            return JournalRecoveryDecision.PostRebootCheckRequired;

        bool alive = (isOwnerAlive ?? IsProcessStillAlive)(entry.HostPid, entry.HostProcessStartUtcTicks);
        if (alive)
            return JournalRecoveryDecision.OwnerStillRunning;

        return JournalRecoveryDecision.RecoverOwnedTarget;
    }

    public static string ComputeSha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
