using System.IO;
using System.Text.Json;
using System.Windows;
using WiredScreen.Core.Services;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public partial class EmergencyRecoveryWindow : Window
{
    private readonly WindowsDisplayConfigurationBackend _backend = new();

    public EmergencyRecoveryWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshPreview();
    }

    private static VirtualDisplayBinding? LoadBinding()
    {
        string path = Path.Combine(AppDataPaths.Root, "display-profiles", "virtual-binding.json");
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<VirtualDisplayBinding>(File.ReadAllText(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshPreview()
    {
        try
        {
            var binding = LoadBinding();
            bool hasJournal = _backend.HasStaleSessionJournal(out var decision, out var entry);
            bool conflict = WindowsDisplayConfigurationBackend.HasTwinDeskConflict();

            if (conflict)
            {
                JournalStatusText.Text = "Cảnh báo: TwinDesk đang chạy. WiredScreen sẽ không tự động thay đổi màn hình ảo.";
            }
            else if (hasJournal && entry is not null)
            {
                JournalStatusText.Text = decision == JournalRecoveryDecision.PostRebootCheckRequired
                    ? $"Phát hiện phiên cũ từ trước lần khởi động Windows hiện tại ({entry.CapturedAtUtc.ToLocalTime():g}). Sẽ chỉ tắt riêng đầu ra ảo an toàn nếu còn bật."
                    : $"Phát hiện phiên chưa được dọn dẹp (PID {entry.HostPid}, {entry.UpdatedAtUtc.ToLocalTime():g}).";
            }
            else if (WindowsDisplayConfigurationBackend.HasVirtualRecovery)
            {
                JournalStatusText.Text = "Phát hiện recovery marker chưa được xóa. Có thể khôi phục về trạng thái trước phiên.";
            }
            else
            {
                JournalStatusText.Text = "Không phát hiện phiên chưa được dọn dẹp. Màn hình vật lý và UGREEN đều được bảo vệ.";
            }

            PreviewList.ItemsSource = _backend.PreviewRecoveryAffectedDisplays(binding);
        }
        catch (Exception ex)
        {
            JournalStatusText.Text = $"Không đọc được topology: {ex.Message}";
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        ResultText.Text = string.Empty;
        RefreshPreview();
    }

    private void CleanupButton_Click(object sender, RoutedEventArgs e)
    {
        var result = _backend.CleanupStaleVirtualDisplays(LoadBinding());
        ResultText.Text = result.Message;
        RefreshPreview();
    }

    private void RecoverButton_Click(object sender, RoutedEventArgs e)
    {
        var result = _backend.RecoverFromSessionJournal(LoadBinding());
        ResultText.Text = result.Message;
        RefreshPreview();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
