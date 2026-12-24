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
public sealed record VirtualDisplayObservation(int Width, int Height, double RefreshHz, int X, int Y);
public sealed record VirtualRefreshOption(int Hertz, string Label) { public override string ToString() => Label; }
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
    private string _virtualStatus = "Đang tìm màn hình ảo…";
    private string _virtualDetails = string.Empty;
    private bool _virtualBusy;
    public bool IsProvisioningDriver { get; private set; }
    private bool _deferResolutionSetup;
    public bool ShowResolutionSetup => !_deferResolutionSetup && VirtualCandidate is { CanBind: true } target &&
        target.Identity.DriverVersion == "11.30.4.434" && DesiredVirtualModes().Any(m =>
            !target.Display.SupportedModes.Contains(m) &&
            !(_userSettings.Current.LastVirtualModesBinding == target.Identity && _userSettings.Current.LastVirtualModes.Contains(m)));
    public RelayCommand ProvisionVirtualModesCommand => new(() => ProvisionVirtualModesAsync(restore: false));
    public RelayCommand RestoreVirtualModesCommand => new(() => ProvisionVirtualModesAsync(restore: true));
    public RelayCommand DeferVirtualModesCommand => new(() =>
    {
        _deferResolutionSetup = true;
        OnPropertyChanged(nameof(ShowResolutionSetup));
        return Task.CompletedTask;
    });
    private bool _canAutoManageVirtual;
    private bool _virtualVerified;
    private Task? _virtualDiscovery;
    private bool _hasVirtualBinding;
    private string _virtualManageHint = "";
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
            _userSettings.Update(s =>
            {
                s.DisplayMethod = value.Method;
                if (_activeTabletKey is { } key && _transport.IsAuthenticatedDevice(SelectedDevice?.Serial))
                    _userSettings.GetOrCreateTabletPreferences(key).PreferredDisplayMethod = value.Method;
            });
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
        private set { _canAutoManageVirtual = value; OnPropertyChanged(); OnPropertyChanged(nameof(VirtualManagementEnabled)); }
    }
    public bool NeedsVirtualBinding => !_hasVirtualBinding;
    public bool VirtualManagementEnabled => CanAutoManageVirtual && VirtualActionsEnabled;
    public string VirtualManageHint { get => _virtualManageHint; private set { _virtualManageHint = value; OnPropertyChanged(); } }
    public bool AutoManageVirtual
    {
        get => CanAutoManageVirtual && _virtualVerified && _userSettings.Current.AutoManageVirtualDisplay;
        set
        {
            if (!VirtualActionsEnabled || value == AutoManageVirtual)
            {
                OnPropertyChanged();
                return;
            }
            if (value)
            {
                _ = ConfirmVirtualManagementAsync();
                return;
            }
            _userSettings.Update(s => s.AutoManageVirtualDisplay = false, immediate: true);
            OnPropertyChanged();
            _ = RefreshVirtualDisplayCommandAsync();
        }
    }

    public IReadOnlyList<VirtualStopOption> VirtualStopOptions { get; } =
    [
        new(VirtualDisplayStopPolicy.RestorePreSession, "Khôi phục trạng thái trước khi trình chiếu"),
        new(VirtualDisplayStopPolicy.DisableVirtualDisplay, "Tắt màn hình ảo"),
        new(VirtualDisplayStopPolicy.KeepAlwaysActive, "Luôn giữ màn hình ảo hoạt động")
    ];
    public VirtualStopOption SelectedVirtualStop
    {
        get => VirtualStopOptions.FirstOrDefault(o => o.Policy == _userSettings.Current.VirtualDisplayStopPolicy) ?? VirtualStopOptions[0];
        set
        {
            if (value is null || !VirtualActionsEnabled) { OnPropertyChanged(); return; }
            _userSettings.Update(s => s.VirtualDisplayStopPolicy = value.Policy);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<VirtualRefreshOption> VirtualRefreshOptions { get; } =
        [new(0, "Giữ tần số hiện tại"), new(60, "60 Hz")];

    public VirtualRefreshOption SelectedVirtualRefresh
    {
        get => VirtualRefreshOptions.FirstOrDefault(o => o.Hertz == (CurrentVirtualTabletPreferences.VirtualRefreshHz ?? _userSettings.Current.PreferredVirtualRefreshHz)) ?? VirtualRefreshOptions[0];
        set
        {
            if (value is null || !VirtualActionsEnabled) { OnPropertyChanged(); return; }
            SaveActiveTabletPrefs(p => p.VirtualRefreshHz = value.Hertz);
            OnPropertyChanged();
        }
    }

    public ObservableCollection<VirtualDisplayTarget> VirtualDisplayTargets { get; } = [];
    public bool HasVirtualTargets => VirtualDisplayTargets.Count > 0;
    public VirtualDisplayTarget? VirtualCandidate
    {
        get => _virtualCandidate;
        set { _virtualCandidate = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowResolutionSetup)); }
    }

    public string VirtualStatus { get => _virtualStatus; private set { _virtualStatus = value; OnPropertyChanged(); } }
    public string VirtualDetails { get => _virtualDetails; private set { _virtualDetails = value; OnPropertyChanged(); } }
    public bool VirtualActionsEnabled => !_virtualBusy && !IsBusy && !_streamingCoordinator.IsStreaming;

    private IReadOnlyList<DisplayModeInfo> DesiredVirtualModes()
    {
        var modes = MttVddProvisioningService.StandardModes;
        if (_transport.IsAuthenticatedDevice(SelectedDevice?.Serial) &&
            _transport.RemoteDeviceInfo is { NativeWidth: >= 320 and <= 3840, NativeHeight: >= 240 and <= 2160 } tablet &&
            tablet.NativeWidth % 2 == 0 && tablet.NativeHeight % 2 == 0)
            return modes.Append(new DisplayModeInfo(tablet.NativeWidth.Value, tablet.NativeHeight.Value, 60)).Distinct().ToArray();
        return modes;
    }

    private async Task ProvisionVirtualModesAsync(bool restore)
    {
        if (!IsVirtualDisplayMethod || !VirtualActionsEnabled || UiState == AppUiState.ReconnectingGracePeriod)
            return;
        await RunVirtualUiAsync(async () =>
        {
            IsProvisioningDriver = true;
            try
            {
                var service = new MttVddProvisioningService();
                var binding = ReadVirtualBinding();
                var desired = DesiredVirtualModes();
                var missing = restore ? [] : await Task.Run(() => service.Preview(desired));
                if (!restore && missing.Count == 0)
                {
                    VirtualStatus = "XML đã chứa các độ phân giải yêu cầu. Hãy làm mới để xem những mode Windows công bố.";
                    return;
                }
                string detail = restore ? "Khôi phục XML từ bản sao đã kiểm tra." :
                    "Bổ sung các độ phân giải sau:\n" + string.Join("\n", missing.Select(m => m.DisplayText));
                if (System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow,
                    detail + "\n\nMàn hình ảo có thể tạm ngắt. Hãy chuyển các cửa sổ khỏi màn hình ảo trước khi tiếp tục.",
                    "Thiết lập độ phân giải màn hình ảo", MessageBoxButton.OKCancel, MessageBoxImage.Warning)
                    != MessageBoxResult.OK) return;
                MttVddDisplaySnapshot result;
                try { result = await Task.Run(() => service.ExecuteAsync(binding, desired, restore)); }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    VirtualStatus = "Đã hủy xác nhận quản trị. XML chưa thay đổi.";
                    return;
                }
                _userSettings.Update(s =>
                {
                    s.LastVirtualModesBinding = result.Binding;
                    s.LastVirtualModes = result.Modes.ToList();
                }, immediate: true);
                await RefreshVirtualDisplayCommandAsync();
                RefreshTabletPresets();
                VirtualStatus = restore ? "Đã khôi phục cấu hình driver." : "Màn hình ảo đã được tối ưu";
                AppendLog($"[Thiết lập độ phân giải] {VirtualStatus}");
            }
            finally { IsProvisioningDriver = false; }
        });
    }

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

    private Task RefreshVirtualDisplayCommandAsync()
    {
        if (_isShuttingDown) return Task.CompletedTask;
        if (_virtualDiscovery is { IsCompleted: false }) return _virtualDiscovery;
        return _virtualDiscovery = DiscoverVirtualDisplaysAsync();
    }

    private async Task DiscoverVirtualDisplaysAsync()
    {
        try
        {
            var binding = ReadVirtualBinding();
            var selectedIdentity = VirtualCandidate?.Identity;
            var (discovery, conflict, sources, verified) = await Task.Run(() =>
                (_virtualBackend.DiscoverMttDisplays(), WindowsDisplayConfigurationBackend.HasTwinDeskConflict(),
                 new ExistingDisplayProvider().GetSources(), binding is not null && _virtualBackend.HasVerifiedMttLifecycle(binding)));
            if (_isShuttingDown) return;
            if (binding != ReadVirtualBinding())
            {
                // A link/unlink completed while the native query was running.
                await DiscoverVirtualDisplaysAsync();
                return;
            }

            VirtualDisplayTargets.Clear();
            foreach (var target in discovery.Targets) VirtualDisplayTargets.Add(target);
            OnPropertyChanged(nameof(HasVirtualTargets));
            var owned = binding is null ? null : WindowsDisplayConfigurationBackend.ResolveMttBinding(binding, discovery.Targets);
            var candidates = discovery.Targets.Where(t => t.CanBind).ToArray();
            VirtualCandidate = owned ?? candidates.FirstOrDefault(t => t.Identity == selectedIdentity) ??
                (candidates.Length == 1 ? candidates[0] : null);
            RefreshVirtualResolutionChoices(owned);
            _hasVirtualBinding = owned is not null;
            OnPropertyChanged(nameof(NeedsVirtualBinding));
            _virtualVerified = verified;
            CanAutoManageVirtual = owned is not null && !conflict && (verified || owned.HasDxgiOutput);
            OnPropertyChanged(nameof(AutoManageVirtual));
            var tablet = _transport.IsClientAuthenticated ? _transport.RemoteDeviceInfo : null;
            var state = VirtualDisplayDriverService.Classify(discovery.DriverPresent, discovery.ProblemCode,
                candidates.Length > 0, conflict, (owned ?? VirtualCandidate)?.Display.SupportedModes ?? [],
                tablet?.NativeWidth ?? tablet?.ScreenWidth ?? 0, tablet?.NativeHeight ?? tablet?.ScreenHeight ?? 0);
            VirtualStatus = VirtualDisplayDriverService.Describe(state);
            UpdateVirtualUiState(discovery.DriverPresent, discovery.ProblemCode, conflict, owned is not null,
                owned?.Display.ConnectionState == DisplayConnectionState.Active);
            if (state == VirtualDisplayDriverState.InstalledReady && owned is not null)
                VirtualStatus += owned.Display.ConnectionState == DisplayConnectionState.Active
                    ? " · Đã liên kết và đang hoạt động" : " · Đã liên kết, đầu ra đang tắt";
            VirtualManageHint = conflict ? "TwinDesk đang chạy. Thoát TwinDesk để cho phép tự quản lý." :
                owned is null ? "Liên kết màn hình ảo dành riêng cho WiredScreen để bật tự quản lý." :
                verified ? "" : owned.HasDxgiOutput ? "Bật công tắc để xác nhận phép thử bật/tắt một lần." :
                "Hãy bật màn hình ảo trong Windows rồi chọn Làm mới để xác minh lại.";
            VirtualDetails = owned?.Label ?? (candidates.Length > 1 ? "Chọn màn hình ảo dành riêng cho WiredScreen." :
                candidates.Length == 1 ? "Xác nhận liên kết màn hình đã tìm thấy." : discovery.Status);
            if (owned?.Display.ConnectionState == DisplayConnectionState.Active)
            {
                var d = owned.Display;
                var observed = new VirtualDisplayObservation(d.Width, d.Height, d.RefreshRateHz, d.PositionX, d.PositionY);
                if (observed != _userSettings.Current.LastKnownVirtualDisplay)
                    _userSettings.Update(s => s.LastKnownVirtualDisplay = observed);
            }
            else if (owned is not null && _userSettings.Current.LastKnownVirtualDisplay is { } last)
            {
                VirtualDetails += $"\nLần cuối: {last.Width} × {last.Height} · {last.RefreshHz:0.##} Hz";
            }
            if (IsVirtualDisplayMethod && !_streamingCoordinator.IsStreaming)
                SelectedDisplaySource = GetVirtualSource(owned, sources) ??
                    (owned is not null && AutoManageVirtual && verified && owned.Display.ConnectionState == DisplayConnectionState.InactiveConnected
                        ? new DisplaySourceDescriptor("VIRTUAL_CCD_PENDING", owned.Label, DisplaySourceKind.VirtualDisplay,
                            string.Empty, false, true, owned.Display.NativeWidth, owned.Display.NativeHeight,
                            0, 0, 0, 100, owned.Display.Rotation)
                        : null);
        }
        catch (Exception ex)
        {
            VirtualStatus = "Không đọc được màn hình ảo.";
            VirtualManageHint = ex.Message;
            CanAutoManageVirtual = false;
            OnPropertyChanged(nameof(AutoManageVirtual));
            if (IsVirtualDisplayMethod && !_streamingCoordinator.IsStreaming) SelectedDisplaySource = null;
            AppendLog($"[Màn hình ảo] {ex.Message}");
        }
    }

    private async Task ConfirmVirtualManagementAsync()
    {
        if (ReadVirtualBinding() is not { } binding || !CanAutoManageVirtual) return;
        var policy = _userSettings.Current.VirtualDisplayStopPolicy ?? VirtualDisplayStopPolicy.DisableVirtualDisplay;
        string label = VirtualStopOptions.First(o => o.Policy == policy).Label;
        bool verified = await Task.Run(() => _virtualBackend.HasVerifiedMttLifecycle(binding));
        if (!VirtualActionsEnabled || binding != ReadVirtualBinding()) return;
        string details = verified ? "" : "\nWiredScreen sẽ tạm tắt và bật lại màn hình ảo để xác minh. Hãy chuyển cửa sổ công việc khỏi màn hình đó.";
        if (System.Windows.MessageBox.Show($"Cho phép tự quản lý màn hình ảo?\nKhi dừng: {label}.{details}",
            "Tự quản lý màn hình ảo", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            OnPropertyChanged(nameof(AutoManageVirtual));
            return;
        }

        await RunVirtualUiAsync(async () =>
        {
            MarkManualStop();
            if (!verified)
            {
                var result = await Task.Run(() => _virtualBackend.TestMttDisplayRoundTrip(binding));
                if (!result.Passed) throw new InvalidOperationException(result.Detail);
            }
            if (!await Task.Run(() => _virtualBackend.HasVerifiedMttLifecycle(binding)))
                throw new InvalidOperationException("Cấu hình màn hình đã thay đổi. Hãy kiểm tra lại.");
            _userSettings.Update(s =>
            {
                s.AutoManageVirtualDisplay = true;
                s.VirtualDisplayStopPolicy ??= policy;
            }, immediate: true);
            OnPropertyChanged(nameof(SelectedVirtualStop));
        });
        OnPropertyChanged(nameof(AutoManageVirtual));
        if (_userSettings.Current.AutoManageVirtualDisplay) await RefreshVirtualDisplayCommandAsync();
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
        if (_virtualBinding == candidate.Identity && !AutoManageVirtual)
            await ConfirmVirtualManagementAsync();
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
        var stop = SelectedVirtualStop.Policy;
        int preferredRefresh = SelectedVirtualRefresh.Hertz;
        var requested = SelectedVirtualResolution;
        bool requirePresetMode = !CurrentVirtualTabletPreferences.ManualOverride &&
            CurrentVirtualTabletPreferences.RecommendedPreset is not null && requested.Width > 0;
        var tablet = _transport.IsClientAuthenticated ? _transport.RemoteDeviceInfo : null;
        var capabilities = _transport.RemoteCapabilities;
        int limitFps = SelectedFps.Fps;
        return Task.Run(() =>
        {
            try
            {
                if (binding is not null && manage && VirtualAutoEnableOnStream)
                {
                    _virtualBackend.BeginMttSession(binding, VirtualAutoDisableOnStop ? stop : VirtualDisplayStopPolicy.KeepAlwaysActive);
                    VirtualDisplayRecoveryHelper.StartWatcherForCurrentSession();
                    int width = requested.Width > 0 ? requested.Width : Math.Max(tablet?.ScreenWidth ?? 0, tablet?.ScreenHeight ?? 0);
                    int height = requested.Height > 0 ? requested.Height : Math.Min(tablet?.ScreenWidth ?? 0, tablet?.ScreenHeight ?? 0);
                    if (width > 0 && height > 0)
                    {
                        string mode = _virtualBackend.SelectMttSessionMode(binding, width, height,
                            preferredRefresh > 0 ? preferredRefresh : limitFps == 60 ? 60 : 0, requested.Width == 0,
                            Math.Min(3840, capabilities?.MaxSupportedWidth is > 0 ? capabilities.MaxSupportedWidth : 3840),
                            Math.Min(2160, capabilities?.MaxSupportedHeight is > 0 ? capabilities.MaxSupportedHeight : 2160));
                        AppendLog($"[Chế độ màn hình ảo] {mode}");
                        RunOnUi(() => { VirtualDetails = mode; _virtualModeNote = mode; });
                    }
                    else
                    {
                        const string reason = "Giữ mode Windows hiện tại. Chưa có kích thước tablet phù hợp với khả năng giải mã.";
                        AppendLog($"[Chế độ màn hình ảo] {reason}");
                        RunOnUi(() => { VirtualDetails = reason; _virtualModeNote = reason; });
                    }
                    DisplayLifecycleFileLogger.Write("VIRTUAL_CCD", $"SessionStarted StopPolicy={stop}");
                }
                var owned = binding is null ? null : WindowsDisplayConfigurationBackend.ResolveMttBinding(binding, _virtualBackend.DiscoverMttDisplays().Targets);
                if (allowActivation && owned is not null) RunOnUi(() => RefreshVirtualResolutionChoices(owned));
                var source = GetVirtualSource(owned, new ExistingDisplayProvider().GetSources());
                if (manage && requirePresetMode && (source is null || source.Width != requested.Width || source.Height != requested.Height ||
                    (preferredRefresh > 0 && Math.Abs(source.RefreshRateHz - preferredRefresh) > 0.5)))
                    throw new InvalidOperationException("Windows hoặc DXGI không xác nhận đúng chế độ đã đề xuất. Hãy xem lại cấu hình.");
                return source;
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
            VirtualDisplayRecoveryHelper.StopWatcher();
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
