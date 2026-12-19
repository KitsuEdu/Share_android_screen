using System.IO;
using Microsoft.Win32;

namespace WiredScreen.App;

/// <summary>
/// Manages per-user Windows Startup registration under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Never requires Administrator, never touches HKLM, never installs services or scheduled tasks.
/// </summary>
public static class WindowsStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WiredScreen";

    public static string BuildCommandLine(string executablePath, bool startMinimized)
    {
        string quoted = $"\"{executablePath}\"";
        return startMinimized ? $"{quoted} --startup --minimized" : $"{quoted} --startup";
    }

    public static bool IsRegistered()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool Apply(bool enabled, bool startMinimized, out string message)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                message = "Không mở được khóa đăng ký khởi động người dùng.";
                return false;
            }

            if (!enabled)
            {
                if (key.GetValue(ValueName) is not null)
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
                message = "Đã tắt khởi động cùng Windows.";
                return true;
            }

            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                message = "Không xác định được đường dẫn ứng dụng WiredScreen.";
                return false;
            }

            key.SetValue(ValueName, BuildCommandLine(exe, startMinimized), RegistryValueKind.String);
            message = startMinimized
                ? "Đã bật khởi động cùng Windows (thu nhỏ vào khay hệ thống)."
                : "Đã bật khởi động cùng Windows.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Không thể cập nhật cài đặt khởi động: {ex.Message}";
            return false;
        }
    }
}
