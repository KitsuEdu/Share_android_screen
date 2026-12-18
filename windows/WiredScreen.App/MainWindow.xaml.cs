using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WiredScreen.App.ViewModels;

namespace WiredScreen.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        Loaded += MainWindow_OnLoaded;
        Closing += MainWindow_OnClosing;
    }

    private async void MainWindow_OnLoaded(object sender, RoutedEventArgs e)
    {
        bool autoConnectUsb = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, "--auto-connect-usb", StringComparison.OrdinalIgnoreCase));
        await _viewModel.InitializeAsync(autoConnectUsb);
    }

    private async void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        await _viewModel.DisposeAsync();
    }

    private void LogTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb)
        {
            tb.ScrollToEnd();
        }
    }
}
