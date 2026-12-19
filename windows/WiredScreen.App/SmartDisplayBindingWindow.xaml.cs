using System.Windows;
using System.Windows.Controls;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

public partial class SmartDisplayBindingWindow : Window
{
    public sealed record DisplayRowViewModel(ManagedDisplayInfo Info)
    {
        public string FriendlyName => Info.FriendlyName;
        public string ShortGdiName => Info.ShortGdiName;
        public string ConnectorTypeName => Info.ConnectorTypeName;
        public string EffectiveResolutionText => Info.EffectiveResolutionText;
        public string PositionText => Info.ConnectionState == DisplayConnectionState.Active
            ? $"({Info.PositionX},{Info.PositionY})"
            : "—";
        public string EdidSummary => !string.IsNullOrWhiteSpace(Info.EdidManufacturerCode)
            ? $"{Info.EdidManufacturerCode}-{Info.EdidProductCodeId:X4}"
            : "Không rõ";
        public string StateLabelVi => Info.StateLabelVi;
    }

    private readonly Func<IReadOnlyList<ManagedDisplayInfo>> _refreshDisplaysFunc;

    public ManagedDisplayInfo? SelectedDisplayForBinding { get; private set; }

    public SmartDisplayBindingWindow(Func<IReadOnlyList<ManagedDisplayInfo>> refreshDisplaysFunc)
    {
        InitializeComponent();
        _refreshDisplaysFunc = refreshDisplaysFunc;
        ReloadDisplays();
    }

    private void ReloadDisplays()
    {
        IReadOnlyList<ManagedDisplayInfo> list = _refreshDisplaysFunc();
        DisplaysGrid.ItemsSource = list.Select(d => new DisplayRowViewModel(d)).ToList();
        ConfirmBindButton.IsEnabled = false;
        SelectionHintText.Text = $"Đã phát hiện {list.Count} màn hình (bao gồm Active và Inactive Connected). Hãy chọn đúng Dummy Plug (không phải màn hình chính).";
    }

    private void DisplaysGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DisplaysGrid.SelectedItem is not DisplayRowViewModel row)
        {
            ConfirmBindButton.IsEnabled = false;
            return;
        }

        if (!DisplayIdentityService.CanBindDisplay(row.Info, out string reason))
        {
            ConfirmBindButton.IsEnabled = false;
            SelectionHintText.Text = $"KHÔNG THỂ LIÊN KẾT: {reason}";
            return;
        }

        ConfirmBindButton.IsEnabled = true;
        SelectionHintText.Text =
            $"Sẵn sàng liên kết: '{row.Info.FriendlyName}' ({row.Info.ConnectorTypeName}, {row.Info.EffectiveResolutionText}, " +
            $"EDID={row.EdidSummary}, Fingerprint={DisplayIdentityService.ComputeShortFingerprint(row.Info.ComputeFingerprintSha256())}).";
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => ReloadDisplays();

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        SelectedDisplayForBinding = null;
        DialogResult = false;
        Close();
    }

    private void OnConfirmBindClick(object sender, RoutedEventArgs e)
    {
        if (DisplaysGrid.SelectedItem is not DisplayRowViewModel row)
        {
            return;
        }

        if (!DisplayIdentityService.CanBindDisplay(row.Info, out string reason))
        {
            MessageBox.Show(this, reason, "Không thể liên kết", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Xác nhận bạn muốn WiredScreen quản lý màn hình sau?\n\n" +
            $"• Tên: {row.Info.FriendlyName} ({row.Info.ShortGdiName})\n" +
            $"• Cổng: {row.Info.ConnectorTypeName}\n" +
            $"• Độ phân giải: {row.Info.EffectiveResolutionText}\n" +
            $"• EDID: {row.EdidSummary}\n\n" +
            $"Ứng dụng sẽ KHÔNG tự động thay đổi cấu hình màn hình cho tới khi bạn chủ động bật 'Quản lý tự động'.",
            "Xác nhận liên kết Dummy Plug",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        SelectedDisplayForBinding = row.Info;
        DialogResult = true;
        Close();
    }
}
