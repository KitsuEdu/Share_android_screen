using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using WiredScreen.App.ViewModels;
using WiredScreen.Transport.Adb;

namespace WiredScreen.App;

public partial class FirstRunOnboardingWindow : Window
{
    private const int TotalSteps = 7;
    private readonly MainViewModel _viewModel;
    private int _step = 1;

    public FirstRunOnboardingWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        RenderStep();
    }

    private void RenderStep()
    {
        StepIndicatorText.Text = $"Bước {_step} / {TotalSteps}";
        StepProgress.Value = _step;
        BackButton.IsEnabled = _step > 1;
        NextButton.Content = _step == TotalSteps ? "Bắt đầu trình chiếu" : "Tiếp tục";

        PcCheckPanel.Visibility = Visibility.Collapsed;
        AndroidApkPanel.Visibility = Visibility.Collapsed;
        DisplayPanel.Visibility = Visibility.Collapsed;
        PrefsPanel.Visibility = Visibility.Collapsed;

        switch (_step)
        {
            case 1:
                StepTitleText.Text = "Chào mừng đến với WiredScreen";
                StepBodyText.Text =
                    "Biến máy tính bảng thành màn hình phụ cảm ứng cho máy tính của bạn.\n\n" +
                    "• Kết nối trực tiếp qua cáp USB (127.0.0.1), không cần Internet.\n" +
                    "• Không thu thập dữ liệu, không quảng cáo, không tự cập nhật.";
                break;

            case 2:
                StepTitleText.Text = "Kiểm tra máy tính";
                StepBodyText.Text = "Kiểm tra nhanh các thành phần cần thiết trên máy Windows của bạn:";
                OsCheckText.Text = $"• Hệ điều hành: Windows ({Environment.OSVersion.Version})";
                EncoderCheckText.Text = $"• Bộ mã hóa video: {_viewModel.EncoderInfoText}";
                UpdateAdbCheckStatus();
                PcCheckPanel.Visibility = Visibility.Visible;
                break;

            case 3:
                StepTitleText.Text = "Kết nối máy tính bảng";
                StepBodyText.Text =
                    "1. Cắm máy tính bảng bằng cáp USB có hỗ trợ truyền dữ liệu.\n" +
                    "2. Trên Android, mở Cài đặt → Tùy chọn nhà phát triển → bật Gỡ lỗi USB (USB Debugging).\n" +
                    "3. Khi hộp thoại xác nhận xuất hiện trên màn hình tablet, chọn Cho phép.\n\n" +
                    "Chỉ cấp quyền trên máy tính bạn trực tiếp kiểm soát.";
                break;

            case 4:
                StepTitleText.Text = "Ứng dụng Android";
                StepBodyText.Text = "Đảm bảo ứng dụng WiredScreen Android đã được cài trên máy tính bảng:";
                AndroidAppStatusText.Text = _viewModel.SelectedDevice is { IsAuthorized: true } dev
                    ? $"Đã phát hiện thiết bị: {dev.DisplayName}.\nVui lòng mở ứng dụng WiredScreen trên tablet ({_viewModel.AppVersionDisplay})."
                    : "Chưa phát hiện máy tính bảng USB đã cấp quyền. Bạn có thể cài APK thủ công sau.";
                AndroidApkPanel.Visibility = Visibility.Visible;
                break;

            case 5:
                StepTitleText.Text = "Chọn màn hình";
                StepBodyText.Text =
                    "Chọn màn hình bạn muốn mở rộng sang máy tính bảng. Bạn có thể liên kết Dummy Plug riêng trong Cài đặt → Màn hình (WiredScreen không tự động thay đổi cấu hình màn hình khi chưa được phép).";
                DisplayPanel.Visibility = Visibility.Visible;
                break;

            case 6:
                StepTitleText.Text = "Thiết lập sử dụng";
                StepBodyText.Text = "Tùy chỉnh hành vi mặc định theo thói quen của bạn (có thể thay đổi lại bất kỳ lúc nào trong Cài đặt):";
                PrefsPanel.Visibility = Visibility.Visible;
                break;

            case 7:
                StepTitleText.Text = "Hoàn tất thiết lập";
                StepBodyText.Text =
                    "Mọi thứ đã sẵn sàng!\n\n" +
                    "Nhấn 'Bắt đầu trình chiếu' để kết nối, xác thực bảo mật và mở rộng màn hình sang máy tính bảng ngay lập tức.";
                break;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 1)
        {
            _step--;
            RenderStep();
        }
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step < TotalSteps)
        {
            _step++;
            RenderStep();
            return;
        }

        _viewModel.OnboardingCompleted = true;
        Close();
        _ = _viewModel.StartPresentationAsync(PresentationTrigger.ManualButton);
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.OnboardingCompleted = true;
        Close();
    }

    private void UpdateAdbCheckStatus()
    {
        string? adbPath = AdbClient.ResolveAdbExecutable();
        if (!string.IsNullOrWhiteSpace(adbPath))
        {
            AdbCheckText.Text = $"• Công cụ USB (ADB): Đã sẵn sàng ({adbPath})";
            AdbSetupActionsPanel.Visibility = Visibility.Collapsed;
            AdbSetupHintText.Text = "Đã phát hiện công cụ kết nối USB hoạt động tốt — bạn không cần cài thêm.";
            _ = VerifyDetectedAdbAsync(adbPath);
        }
        else
        {
            AdbCheckText.Text = "• Công cụ USB (ADB): Chưa tìm thấy trên máy tính này.";
            AdbSetupActionsPanel.Visibility = Visibility.Visible;
            AdbSetupHintText.Text =
                "Bấm 'Tải công cụ kết nối' để mở trang chính thức của Google, sau đó bấm 'Chọn tệp đã tải' để chọn tệp platform-tools-latest-windows.zip. Ứng dụng sẽ kiểm tra an toàn và lưu riêng trong LocalAppData.";
        }
    }

    private async Task VerifyDetectedAdbAsync(string adbPath)
    {
        string? version = await AdbPlatformToolsImporter.ProbeAdbVersionAsync(adbPath);
        if (!string.IsNullOrWhiteSpace(version))
        {
            Dispatcher.Invoke(() =>
            {
                if (_step == 2)
                {
                    AdbCheckText.Text = $"• Công cụ USB (ADB): {version}";
                }
            });
        }
    }

    private void DownloadAdbButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AdbPlatformToolsImporter.OfficialDownloadUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AdbSetupHintText.Text = $"Không thể mở trình duyệt tự động: {ex.Message}";
        }
    }

    private async void ImportAdbZipButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp Android SDK Platform Tools ZIP",
            Filter = "Gói Platform Tools (*.zip)|*.zip",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ImportAdbZipButton.IsEnabled = false;
        DownloadAdbButton.IsEnabled = false;
        AdbCheckText.Text = "• Công cụ USB (ADB): Đang kiểm tra và giải nén an toàn…";

        try
        {
            AdbImportResult result = await AdbPlatformToolsImporter.ImportFromZipAsync(dialog.FileName);
            AdbSetupHintText.Text = result.Message;
            UpdateAdbCheckStatus();
            if (result.Success)
            {
                await _viewModel.RefreshDevicesAsync();
            }
        }
        finally
        {
            ImportAdbZipButton.IsEnabled = true;
            DownloadAdbButton.IsEnabled = true;
        }
    }
}
