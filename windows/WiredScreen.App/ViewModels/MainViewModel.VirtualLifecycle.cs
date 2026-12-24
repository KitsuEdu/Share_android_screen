using System.Windows;
using WiredScreen.Display.Smart;

namespace WiredScreen.App.ViewModels;

public sealed partial class MainViewModel
{
    private VirtualDisplayUiState _virtualUiState = VirtualDisplayUiState.DriverReady;

    public VirtualDisplayUiState VirtualUiState
    {
        get => _virtualUiState;
        private set
        {
            if (_virtualUiState == value) return;
            _virtualUiState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VirtualUiStateText));
        }
    }

    public string VirtualUiStateText => VirtualDisplayLifecycleText.Describe(_virtualUiState);

    public bool VirtualAutoEnableOnStream
    {
        get => _userSettings.Current.VirtualAutoEnableOnStream;
        set { _userSettings.Update(s => s.VirtualAutoEnableOnStream = value, immediate: true); OnPropertyChanged(); }
    }

    public bool VirtualAutoDisableOnStop
    {
        get => _userSettings.Current.VirtualAutoDisableOnStop;
        set { _userSettings.Update(s => s.VirtualAutoDisableOnStop = value, immediate: true); OnPropertyChanged(); }
    }

    public bool VirtualAutoDisableOnUsbLost
    {
        get => _userSettings.Current.VirtualAutoDisableOnUsbLost;
        set { _userSettings.Update(s => s.VirtualAutoDisableOnUsbLost = value, immediate: true); OnPropertyChanged(); }
    }

    public bool VirtualAutoCleanupOnExit
    {
        get => _userSettings.Current.VirtualAutoCleanupOnExit;
        set { _userSettings.Update(s => s.VirtualAutoCleanupOnExit = value, immediate: true); OnPropertyChanged(); }
    }

    public bool VirtualCheckStaleOnStartup
    {
        get => _userSettings.Current.VirtualCheckStaleOnStartup;
        set { _userSettings.Update(s => s.VirtualCheckStaleOnStartup = value, immediate: true); OnPropertyChanged(); }
    }

    public bool VirtualAutoRecoverOnWindowsLogin
    {
        get => _userSettings.Current.VirtualAutoRecoverOnWindowsLogin;
        set
        {
            _userSettings.Update(s => s.VirtualAutoRecoverOnWindowsLogin = value, immediate: true);
            OnPropertyChanged();
            AppendLog(value
                ? "[Màn hình ảo] Đã bật tùy chọn tự phục hồi khi đăng nhập Windows (không tự đăng ký Startup khi chưa xác nhận)."
                : "[Màn hình ảo] Đã tắt tùy chọn tự phục hồi khi đăng nhập Windows.");
        }
    }

    public RelayCommand EnableVirtualCommand => new(EnableVirtualDisplayAsync);
    public RelayCommand DisableVirtualCommand => new(DisableVirtualDisplayAsync);
    public RelayCommand CleanupStaleVirtualCommand => new(CleanupStaleVirtualAsync);
    public RelayCommand RestartVirtualDriverCommand => new(() => RunAdminDriverActionAsync(MttVddAdminOperation.Restart));
    public RelayCommand DisableVirtualDriverCommand => new(() => RunAdminDriverActionAsync(MttVddAdminOperation.Disable));
    public RelayCommand EnableVirtualDriverCommand => new(() => RunAdminDriverActionAsync(MttVddAdminOperation.Enable));

    private void UpdateVirtualUiState(bool driverPresent, uint problemCode, bool conflict, bool hasBound, bool isActive)
    {
        bool hasStale = _virtualBackend.HasStaleSessionJournal(out _, out _);
        bool hasRecovery = WindowsDisplayConfigurationBackend.HasVirtualRecovery;
        VirtualUiState = VirtualDisplayLifecycleText.Resolve(
            driverPresent: driverPresent,
            problemCode: problemCode,
            managedByOtherApp: conflict,
            hasRecoveryRequired: hasRecovery,
            hasStaleSession: hasStale,
            isStreaming: _streamingCoordinator.IsStreaming,
            hasBoundTarget: hasBound,
            isTargetActive: isActive);
    }

    private async Task EnableVirtualDisplayAsync()
    {
        var binding = ReadVirtualBinding();
        if (binding is null)
        {
            VirtualStatus = "Chưa liên kết màn hình ảo nào để bật.";
            return;
        }
        await RunVirtualUiAsync(async () =>
        {
            var result = await Task.Run(() => _virtualBackend.EnableVirtualDisplay(binding));
            VirtualStatus = result.Message;
            AppendLog($"[Màn hình ảo] {result.Message}");
            if (result.Ok) VirtualDisplayRecoveryHelper.StartWatcherForCurrentSession();
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    private async Task DisableVirtualDisplayAsync()
    {
        var binding = ReadVirtualBinding();
        if (binding is null)
        {
            VirtualStatus = "Chưa liên kết màn hình ảo nào để tắt.";
            return;
        }
        await RunVirtualUiAsync(async () =>
        {
            MarkManualStop();
            var result = await Task.Run(() => _virtualBackend.DisableVirtualDisplay(binding));
            VirtualStatus = result.Message;
            AppendLog($"[Màn hình ảo] {result.Message}");
            if (result.Ok) VirtualDisplayRecoveryHelper.StopWatcher();
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    private async Task CleanupStaleVirtualAsync()
    {
        var binding = ReadVirtualBinding();
        await RunVirtualUiAsync(async () =>
        {
            MarkManualStop();
            var result = await Task.Run(() => _virtualBackend.CleanupStaleVirtualDisplays(binding));
            VirtualStatus = result.Message;
            AppendLog($"[Dọn màn hình ảo] {result.Message}");
            if (result.Ok) VirtualDisplayRecoveryHelper.StopWatcher();
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    public async Task CleanupStaleVirtualForExitAsync()
    {
        if (!VirtualAutoCleanupOnExit) return;
        var binding = ReadVirtualBinding();
        try
        {
            var result = await Task.Run(() => _virtualBackend.CleanupStaleVirtualDisplays(binding)).ConfigureAwait(false);
            DisplayLifecycleFileLogger.Write("VIRTUAL_EXIT", $"Ok={result.Ok} Msg='{result.Message}'");
        }
        catch (Exception ex)
        {
            DisplayLifecycleFileLogger.Write("VIRTUAL_EXIT", $"Failed='{ex.Message}'");
        }
        finally
        {
            VirtualDisplayRecoveryHelper.StopWatcher();
        }
    }

    private async Task RunAdminDriverActionAsync(MttVddAdminOperation operation)
    {
        string actionName = operation switch
        {
            MttVddAdminOperation.Restart => "Khởi động lại driver màn hình ảo (MttVDD)",
            MttVddAdminOperation.Disable => "Vô hiệu hóa driver màn hình ảo (MttVDD)",
            MttVddAdminOperation.Enable => "Kích hoạt lại driver màn hình ảo (MttVDD)",
            _ => "Thao tác driver"
        };

        var confirm = System.Windows.MessageBox.Show(
            System.Windows.Application.Current.MainWindow,
            $"{actionName}?\n\nCảnh báo: Thao tác này ảnh hưởng toàn bộ adapter ảo MttVDD (bao gồm TwinDesk và các ứng dụng khác đang dùng driver này) và sẽ yêu cầu quyền Quản trị (UAC).\n\nBạn có muốn tiếp tục không?",
            "Xác nhận thao tác driver nâng cao",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        await RunVirtualUiAsync(async () =>
        {
            MarkManualStop();
            var (ok, message) = await MttVddAdminAction.InvokeElevatedAsync(operation);
            VirtualStatus = message;
            AppendLog($"[Driver MttVDD] Ok={ok}: {message}");
        });
        await RefreshVirtualDisplayCommandAsync();
    }
}
