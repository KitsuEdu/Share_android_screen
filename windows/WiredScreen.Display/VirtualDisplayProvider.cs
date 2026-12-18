using System.IO.Pipes;
using System.Text;
using System.Xml.Linq;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Adapter tích hợp cho trình điều khiển màn hình ảo mã nguồn mở <c>VirtualDrivers/Virtual-Display-Driver</c> (MIT, IddCx UMDF2, đã ký số).
/// - KHÔNG tự ý cài đặt driver trên máy tính công ty.
/// - Kiểm tra trung thực trạng thái cài đặt thông qua cấu hình <c>C:\VirtualDisplayDriver\vdd_settings.xml</c>
///   và Named Pipe điều khiển <c>\\.\pipe\MTTVirtualDisplayPipe</c>.
/// - Nếu driver chưa cài trên máy hiện tại, trả về trạng thái <c>UNVERIFIED / PENDING HOME INSTALL</c> và vô hiệu hóa chọn nguồn ảo.
/// </summary>
public sealed class VirtualDisplayProvider : IDisplayProvider
{
    public const string DefaultVddConfigPath = @"C:\VirtualDisplayDriver\vdd_settings.xml";
    public const string VddNamedPipeName = "MTTVirtualDisplayPipe";

    public string ProviderName => "Virtual-Display-Driver (IddCx UMDF2) Adapter";

    public VirtualDriverStatus InspectDriverStatus()
    {
        bool configExists = File.Exists(DefaultVddConfigPath);
        bool pipeReachable = ProbePipeExists(VddNamedPipeName);
        bool installed = configExists || pipeReachable;

        if (!installed)
        {
            return new VirtualDriverStatus(
                IsDriverInstalled: false,
                IsControlPipeReachable: false,
                DriverProjectName: "VirtualDrivers/Virtual-Display-Driver (MttVDD IddCx)",
                VerificationStatus: "UNVERIFIED (Chưa cài driver trên máy công ty — Chờ cài đặt trên PC ở nhà)",
                ConfigFilePath: DefaultVddConfigPath,
                Notes: "Theo nguyên tắc an toàn, không cài driver hệ thống trên máy công ty. Đã sẵn sàng cấu hình XML 1340x800@60Hz & điều khiển Named Pipe cho PC RTX 4060 ở nhà.");
        }

        return new VirtualDriverStatus(
            IsDriverInstalled: true,
            IsControlPipeReachable: pipeReachable,
            DriverProjectName: "VirtualDrivers/Virtual-Display-Driver (MttVDD IddCx)",
            VerificationStatus: pipeReachable ? "ACTIVE (Named Pipe kết nối được)" : "INSTALLED (Có cấu hình XML)",
            ConfigFilePath: DefaultVddConfigPath,
            Notes: "Driver màn hình ảo IddCx đã hiện diện trên hệ thống.");
    }

    public IReadOnlyList<DisplaySourceDescriptor> GetSources()
    {
        VirtualDriverStatus status = InspectDriverStatus();
        if (!status.IsDriverInstalled)
        {
            return
            [
                new DisplaySourceDescriptor(
                    Id: "VIRTUAL:VDD_PENDING",
                    DisplayName: "Màn hình ảo (Level 5 — Virtual Display 1340x800)",
                    Kind: DisplaySourceKind.VirtualDisplay,
                    DeviceName: "MttVDD",
                    IsPrimary: false,
                    IsAvailable: false,
                    Width: 1340,
                    Height: 800,
                    DesktopLeft: 0,
                    DesktopTop: 0,
                    RefreshRateHz: 60,
                    DpiScalePercent: 100,
                    Orientation: DisplayOrientationKind.Landscape,
                    StatusReason: "Chưa cài MttVDD IddCx trên máy công ty (PENDING HOME TEST)")
            ];
        }

        // Khi driver đã cài và bật màn hình ảo, ExistingDisplayProvider (DXGI) sẽ tự động thấy output ảo đó để capture trực tiếp bằng DXGI Desktop Duplication.
        return Array.Empty<DisplaySourceDescriptor>();
    }

    /// <summary>
    /// Tạo nội dung tệp cấu hình <c>vdd_settings.xml</c> chuẩn cho Galaxy Tab A9 (1340x800 @ 60Hz) và các độ phân giải dự phòng
    /// để sử dụng trên máy mục tiêu ở nhà. Không tự ghi vào ổ hệ thống nếu người dùng chưa yêu cầu.
    /// </summary>
    public static string GenerateTabA9VddSettingsXml(int monitorCount = 1)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("vdd_settings",
                new XElement("monitors", new XElement("count", Math.Clamp(monitorCount, 1, 4))),
                new XElement("global", new XElement("g_refresh_rate", 60)),
                new XElement("resolutions",
                    CreateResElement(1340, 800, 60),
                    CreateResElement(1280, 800, 60),
                    CreateResElement(1920, 1200, 60),
                    CreateResElement(2304, 1440, 60)),
                new XElement("options",
                    new XElement("CustomEdid", "false"),
                    new XElement("HardwareCursor", "true"),
                    new XElement("SDR10bit", "false"))));

        return doc.Declaration + Environment.NewLine + doc.ToString();
    }

    /// <summary>
    /// Gửi lệnh điều khiển động (ví dụ <c>setmonitorcount 1</c>, <c>setmonitorcount 0</c>, <c>reload</c>)
    /// qua Named Pipe <c>\\.\pipe\MTTVirtualDisplayPipe</c> khi chạy trên máy đã cài đặt MttVDD.
    /// </summary>
    public async Task<bool> TrySendPipeCommandAsync(string command, int timeoutMs = 1500, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        try
        {
            await using var pipe = new NamedPipeClientStream(".", VddNamedPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
            byte[] bytes = Encoding.UTF8.GetBytes(command.Trim() + "\n");
            await pipe.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static XElement CreateResElement(int width, int height, int hz) =>
        new("resolution",
            new XElement("width", width),
            new XElement("height", height),
            new XElement("refresh_rate", hz));

    private static bool ProbePipeExists(string pipeName)
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\", pipeName).Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
