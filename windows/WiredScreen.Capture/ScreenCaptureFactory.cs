using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Capture;

[SupportedOSPlatform("windows")]
public static class ScreenCaptureFactory
{
    public static IScreenCapture Create(DisplaySourceDescriptor source, int preferredWidth, int preferredHeight)
    {
        if (!source.IsAvailable)
        {
            throw new InvalidOperationException($"Nguồn hiển thị '{source.DisplayName}' hiện chưa khả dụng: {source.StatusReason}");
        }

        return source.Kind switch
        {
            DisplaySourceKind.SyntheticTestPattern => new SyntheticTestPatternCapture(preferredWidth, preferredHeight),
            DisplaySourceKind.SyntheticTestWindow => new Win32WindowCapture(source.WindowHandle),
            DisplaySourceKind.PhysicalMonitor or DisplaySourceKind.VirtualDisplay =>
                new DxgiDesktopDuplicationCapture(source.DxgiAdapterIndex, source.DxgiOutputIndex),
            _ => throw new NotSupportedException($"Không hỗ trợ loại nguồn hiển thị: {source.Kind}")
        };
    }
}
