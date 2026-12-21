namespace WiredScreen.App;

public static class WindowsStartupService
{
    public static string BuildCommandLine(string executablePath, bool startMinimized)
    {
        string quoted = $"\"{executablePath}\"";
        return startMinimized ? $"{quoted} --startup --minimized" : $"{quoted} --startup";
    }

    public static bool IsRegistered() => false;

    public static bool Apply(bool enabled, bool startMinimized, out string message)
    {
        message = "Bản thử nghiệm không đăng ký khởi động cùng Windows.";
        return !enabled;
    }
}
