using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WiredScreen.App.ViewModels;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _shutdownInProgress;
    private bool _allowCloseNow;

    public MainWindow()
    {
        StartupPerformanceLogger.Mark("MAINWINDOW_CTOR_START");
        InitializeComponent();
        StartupPerformanceLogger.Mark("INITIALIZE_COMPONENT_DONE");
        _viewModel = new MainViewModel();
        StartupPerformanceLogger.Mark("VIEWMODEL_CTOR_DONE");
        DataContext = _viewModel;
        _viewModel.RestoreWindowBounds(this);
        Loaded += MainWindow_OnLoaded;
        ContentRendered += MainWindow_OnContentRendered;
        Closing += MainWindow_OnClosing;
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
            () => _ = _viewModel.InitializeAsync(autoConnectUsb));
    }

    private async void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        // Đã hoàn tất quy trình shutdown thống nhất -> cho phép đóng cửa sổ ngay
        if (_allowCloseNow)
        {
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
            if (WindowState == WindowState.Normal)
                _viewModel.SaveWindowBounds(Left, Top, Width, Height);
            _viewModel.FlushUserSettings();
            IsEnabled = false;
            Title = "WiredScreen — Đang ngắt màn hình mở rộng...";

            var (ok, message) = await _viewModel.ShutdownAsync("WindowClose");
            if (ok)
            {
                _allowCloseNow = true;
                Close();
                return;
            }

            // Nếu cleanup thất bại -> không báo thành công giả, giữ recovery marker và cho người dùng chọn Retry hoặc thoát
            IsEnabled = true;
            Title = "WiredScreen — Lỗi ngắt màn hình mở rộng";
            var choice = MessageBox.Show(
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
                Close();
            }
            else
            {
                DisplayLifecycleFileLogger.Write("SHUTDOWN", $"UserForcedExitAfterFailure=True Reason={message}");
                _allowCloseNow = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            DisplayLifecycleFileLogger.Write("SHUTDOWN", $"MainWindow_OnClosingException={ex.Message}");
            IsEnabled = true;
            _allowCloseNow = true;
            Close();
        }
    }

    private void LogTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb)
        {
            tb.ScrollToEnd();
        }
    }
}
