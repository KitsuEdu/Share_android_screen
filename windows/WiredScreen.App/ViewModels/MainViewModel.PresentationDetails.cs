using WiredScreen.Core.Models;
using WiredScreen.Display.Smart;

namespace WiredScreen.App.ViewModels;

public sealed record VirtualResolutionChoice(int Width, int Height, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel
{
    private static readonly VirtualResolutionChoice AutoVirtualResolution = new(0, 0, "Tự động theo máy tính bảng");
    public IReadOnlyList<VirtualResolutionChoice> VirtualResolutions { get; private set; } = [AutoVirtualResolution];
    public VirtualResolutionChoice SelectedVirtualResolution
    {
        get
        {
            var settings = CurrentVirtualTabletPreferences;
            return VirtualResolutions.FirstOrDefault(m => m.Width == settings.VirtualWidth && m.Height == settings.VirtualHeight)
                ?? (settings.VirtualWidth > 0 ? new(settings.VirtualWidth, settings.VirtualHeight,
                    $"{settings.VirtualWidth} × {settings.VirtualHeight} (đã lưu)") : AutoVirtualResolution);
        }
        set
        {
            if (value is null || !VirtualActionsEnabled) return;
            SaveActiveTabletPrefs(p => { p.VirtualWidth = value.Width; p.VirtualHeight = value.Height; });
            OnPropertyChanged();
        }
    }

    private void RefreshVirtualResolutionChoices(VirtualDisplayTarget? owned)
    {
        var choices = new List<VirtualResolutionChoice> { AutoVirtualResolution };
        var tablet = _transport.IsClientAuthenticated ? _transport.RemoteDeviceInfo : null;
        if (owned?.HasDxgiOutput == true && (_userSettings.Current.LastVirtualModesBinding != owned.Identity ||
            !_userSettings.Current.LastVirtualModes.SequenceEqual(owned.Display.SupportedModes)))
            _userSettings.Update(s => { s.LastVirtualModesBinding = owned.Identity; s.LastVirtualModes = owned.Display.SupportedModes.ToList(); });
        if (owned is not null && _userSettings.Current.LastVirtualModesBinding == owned.Identity)
            choices.AddRange(_userSettings.Current.LastVirtualModes.Select(m => (m.Width, m.Height)).Distinct().Select(m =>
                new VirtualResolutionChoice(m.Width, m.Height, $"{m.Width} × {m.Height}" +
                    (m.Width == tablet?.ScreenWidth && m.Height == tablet?.ScreenHeight ? " · Khuyên dùng" : ""))));
        var selected = SelectedVirtualResolution;
        if (selected.Width > 0 && !choices.Any(c => c.Width == selected.Width && c.Height == selected.Height))
            choices.Add(new(selected.Width, selected.Height, $"{selected.Width} × {selected.Height} (đã lưu)"));
        VirtualResolutions = choices;
        OnPropertyChanged(nameof(VirtualResolutions));
        OnPropertyChanged(nameof(SelectedVirtualResolution));
    }

    public string VerifiedPresentationDetails
    {
        get
        {
            var tab = _transport.IsClientAuthenticated ? _transport.RemoteDeviceInfo : null;
            var cfg = _streamingCoordinator.IsStreaming ? _streamingCoordinator.ActiveConfiguration : null;
            var stats = cfg is null ? null : _lastClientStats;
            var src = cfg is null ? null : _verifiedPresentationSource;
            string Size(int w, int h) => w > 0 && h > 0 ? $"{w} × {h}" : "Chưa xác định";
            string zoom = stats is { SurfaceLayoutWidthPx: > 0, SurfaceLayoutHeightPx: > 0, DecodedCropWidth: > 0, DecodedCropHeight: > 0 } && cfg is not null
                ? (cfg.SourceWidth == cfg.StreamWidth && cfg.SourceHeight == cfg.StreamHeight &&
                   stats.SurfaceLayoutWidthPx == stats.DecodedCropWidth && stats.SurfaceLayoutHeightPx == stats.DecodedCropHeight
                    ? "1:1" : "Có đổi kích thước") : "Chưa xác định";
            return $"Màn hình Windows: {Size(src?.Width ?? 0, src?.Height ?? 0)}\n" +
                $"Nguồn thu: {Size(cfg?.SourceWidth ?? 0, cfg?.SourceHeight ?? 0)}\n" +
                $"Hình ảnh truyền đi: {Size(cfg?.StreamWidth ?? 0, cfg?.StreamHeight ?? 0)}\n" +
                $"Video giải mã: {Size(stats?.DecodedCropWidth ?? 0, stats?.DecodedCropHeight ?? 0)}\n" +
                $"Màn hình máy tính bảng: {Size(tab?.ScreenWidth ?? 0, tab?.ScreenHeight ?? 0)}\n" +
                $"Vùng hiển thị Android: {Size(stats?.SurfaceLayoutWidthPx ?? 0, stats?.SurfaceLayoutHeightPx ?? 0)}\n" +
                $"Tần số quét Windows: {(src?.RefreshRateHz > 0 ? $"{src.RefreshRateHz} Hz" : "Chưa xác định")}\n" +
                $"Tốc độ hiển thị thực tế: {(stats is not null ? $"{stats.RenderedFps:0.0} FPS" : "Chưa xác định")}\n" +
                $"Thu phóng: {zoom}" + (cfg is not null && IsVirtualDisplayMethod && _virtualModeNote is { } note ? $"\n{note}" : "");
        }
    }

    private DisplaySourceDescriptor? _verifiedPresentationSource;
    private string? _virtualModeNote;
    private TabletUserPreferences CurrentVirtualTabletPreferences => string.IsNullOrEmpty(_activeTabletKey)
        ? _userSettings.Current.DefaultTablet : _userSettings.GetOrCreateTabletPreferences(_activeTabletKey);
}
