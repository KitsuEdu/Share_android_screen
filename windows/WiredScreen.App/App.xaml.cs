using System.Windows;
using System.Windows.Threading;
using WiredScreen.Core.Services;

namespace WiredScreen.App;

/// <summary>
/// Quản lý vòng đời ứng dụng, Single Instance per-user và bắt toàn bộ ngoại lệ chưa xử lý.
/// </summary>
public partial class App : System.Windows.Application
{
    private SingleInstanceManager? _singleInstance;
    public static bool LaunchedWithStartupArg { get; private set; }
    public static bool LaunchedMinimizedArg { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupPerformanceLogger.Mark("APP_ON_STARTUP");
        LaunchedWithStartupArg = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        LaunchedMinimizedArg = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            System.Windows.MessageBox.Show("Hãy thoát WiredScreen đang chạy trước khi mở bản thử nghiệm.", "WiredScreen thử nghiệm");
            Environment.Exit(0);
            return;
        }

        _singleInstance.ActivateRequested += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is MainWindow mw)
                {
                    mw.RestoreFromTray();
                }
            });
        };
        _singleInstance.StartListeningForActivation();

        CrashDiagnosticsService.RecordEvent("APP_STARTUP", "WiredScreen Host khởi chạy.");
        CrashDiagnosticsService.CheckAndRecoverPreviousCrashSentinel();
        StartupPerformanceLogger.Mark("CRASH_SENTINEL_CHECKED");
        ThemeManager.ApplyTheme(ThemeManager.LoadSavedPreference());
        StartupPerformanceLogger.Mark("THEME_LOADED");

        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SessionEnding += OnSessionEnding;

        base.OnStartup(e);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Never block Windows Shutdown / Sign out indefinitely.
        if (MainWindow is MainWindow mw)
        {
            mw.PrepareForOsSessionEnding();
        }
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
        _singleInstance?.Dispose();
        _singleInstance = null;
        CrashDiagnosticsService.ClearStreamInitSentinel("Application clean exit");
        CrashDiagnosticsService.RecordEvent("APP_EXIT", $"ExitCode={e.ApplicationExitCode}");
        base.OnExit(e);
    }
}
