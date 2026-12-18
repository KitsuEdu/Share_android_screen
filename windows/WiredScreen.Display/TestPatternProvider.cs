using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Cung cấp các nguồn hình ảnh tổng hợp an toàn (Test Pattern nội bộ &amp; Cửa sổ thử nghiệm Windows thực tế)
/// để kiểm chứng toàn bộ pipeline Video Streaming mà không chạm vào màn hình chứa dữ liệu công việc.
/// </summary>
public sealed class TestPatternProvider : IDisplayProvider
{
    public const string InternalPatternSourceId = "SYNTHETIC:TEST_PATTERN";
    public const string TestWindowSourceId = "SYNTHETIC:TEST_WINDOW";

    public string ProviderName => "Synthetic Test Pattern & Test Window Provider";

    public IReadOnlyList<DisplaySourceDescriptor> GetSources()
    {
        return
        [
            new DisplaySourceDescriptor(
                Id: InternalPatternSourceId,
                DisplayName: "Test Pattern chuyển động nội bộ (Level 1)",
                Kind: DisplaySourceKind.SyntheticTestPattern,
                DeviceName: "InternalGenerator",
                IsPrimary: false,
                IsAvailable: true,
                Width: 1340,
                Height: 800,
                DesktopLeft: 0,
                DesktopTop: 0,
                RefreshRateHz: 60,
                DpiScalePercent: 100,
                Orientation: DisplayOrientationKind.Landscape),

            new DisplaySourceDescriptor(
                Id: TestWindowSourceId,
                DisplayName: "Cửa sổ thử nghiệm Windows (Level 2)",
                Kind: DisplaySourceKind.SyntheticTestWindow,
                DeviceName: "WiredScreenTestWindow",
                IsPrimary: false,
                IsAvailable: true,
                Width: 1340,
                Height: 800,
                DesktopLeft: 0,
                DesktopTop: 0,
                RefreshRateHz: 60,
                DpiScalePercent: 100,
                Orientation: DisplayOrientationKind.Landscape)
        ];
    }
}
