using System.Diagnostics;
using System.IO;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

/// <summary>
/// Lightweight watchdog subprocess that runs ONLY while a virtual display session is active.
/// Blocks on the host process handle (zero polling, zero CPU) without Administrator privileges.
/// If the host dies abnormally (crash / End Task), verifies ownership + journal and safely recovers
/// only WiredScreen's virtual target. Never loops or restarts the host.
/// </summary>
internal static class VirtualDisplayRecoveryHelper
{
    public const string WatchSwitch = "--watch-virtual-session";
    public const string RecoverOnlySwitch = "--recover-only";
    public const string RecoverDisplaysSwitch = "--recover-displays";

    private static Process? _activeWatcher;
    private static readonly object WatcherLock = new();

    public static bool HandlesWatch(string[] args) => args.Length > 0 && args[0] == WatchSwitch;
    public static bool HandlesRecoverOnly(string[] args) => args.Length > 0 && args[0] == RecoverOnlySwitch;
    public static bool HandlesRecoverDisplays(string[] args) => args.Length > 0 && args[0] == RecoverDisplaysSwitch;

    public static void StartWatcherForCurrentSession()
    {
        lock (WatcherLock)
        {
            if (_activeWatcher is { HasExited: false }) return;
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;
            if (!VirtualDisplaySessionJournal.Exists()) return;

            try
            {
                using var self = Process.GetCurrentProcess();
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(WatchSwitch);
                psi.ArgumentList.Add(self.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add(self.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _activeWatcher = Process.Start(psi);
                DisplayLifecycleFileLogger.Write("VIRTUAL_WATCHER", $"Started WatcherPid={_activeWatcher?.Id ?? 0} HostPid={self.Id}");
            }
            catch (Exception ex)
            {
                DisplayLifecycleFileLogger.Write("VIRTUAL_WATCHER", $"StartFailed={ex.Message}");
            }
        }
    }

    public static void StopWatcher()
    {
        lock (WatcherLock)
        {
            if (_activeWatcher is null) return;
            try
            {
                if (!_activeWatcher.HasExited)
                    _activeWatcher.Kill(entireProcessTree: false);
            }
            catch { }
            finally
            {
                _activeWatcher.Dispose();
                _activeWatcher = null;
            }
        }
    }

    public static int RunWatch(string[] args)
    {
        if (args.Length < 3 ||
            !int.TryParse(args[1], out int hostPid) ||
            !long.TryParse(args[2], out long hostStartTicks))
        {
            return 2;
        }

        // Wait on the OS process handle — zero polling, zero CPU usage while host is alive.
        try
        {
            using var host = Process.GetProcessById(hostPid);
            if (host.StartTime.ToUniversalTime().Ticks == hostStartTicks)
            {
                host.WaitForExit();
            }
        }
        catch
        {
            // Host already exited before watcher opened handle — proceed directly to journal check.
        }

        // Give OS a tiny moment to settle file handles if host exited cleanly.
        Thread.Sleep(250);
        return RunRecoverOnlyCore("WATCHER_HOST_EXITED");
    }

    public static int RunRecoverOnlyCore(string reason)
    {
        try
        {
            if (!VirtualDisplaySessionJournal.TryLoad(out var entry, out var error) || entry is null)
            {
                if (!string.IsNullOrWhiteSpace(error))
                    DisplayLifecycleFileLogger.Write("VIRTUAL_RECOVERY", $"{reason} JournalLoadError='{error}'");
                return 0;
            }

            var decision = VirtualDisplaySessionJournal.EvaluateRecoveryNeed(
                entry, VirtualDisplaySessionJournal.GetCurrentWindowsBootUtc());
            if (decision is JournalRecoveryDecision.None or JournalRecoveryDecision.OwnerStillRunning)
            {
                return 0;
            }

            var backend = new WindowsDisplayConfigurationBackend();
            var result = backend.RecoverFromSessionJournal(entry.MonitorIdentity);
            DisplayLifecycleFileLogger.Write("VIRTUAL_RECOVERY", $"{reason} Decision={decision} Ok={result.Ok} Msg='{result.Message}'");
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            DisplayLifecycleFileLogger.Write("VIRTUAL_RECOVERY", $"{reason} Exception='{ex.Message}'");
            return 1;
        }
    }
}
