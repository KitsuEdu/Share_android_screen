using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using WiredScreen.Core.Models;
using WiredScreen.Core.Services;
using WiredScreen.Display;
using WiredScreen.Display.Smart;

namespace WiredScreen.App.ViewModels;

public enum DisplayMethod { PhysicalMirror, DummyPlugExtend, VirtualDisplayExtend }

public sealed record DisplayMethodOption(DisplayMethod Method, string Label)
{
    public override string ToString() => Label;
}
public sealed record VirtualStopOption(VirtualDisplayStopPolicy Policy, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel
{
    private static readonly string VirtualBindingPath = Path.Combine(AppDataPaths.Root, "display-profiles", "virtual-binding.json");
    private readonly WindowsDisplayConfigurationBackend _virtualBackend = new();
    private VirtualDisplayBinding? _virtualBinding;
    private VirtualDisplayTarget? _virtualCandidate;
    private string _virtualStatus = "Chọn Làm mới để tìm màn hình ảo.";
    private string _virtualDetails = string.Empty;
    private bool _virtualBusy;
    private bool _canAutoManageVirtual;
    private bool _autoManageVirtual;
    private DisplayMethodOption? _experimentalMethod;

    public IReadOnlyList<DisplayMethodOption> ExperimentalDisplayMethods { get; } =
    [
        new(DisplayMethod.PhysicalMirror, "Phản chiếu màn hình"),
        new(DisplayMethod.DummyPlugExtend, "Mở rộng bằng Dummy Plug"),
        new(DisplayMethod.VirtualDisplayExtend, "Mở rộng bằng màn hình ảo (Thử nghiệm)")
    ];

    public DisplayMethodOption ExperimentalDisplayMethod
    {
        get => _experimentalMethod ?? ExperimentalDisplayMethods.FirstOrDefault(o => o.Method == _userSettings.Current.DisplayMethod)
            ?? ExperimentalDisplayMethods[1];
        set
        {
            if (value is null || Equals(ExperimentalDisplayMethod, value) || IsBusy || _virtualBusy || _streamingCoordinator.IsStreaming)
            {
                OnPropertyChanged();
                return;
            }
            _experimentalMethod = value;
            _userSettings.Update(s => s.DisplayMethod = value.Method);
            if (value.Method != DisplayMethod.DummyPlugExtend && IsAutoManageDisplayEnabled)
                IsAutoManageDisplayEnabled = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsVirtualDisplayMethod));
            OnPropertyChanged(nameof(IsOtherDisplayMethod));
            OnPropertyChanged(nameof(IsDummyPlugMethod));
            if (IsVirtualDisplayMethod)
            {
                SelectedDisplaySource = null;
                _ = RefreshVirtualDisplayCommandAsync();
            }
            else
                RefreshDisplaySources();
        }
    }

    public bool IsVirtualDisplayMethod => ExperimentalDisplayMethod.Method == DisplayMethod.VirtualDisplayExtend;
    public bool IsOtherDisplayMethod => !IsVirtualDisplayMethod;
    public bool IsDummyPlugMethod => ExperimentalDisplayMethod.Method == DisplayMethod.DummyPlugExtend;
    public bool CanAutoManageVirtual
    {
        get => _canAutoManageVirtual;
        private set { _canAutoManageVirtual = value; OnPropertyChanged(); }
    }
    public bool AutoManageVirtual
    {
        get => _autoManageVirtual;
        set
        {
            if (!VirtualActionsEnabled || (value && !CanAutoManageVirtual)) { OnPropertyChanged(); return; }
            if (_autoManageVirtual == value) return;
            _autoManageVirtual = value;
            OnPropertyChanged();
            _ = RefreshVirtualDisplayCommandAsync();
        }
    }
    public IReadOnlyList<VirtualStopOption> VirtualStopOptions { get; } =
    [
        new(VirtualDisplayStopPolicy.RestorePreSession, "Khôi phục trạng thái trước phiên"),
        new(VirtualDisplayStopPolicy.DisableVirtualDisplay, "Tắt màn hình ảo"),
        new(VirtualDisplayStopPolicy.KeepAlwaysActive, "Giữ màn hình hoạt động")
    ];
    public VirtualStopOption? SelectedVirtualStop { get; set; }
    public ObservableCollection<VirtualDisplayTarget> VirtualDisplayTargets { get; } = [];
    public VirtualDisplayTarget? VirtualCandidate
    {
        get => _virtualCandidate;
        set { _virtualCandidate = value; OnPropertyChanged(); }
    }

    public string VirtualStatus { get => _virtualStatus; private set { _virtualStatus = value; OnPropertyChanged(); } }
    public string VirtualDetails { get => _virtualDetails; private set { _virtualDetails = value; OnPropertyChanged(); } }
    public bool VirtualActionsEnabled => !_virtualBusy && !IsBusy && !_streamingCoordinator.IsStreaming;

    public RelayCommand RefreshVirtualCommand => new(RefreshVirtualDisplayCommandAsync);
    public RelayCommand BindVirtualCommand => new(BindVirtualAsync);
    public RelayCommand UnbindVirtualCommand => new(UnbindVirtualAsync);
    public RelayCommand PreviewVirtualCommand => new(PreviewVirtualAsync);
    public RelayCommand TestVirtualCommand => new(() => ChangeVirtualAsync(VirtualOperation.Test));
    public RelayCommand Virtual60HzCommand => new(() => ChangeVirtualAsync(VirtualOperation.Refresh60));
    public RelayCommand RestoreVirtualCommand => new(() => ChangeVirtualAsync(VirtualOperation.Restore));

    private VirtualDisplayBinding? ReadVirtualBinding()
    {
        if (_virtualBinding is not null) return _virtualBinding;
        try
        {
            return _virtualBinding = File.Exists(VirtualBindingPath)
                ? JsonSerializer.Deserialize<VirtualDisplayBinding>(File.ReadAllText(VirtualBindingPath)) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task RefreshVirtualDisplayCommandAsync()
    {
        await RunVirtualUiAsync(async () =>
        {
            var binding = ReadVirtualBinding();
            var selectedIdentity = VirtualCandidate?.Identity;
            var (discovery, conflict, sources, verified) = await Task.Run(() =>
                (_virtualBackend.DiscoverMttDisplays(), WindowsDisplayConfigurationBackend.HasTwinDeskConflict(),
                 new ExistingDisplayProvider().GetSources(), binding is not null && _virtualBackend.HasVerifiedMttLifecycle(binding)));
            VirtualDisplayTargets.Clear();
            foreach (var target in discovery.Targets) VirtualDisplayTargets.Add(target);
            var owned = binding is null ? null : WindowsDisplayConfigurationBackend.ResolveMttBinding(binding, discovery.Targets);
            CanAutoManageVirtual = owned is not null && verified && !conflict;
            if (!CanAutoManageVirtual && _autoManageVirtual)
            {
                _autoManageVirtual = false;
                OnPropertyChanged(nameof(AutoManageVirtual));
            }
            VirtualCandidate = selectedIdentity is null ? owned : discovery.Targets.FirstOrDefault(t => t.Identity == selectedIdentity) ?? owned;
            VirtualStatus = owned is null ? binding is null ? discovery.Status : "Cần liên kết lại" :
                conflict ? "TwinDesk đang chạy · Chỉ dùng làm nguồn phát" :
                owned.Display.ConnectionState == DisplayConnectionState.Active ? "Đang hoạt động" : "Chưa kích hoạt";
            VirtualDetails = owned is null ? "Chọn đúng màn hình ảo và liên kết để dùng cho WiredScreen." :
                owned.Label + (CanAutoManageVirtual ? "" : " · Không thể quản lý tự động") +
                (owned.Display.ConnectionState == DisplayConnectionState.Active ? "\nMode Windows: " +
                    string.Join(" · ", owned.Display.SupportedModes.GroupBy(m => (m.Width, m.Height)).Select(g =>
                        $"{g.Key.Width}×{g.Key.Height} ({string.Join(", ", g.Select(m => m.RefreshRateHz))} Hz)")) : "");
            if (IsVirtualDisplayMethod && !_streamingCoordinator.IsStreaming)
                SelectedDisplaySource = GetVirtualSource(owned, sources) ??
                    (owned is not null && AutoManageVirtual && owned.Display.ConnectionState == DisplayConnectionState.InactiveConnected
                        ? new DisplaySourceDescriptor("VIRTUAL_CCD_PENDING", owned.Label, DisplaySourceKind.VirtualDisplay,
                            string.Empty, false, true, owned.Display.NativeWidth, owned.Display.NativeHeight,
                            0, 0, 0, 100, owned.Display.Rotation)
                        : null);
        });
    }

    private async Task BindVirtualAsync()
    {
        if (VirtualCandidate is not { CanBind: true } candidate) return;
        if (System.Windows.MessageBox.Show($"Dành riêng màn hình này cho WiredScreen?\n\n{candidate.Label}",
            "Liên kết màn hình ảo", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        await RunVirtualUiAsync(async () =>
        {
            var decision = await Task.Run(() =>
            {
                var target = WindowsDisplayConfigurationBackend.ResolveMttBinding(candidate.Identity, _virtualBackend.DiscoverMttDisplays().Targets);
                if (target is null || WindowsDisplayConfigurationBackend.HasTwinDeskConflict())
                    throw new InvalidOperationException("Target chưa đủ điều kiện hoặc TwinDesk đang quản lý.");
                if (!target.HasDxgiOutput)
                    throw new InvalidOperationException("Hãy liên kết khi target active và có output DXGI.");
                var checks = _virtualBackend.PreviewMttDisplay(target.Identity);
                if (checks[0].Win32Result != 0)
                    throw new InvalidOperationException("Chưa xác minh được snapshot topology của màn hình.");
                Directory.CreateDirectory(Path.GetDirectoryName(VirtualBindingPath)!);
                string temp = VirtualBindingPath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(target.Identity));
                File.Move(temp, VirtualBindingPath, true);
                return target.Identity;
            });
            _virtualBinding = decision;
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    private async Task UnbindVirtualAsync()
    {
        await RunVirtualUiAsync(async () =>
        {
            if (WindowsDisplayConfigurationBackend.HasVirtualRecovery)
                throw new InvalidOperationException("Hãy khôi phục topology trước khi hủy liên kết.");
            await Task.Run(() => File.Delete(VirtualBindingPath));
            _virtualBinding = null;
            if (IsVirtualDisplayMethod) SelectedDisplaySource = null;
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    private async Task PreviewVirtualAsync()
    {
        if (ReadVirtualBinding() is not { } binding) return;
        await RunVirtualUiAsync(async () =>
        {
            var checks = await Task.Run(() => _virtualBackend.PreviewMttDisplay(binding));
            ShowVirtualReport(checks, "Xem trước topology");
        });
    }

    private enum VirtualOperation { Test, Refresh60, Restore }

    private async Task ChangeVirtualAsync(VirtualOperation operation)
    {
        if (!VirtualActionsEnabled || !IsVirtualDisplayMethod) return;
        var binding = ReadVirtualBinding();
        if (binding is null && operation != VirtualOperation.Restore) return;
        string action = operation switch
        {
            VirtualOperation.Test => "Tắt rồi bật lại màn hình ảo",
            VirtualOperation.Refresh60 => "Đặt màn hình ảo về 60 Hz",
            _ => "Khôi phục topology trước lúc thử"
        };
        if (System.Windows.MessageBox.Show($"{action}?\n\nXác nhận phiên phát đã dừng và target không có cửa sổ công việc.",
            "Xác nhận thay đổi màn hình", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        await RunVirtualUiAsync(async () =>
        {
            MarkManualStop();
            switch (operation)
            {
                case VirtualOperation.Test:
                    var result = await Task.Run(() => _virtualBackend.TestMttDisplayRoundTrip(binding!));
                    ShowVirtualReport(result.Checks, result.Detail);
                    break;
                case VirtualOperation.Refresh60:
                    await Task.Run(() => _virtualBackend.ApplyMttDisplay60Hz(binding!));
                    System.Windows.MessageBox.Show("Đã kiểm tra cấu hình 60 Hz. Dùng Khôi phục màn hình để về mode ban đầu.", "Màn hình ảo");
                    break;
                case VirtualOperation.Restore:
                    await Task.Run(_virtualBackend.RestoreMttDisplay);
                    break;
            }
        });
        await RefreshVirtualDisplayCommandAsync();
    }

    private async Task RunVirtualUiAsync(Func<Task> action)
    {
        if (!VirtualActionsEnabled) return;
        _virtualBusy = true;
        IsBusy = true;
        OnPropertyChanged(nameof(VirtualActionsEnabled));
        try { await action(); }
        catch (Exception ex) { VirtualStatus = ex.Message; AppendLog($"[Màn hình ảo] {ex.Message}"); }
        finally
        {
            _virtualBusy = false;
            IsBusy = false;
            OnPropertyChanged(nameof(VirtualActionsEnabled));
        }
    }

    private static void ShowVirtualReport(IEnumerable<VirtualCcdCheck> checks, string title)
    {
        var report = new StringBuilder(title).AppendLine().AppendLine("Định danh target: khớp chính xác PnP và CCD.");
        foreach (var check in checks)
        {
            report.AppendLine().AppendLine().AppendLine($"{check.Scenario} · Win32 {check.Win32Result?.ToString() ?? "—"}");
            report.AppendLine(check.Detail).AppendLine("Trước:");
            foreach (var p in check.Before) AppendPath(p);
            report.AppendLine("Đề xuất:");
            foreach (var p in check.Proposed) AppendPath(p);
        }
        var box = new System.Windows.Controls.TextBox { Text = report.ToString(), IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto, Padding = new Thickness(12) };
        box.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "PrimaryTextBrush");
        box.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "SurfaceSubtleBrush");
        var dialog = new Window { Title = "Kiểm tra màn hình ảo", Content = box, Width = 670, Height = 560,
            Owner = System.Windows.Application.Current.MainWindow, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.ShowDialog();

        void AppendPath(CcdPathReport p) => report.AppendLine(
            $"  {p.Name} [{p.Source}→{p.Target}] {p.Width}×{p.Height} @ {p.RefreshNumerator}/{p.RefreshDenominator} Hz " +
            $"({p.X}, {p.Y}) · Xoay {p.Rotation} · Chính {p.Primary} · Clone {p.Cloned} · Có target {p.TargetAvailable}");
    }

    private static DisplaySourceDescriptor? GetVirtualSource(VirtualDisplayTarget? target, IEnumerable<DisplaySourceDescriptor> sources)
    {
        if (target?.HasDxgiOutput != true) return null;
        var found = sources.Where(s => s.IsAvailable && !s.IsPrimary && string.Equals(
            s.DeviceName, target.Display.GdiDeviceName, StringComparison.OrdinalIgnoreCase)).ToArray();
        return found.Length == 1 ? found[0] with { Kind = DisplaySourceKind.VirtualDisplay } : null;
    }

    private Task<DisplaySourceDescriptor?> ResolveVirtualCaptureAsync(bool allowActivation = true)
    {
        var binding = ReadVirtualBinding();
        bool manage = allowActivation && AutoManageVirtual;
        var stop = SelectedVirtualStop?.Policy ?? VirtualDisplayStopPolicy.RestorePreSession;
        return Task.Run(() =>
        {
            try
            {
                if (binding is not null && manage)
                {
                    _virtualBackend.BeginMttSession(binding, stop);
                    DisplayLifecycleFileLogger.Write("VIRTUAL_CCD", $"SessionStarted StopPolicy={stop}");
                }
                var owned = binding is null ? null : WindowsDisplayConfigurationBackend.ResolveMttBinding(binding, _virtualBackend.DiscoverMttDisplays().Targets);
                return GetVirtualSource(owned, new ExistingDisplayProvider().GetSources());
            }
            catch (Exception ex) when (!allowActivation && ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                DisplayLifecycleFileLogger.Write("VIRTUAL_CCD", $"Topology requery failed: {ex.Message}");
                return null;
            }
        });
    }

    private bool VirtualOutputStillMatches(VirtualDisplayBinding binding, DisplaySourceDescriptor expected)
    {
        var target = WindowsDisplayConfigurationBackend.ResolveMttBinding(binding, _virtualBackend.DiscoverMttDisplays().Targets);
        var resolved = GetVirtualSource(target, new ExistingDisplayProvider().GetSources());
        return resolved is not null && resolved.DxgiAdapterIndex == expected.DxgiAdapterIndex &&
            resolved.DxgiOutputIndex == expected.DxgiOutputIndex &&
            string.Equals(resolved.DeviceName, expected.DeviceName, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> EndVirtualDisplaySessionAsync(bool rollbackOnly = false)
    {
        try
        {
            await Task.Run(() => _virtualBackend.EndMttSession(rollbackOnly)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            AppendLog($"[Màn hình ảo] {ex.Message}");
            RunOnUi(() =>
            {
                VirtualStatus = ex.Message;
                SetUiState(AppUiState.RecoveryRequired);
            });
            return false;
        }
    }
}
