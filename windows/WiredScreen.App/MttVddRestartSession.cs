using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

/// <summary>The elevated process can only restart the verified MttVDD instance, twice at most.</summary>
internal sealed class MttVddRestartSession : IDisposable
{
    private const string Switch = "--restart-installed-mttvdd";
    private readonly NamedPipeServerStream _pipe;

    private MttVddRestartSession(NamedPipeServerStream pipe) => _pipe = pipe;

    public static async Task<MttVddRestartSession> OpenAsync()
    {
        var token = Guid.NewGuid();
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        var pipe = NamedPipeServerStreamAcl.Create(Name(token), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
        try
        {
            var launch = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            launch.ArgumentList.Add(Switch);
            launch.ArgumentList.Add(token.ToString("N"));
            launch.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var helper = Process.Start(launch) ?? throw new InvalidOperationException("Không mở được helper MttVDD.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(timeout.Token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != helper.Id ||
                await ReadAsync(pipe, timeout.Token) != 0)
                throw new InvalidOperationException("Helper chưa xác minh được driver hoặc tiến trình đã thay đổi.");
            return new MttVddRestartSession(pipe);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public async Task RestartAsync()
    {
        await _pipe.WriteAsync(new byte[] { 1 });
        if (await ReadAsync(_pipe, CancellationToken.None) != 0)
            throw new InvalidOperationException("PnPUtil không hoàn thành restart đúng thiết bị MttVDD.");
    }

    public void Dispose() => _pipe.Dispose();

    public static bool Handles(string[] args) => args.Length > 0 && args[0] == Switch;

    public static async Task<int> RunHelperAsync(string[] args)
    {
        if (args.Length != 3 || !Guid.TryParseExact(args[1], "N", out Guid token) ||
            !uint.TryParse(args[2], out uint callerPid))
            return 2;

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return 2;

        using var pipe = new NamedPipeClientStream(".", Name(token), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(10000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) || server != callerPid)
                return 2;

            var driver = InstalledMttVdd.Verify();
            await pipe.WriteAsync(new byte[] { 0 });
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                if (await ReadAsync(pipe, timeout.Token) != 1) break;

                // On rollback the device can be temporarily unavailable or in a problem state.
                if (!driver.MatchesCurrentDevice() || WindowsDisplayConfigurationBackend.HasTwinDeskConflict())
                {
                    await pipe.WriteAsync(new byte[] { 1 });
                    return 1;
                }
                var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                command.ArgumentList.Add("/restart-device");
                command.ArgumentList.Add(driver.InstanceId);
                using var restart = Process.Start(command)!;
                await restart.WaitForExitAsync();
                await pipe.WriteAsync(new byte[] { restart.ExitCode == 0 ? (byte)0 : (byte)1 });
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or
            Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private static string Name(Guid token) => $"WiredScreen.MttVddRestart.{token:N}";

    private static async Task<int> ReadAsync(PipeStream pipe, CancellationToken token)
    {
        var buffer = new byte[1];
        return await pipe.ReadAsync(buffer.AsMemory(), token) == 1 ? buffer[0] : -1;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
