using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public enum MttVddAdminOperation
{
    Restart,
    Disable,
    Enable
}

/// <summary>
/// Explicit, user-confirmed UAC helper for adapter-level PnP actions on the verified MttVDD device.
/// Never runs automatically, never touches physical GPUs or other drivers, and never affects TwinDesk silently.
/// </summary>
internal static class MttVddAdminAction
{
    public const string Switch = "--mttvdd-admin-action";

    public static bool Handles(string[] args) => args.Length > 0 && args[0] == Switch;

    public static bool TryParseOperation(string value, out MttVddAdminOperation operation) =>
        Enum.TryParse(value, ignoreCase: true, out operation);

    public static async Task<(bool Ok, string Message)> InvokeElevatedAsync(MttVddAdminOperation operation)
    {
        if (WindowsDisplayConfigurationBackend.HasTwinDeskConflict())
            return (false, "TwinDesk đang chạy. Hãy thoát TwinDesk trước khi thao tác driver MttVDD.");

        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return (false, "Không xác định được đường dẫn ứng dụng.");

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            psi.ArgumentList.Add(Switch);
            psi.ArgumentList.Add(operation.ToString());
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Không khởi chạy được tiến trình xác nhận quản trị.");
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0
                ? (true, operation switch
                {
                    MttVddAdminOperation.Restart => "Đã khởi động lại driver MttVDD.",
                    MttVddAdminOperation.Disable => "Đã vô hiệu hóa driver MttVDD.",
                    MttVddAdminOperation.Enable => "Đã kích hoạt lại driver MttVDD.",
                    _ => "Đã hoàn tất."
                })
                : (false, $"PnPUtil không hoàn thành thao tác (mã thoát {proc.ExitCode}).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Đã hủy xác nhận quyền quản trị (UAC). Không có thay đổi nào được thực hiện.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static int RunElevated(string[] args)
    {
        if (args.Length != 2 || !TryParseOperation(args[1], out var operation))
            return 2;

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return 2;

        if (WindowsDisplayConfigurationBackend.HasTwinDeskConflict())
            return 3;

        try
        {
            var pnp = InstalledMttVdd.ProbeDevice();
            if (!pnp.IsPresent || string.IsNullOrWhiteSpace(pnp.InstanceId) ||
                !pnp.InstanceId.StartsWith(@"ROOT\DISPLAY\", StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }

            string verb = operation switch
            {
                MttVddAdminOperation.Restart => "/restart-device",
                MttVddAdminOperation.Disable => "/disable-device",
                MttVddAdminOperation.Enable => "/enable-device",
                _ => throw new InvalidOperationException("Thao tác không hợp lệ.")
            };

            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(verb);
            psi.ArgumentList.Add(pnp.InstanceId);
            using var proc = Process.Start(psi);
            if (proc is null) return 5;
            proc.WaitForExit();
            return proc.ExitCode;
        }
        catch
        {
            return 1;
        }
    }
}
