using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using WiredScreen.App.ViewModels;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly SystemTrayService _tray;
    private readonly uint _taskbarCreatedMsg;
    private bool _shutdownInProgress;
    private bool _allowCloseNow;
    private bool _forceExitRequested;

    public MainWindow()
    {
        StartupPerformanceLogger.Mark("MAINWINDOW_CTOR_START");
        InitializeComponent();
        StartupPerformanceLogger.Mark("INITIALIZE_COMPONENT_DONE");
        _viewModel = new MainViewModel();
        StartupPerformanceLogger.Mark("VIEWMODEL_CTOR_DONE");
        DataContext = _viewModel;
        _viewModel.RestoreWindowBounds(this);

        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        _tray = new SystemTrayService();
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _tray.SettingsRequested += () => Dispatcher.BeginInvoke(() =>
        {
            RestoreFromTray();
            _viewModel.OpenSettingsCommand.Execute(null);
        });
        _tray.StartPresentationRequested += () => Dispatcher.BeginInvoke(() => _ = _viewModel.StartPresentationAsync(PresentationTrigger.SystemTray));
        _tray.StopPresentationRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.MarkManualStop();
            _viewModel.StopStreamingCommand.Execute(null);
        });
        _tray.DisconnectRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _viewModel.MarkManualDisconnect();
            _viewModel.DisconnectCommand.Execute(null);
        });
        _tray.ToggleAutoPresentOnUsbRequested += () => Dispatcher.BeginInvoke(() => _viewModel.AutoPresentOnUsb = !_viewModel.AutoPresentOnUsb);
        _tray.ToggleLaunchAtStartupRequested += () => Dispatcher.BeginInvoke(() => _viewModel.LaunchAtStartup = !_viewModel.LaunchAtStartup);
        _tray.EnableVirtualDisplayRequested += () => Dispatcher.BeginInvoke(() => _viewModel.EnableVirtualCommand.Execute(null));
        _tray.DisableVirtualDisplayRequested += () => Dispatcher.BeginInvoke(() => _viewModel.DisableVirtualCommand.Execute(null));
        _tray.CleanupStaleVirtualRequested += () => Dispatcher.BeginInvoke(() => _viewModel.CleanupStaleVirtualCommand.Execute(null));
        _tray.RecoverDisplaysRequested += () => Dispatcher.BeginInvoke(() =>
        {
            var win = new EmergencyRecoveryWindow { Owner = IsVisible ? this : null };
            win.ShowDialog();
            _viewModel.RefreshVirtualCommand.Execute(null);
        });
        _tray.ExitAndCleanupRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _ = _viewModel.CleanupStaleVirtualForExitAsync();
            ForceExitFromTray();
        });
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(ForceExitFromTray);

        _viewModel.TrayStateChanged += (_, state) => Dispatcher.BeginInvoke(() => _tray.UpdateMenu(state));
        _viewModel.NotificationRequested += (_, n) => Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized || !IsActive)
            {
                _tray.ShowNotification(n.Title, n.Message, n.IsWarning);
            }
        });
        _tray.UpdateMenu(_viewModel.BuildTrayMenuState());

        Loaded += MainWindow_OnLoaded;
        ContentRendered += MainWindow_OnContentRendered;
        Closing += MainWindow_OnClosing;
        SourceInitialized += MainWindow_OnSourceInitialized;
        SystemEvents.SessionSwitch += OnSystemSessionSwitch;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        // Avoid flashing window when launched with --startup --minimized
        if (App.LaunchedMinimizedArg && _viewModel.StartMinimized)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
            _viewModel.SetUiWindowHidden(true);
            Loaded += (_, _) => Hide();
        }
    }

    private void MainWindow_OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource src)
        {
            src.AddHook(WndProc);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _tray.RecreateAfterExplorerRestart();
        }
        return nint.Zero;
    }

    public void RestoreFromTray()
    {
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _viewModel.SetUiWindowHidden(false);
        Activate();
    }

    public void ForceExitFromTray()
    {
        _forceExitRequested = true;
        Close();
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock)
        {
            _ = _viewModel.HandleWindowsSessionLockedOrSuspendedAsync("Windows Lock Screen");
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock)
        {
            _ = _viewModel.HandleWindowsSessionUnlockedOrResumedAsync("Windows Unlock");
        }
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _ = _viewModel.HandleWindowsSessionLockedOrSuspendedAsync("Windows Sleep");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _ = _viewModel.HandleWindowsSessionUnlockedOrResumedAsync("Windows Resume");
        }
    }

    private void UnsubscribeSystemEvents()
    {
        SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
    }

    public void OpenOnboarding()
    {
        var wizard = new FirstRunOnboardingWindow(_viewModel) { Owner = this };
        wizard.ShowDialog();
    }

    public void PrepareForOsSessionEnding()
    {
        _forceExitRequested = true;
        UnsubscribeSystemEvents();
        _viewModel.StopUsbMonitor();
        _viewModel.FlushUserSettings();
        _tray.Dispose();
    }

    private bool _firstRenderedLogged;
    private void MainWindow_OnContentRendered(object? sender, EventArgs e)
    {
        if (_firstRenderedLogged) return;
        _firstRenderedLogged = true;
        StartupPerformanceLogger.Mark("FIRST_CONTENT_RENDERED");
    }

    private void MainWindow_OnLoaded(object sender, RoutedEventArgs e)
    {
        StartupPerformanceLogger.Mark("WINDOW_LOADED");
        bool autoConnectUsb = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, "--auto-connect-usb", StringComparison.OrdinalIgnoreCase));
        // Fire-and-forget after first render so UI thread is immediately responsive (UI-First startup).
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () =>
            {
                _ = _viewModel.InitializeAsync(autoConnectUsb);
                _viewModel.StartUsbMonitor();
                if (!_viewModel.OnboardingCompleted && !(App.LaunchedMinimizedArg && _viewModel.StartMinimized))
                {
                    OpenOnboarding();
                }
            });
    }

    private async void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsProvisioningDriver)
        {
            e.Cancel = true;
            return;
        }
        // Đã hoàn tất quy trình shutdown thống nhất -> cho phép đóng cửa sổ ngay
        if (_allowCloseNow)
        {
            UnsubscribeSystemEvents();
            _tray.Dispose();
            return;
        }

        // Task 10: Minimize to System Tray on close when enabled (unless user clicked "Thoát WiredScreen" or OS shutdown).
        if (!_forceExitRequested && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            if (WindowState == WindowState.Normal)
                _viewModel.SaveWindowBounds(Left, Top, Width, Height);
            _viewModel.FlushUserSettings();
            ShowInTaskbar = false;
            _viewModel.SetUiWindowHidden(true);
            Hide();
            return;
        }

        // Chặn đóng cửa sổ tức thì để đảm bảo không kill async cleanup (BUG A — Task 08B)!
        e.Cancel = true;

        // Chống recursive Closing / double-click nút X hoặc Alt+F4 liên tục
        if (_shutdownInProgress)
        {
            return;
        }

        _shutdownInProgress = true;
        try
        {
            _viewModel.StopUsbMonitor();
            if (WindowState == WindowState.Normal)
                _viewModel.SaveWindowBounds(Left, Top, Width, Height);
            _viewModel.FlushUserSettings();
            IsEnabled = false;
            Title = "WiredScreen — Đang ngắt màn hình mở rộng...";

            var (ok, message) = await _viewModel.ShutdownAsync("WindowClose");
            VirtualDisplayRecoveryHelper.StopWatcher();
            if (ok)
            {
                _allowCloseNow = true;
                _ = Dispatcher.BeginInvoke(Close);
                return;
            }

            // Nếu cleanup thất bại -> không báo thành công giả, giữ recovery marker và cho người dùng chọn Retry hoặc thoát
            IsEnabled = true;
            Title = "WiredScreen — Lỗi ngắt màn hình mở rộng";
            var choice = System.Windows.MessageBox.Show(
                this,
                $"Chưa thể ngắt/khôi phục màn hình mở rộng hoàn toàn:\n\n{message}\n\n" +
                $"Recovery marker đã được giữ lại để khôi phục an toàn khi mở lại.\n\n" +
                $"Chọn 'Yes' để thử lại, 'No' để thoát ngay (giữ recovery marker).",
                "Lỗi dọn dẹp màn hình khi đóng ứng dụng",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (choice == MessageBoxResult.Yes)
            {
                _shutdownInProgress = false;
                _ = Dispatcher.BeginInvoke(Close);
            }
            else
            {
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"UserForcedExitAfterFailure=True Reason={message}");
                _allowCloseNow = true;
                _ = Dispatcher.BeginInvoke(Close);
            }
        }
        catch (Exception ex)
        {
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"MainWindow_OnClosingException={ex.Message}");
            IsEnabled = true;
            _allowCloseNow = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private void OpenOnboardingButton_Click(object sender, RoutedEventArgs e) => OpenOnboarding();

    private void LogTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb)
        {
            tb.ScrollToEnd();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);
}
