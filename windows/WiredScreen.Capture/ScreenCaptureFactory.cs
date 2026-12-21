using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Capture;

[SupportedOSPlatform("windows")]
public static class ScreenCaptureFactory
{
    public static IScreenCapture Create(DisplaySourceDescriptor source, int preferredWidth, int preferredHeight, Func<bool>? verifyVirtualIdentity = null)
    {
        if (!source.IsAvailable)
        {
            throw new InvalidOperationException($"Nguồn hiển thị '{source.DisplayName}' hiện chưa khả dụng: {source.StatusReason}");
        }

        return source.Kind switch
        {
            DisplaySourceKind.SyntheticTestPattern => new SyntheticTestPatternCapture(preferredWidth, preferredHeight),
            DisplaySourceKind.SyntheticTestWindow => new Win32WindowCapture(source.WindowHandle),
            DisplaySourceKind.PhysicalMonitor =>
                new DxgiDesktopDuplicationCapture(source.DxgiAdapterIndex, source.DxgiOutputIndex),
            DisplaySourceKind.VirtualDisplay => new DxgiDesktopDuplicationCapture(source.DxgiAdapterIndex, source.DxgiOutputIndex,
                expectedOutputName: source.DeviceName, verifyOutputIdentity: verifyVirtualIdentity),
            _ => throw new NotSupportedException($"Không hỗ trợ loại nguồn hiển thị: {source.Kind}")
        };
    }
}
