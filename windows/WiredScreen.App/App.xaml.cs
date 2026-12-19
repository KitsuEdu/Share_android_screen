using System.Windows;
using System.Windows.Threading;
using WiredScreen.Core.Services;

namespace WiredScreen.App;

/// <summary>
/// Quản lý vòng đời ứng dụng và bắt toàn bộ ngoại lệ chưa xử lý (Crash Diagnostics cục bộ, không gửi ra ngoài mạng).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        StartupPerformanceLogger.Mark("APP_ON_STARTUP");
        CrashDiagnosticsService.RecordEvent("APP_STARTUP", "WiredScreen Host khởi chạy.");
        CrashDiagnosticsService.CheckAndRecoverPreviousCrashSentinel();
        StartupPerformanceLogger.Mark("CRASH_SENTINEL_CHECKED");
        ThemeManager.ApplyTheme(ThemeManager.LoadSavedPreference());
        StartupPerformanceLogger.Mark("THEME_LOADED");

        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);
    }

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            CrashDiagnosticsService.RecordException($"AppDomain.UnhandledException(IsTerminating={e.IsTerminating})", ex);
        }
        else
        {
            CrashDiagnosticsService.RecordEvent("EXCEPTION", $"AppDomain.UnhandledException object={e.ExceptionObject?.GetType().FullName}");
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashDiagnosticsService.RecordException("Application.DispatcherUnhandledException", e.Exception);
        // Giữ ứng dụng không sập bởi lỗi UI/async lẻ tẻ có thể khôi phục
        e.Handled = true;
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashDiagnosticsService.RecordException("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CrashDiagnosticsService.ClearStreamInitSentinel("Application clean exit");
        CrashDiagnosticsService.RecordEvent("APP_EXIT", $"ExitCode={e.ApplicationExitCode}");
        base.OnExit(e);
    }
}
