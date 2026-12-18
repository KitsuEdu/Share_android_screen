using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Transport.Adb;

/// <summary>
/// Tự động tìm kiếm đường dẫn ADB (qua ANDROID_HOME, ANDROID_SDK_ROOT, PATH, hoặc thư mục SDK cục bộ của user)
/// mà không hardcode đường dẫn riêng của máy nào. Chỉ thao tác trên đúng serial đã chỉ định,
/// không chạy <c>adb kill-server</c> và không chạy <c>adb reverse --remove-all</c>.
/// </summary>
public sealed class AdbClient : IDeviceDiscovery
{
    public string? ResolvedAdbPath { get; private set; }

    public AdbClient(string? explicitAdbPath = null)
    {
        ResolvedAdbPath = ResolveAdbExecutable(explicitAdbPath);
    }

    public static string? ResolveAdbExecutable(string? preferredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath))
        {
            return preferredPath;
        }

        string?[] sdkEnvVars =
        [
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
        ];

        foreach (string? envRoot in sdkEnvVars)
        {
            if (!string.IsNullOrWhiteSpace(envRoot))
            {
                string candidate = Path.Combine(envRoot, "platform-tools", "adb.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "adb.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Bỏ qua mục PATH không hợp lệ
                }
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            string defaultSdkAdb = Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");
            if (File.Exists(defaultSdkAdb))
            {
                return defaultSdkAdb;
            }
        }

        return null;
    }

    public async Task<string> GetAdbVersionAsync(CancellationToken cancellationToken = default)
    {
        ResolvedAdbPath ??= ResolveAdbExecutable();
        if (string.IsNullOrWhiteSpace(ResolvedAdbPath))
        {
            return "Không tìm thấy ADB";
        }

        (int exitCode, string stdout, string stderr) = await RunAdbAsync(["version"], cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            return $"Lỗi ADB: {stderr.Trim()}";
        }

        string firstLine = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "ADB sẵn sàng";
        return firstLine.Trim();
    }

    public async Task<IReadOnlyList<AndroidDeviceInfo>> GetConnectedUsbDevicesAsync(CancellationToken cancellationToken = default)
    {
        ResolvedAdbPath ??= ResolveAdbExecutable();
        if (string.IsNullOrWhiteSpace(ResolvedAdbPath))
        {
            return Array.Empty<AndroidDeviceInfo>();
        }

        (int exitCode, string stdout, _) = await RunAdbAsync(["devices", "-l"], cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            return Array.Empty<AndroidDeviceInfo>();
        }

        var devices = new List<AndroidDeviceInfo>();
        string[] lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith('*'))
            {
                continue;
            }

            string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                continue;
            }

            string serial = tokens[0];
            string state = tokens[1];

            // Bỏ qua kết nối mạng TCP/IP (ví dụ 192.168.x.x:5555) và máy ảo emulator-5554
            bool isNetworkOrEmulator = serial.Contains(':') || serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);

            string model = string.Empty;
            string product = string.Empty;
            string deviceCode = string.Empty;
            string transportId = string.Empty;

            for (int i = 2; i < tokens.Length; i++)
            {
                int sep = tokens[i].IndexOf(':');
                if (sep <= 0)
                {
                    continue;
                }

                string k = tokens[i][..sep];
                string v = tokens[i][(sep + 1)..];
                switch (k)
                {
                    case "model":
                        model = v.Replace('_', ' ');
                        break;
                    case "product":
                        product = v;
                        break;
                    case "device":
                        deviceCode = v;
                        break;
                    case "transport_id":
                        transportId = v;
                        break;
                }
            }

            var info = new AndroidDeviceInfo(
                Serial: serial,
                State: state,
                Model: model,
                Product: product,
                DeviceCode: deviceCode,
                TransportId: transportId,
                IsUsbTransport: !isNetworkOrEmulator);

            if (info.IsUsbTransport)
            {
                if (info.IsAuthorized)
                {
                    info = await EnrichDeviceDetailsAsync(info, cancellationToken).ConfigureAwait(false);
                }

                devices.Add(info);
            }
        }

        return devices;
    }

    public async Task<AndroidDeviceInfo> EnrichDeviceDetailsAsync(AndroidDeviceInfo device, CancellationToken cancellationToken = default)
    {
        if (!device.IsAuthorized)
        {
            return device;
        }

        string brand = await GetPropAsync(device.Serial, "ro.product.manufacturer", cancellationToken).ConfigureAwait(false);
        string marketName = await GetPropAsync(device.Serial, "ro.product.marketname", cancellationToken).ConfigureAwait(false);
        string roModel = await GetPropAsync(device.Serial, "ro.product.model", cancellationToken).ConfigureAwait(false);
        string androidVer = await GetPropAsync(device.Serial, "ro.build.version.release", cancellationToken).ConfigureAwait(false);
        string sdkStr = await GetPropAsync(device.Serial, "ro.build.version.sdk", cancellationToken).ConfigureAwait(false);
        string abi = await GetPropAsync(device.Serial, "ro.product.cpu.abi", cancellationToken).ConfigureAwait(false);

        string displayModel = !string.IsNullOrWhiteSpace(marketName)
            ? marketName
            : (!string.IsNullOrWhiteSpace(roModel) ? $"{brand} {roModel}".Trim() : device.Model);

        (int? width, int? height) = await QueryPhysicalResolutionAsync(device.Serial, cancellationToken).ConfigureAwait(false);
        int? density = await QueryDensityAsync(device.Serial, cancellationToken).ConfigureAwait(false);

        int? api = int.TryParse(sdkStr, out int parsedApi) ? parsedApi : null;

        // Quy chuẩn landscape cho chế độ màn hình mở rộng
        if (width.HasValue && height.HasValue && height.Value > width.Value)
        {
            (width, height) = (height, width);
        }

        return device with
        {
            Model = displayModel,
            Width = width,
            Height = height,
            DensityDpi = density,
            AndroidVersion = string.IsNullOrWhiteSpace(androidVer) ? null : androidVer,
            ApiLevel = api,
            Abi = string.IsNullOrWhiteSpace(abi) ? null : abi
        };
    }

    public async Task SetupReverseTunnelAsync(string serial, int remoteAndroidPort, int localWindowsPort, CancellationToken cancellationToken = default)
    {
        ValidateSerial(serial);
        (int code, _, string err) = await RunAdbAsync(
            ["-s", serial, "reverse", $"tcp:{remoteAndroidPort}", $"tcp:{localWindowsPort}"],
            cancellationToken).ConfigureAwait(false);

        if (code != 0)
        {
            throw new InvalidOperationException($"Không thể tạo ADB reverse tunnel cho thiết bị {AndroidDeviceInfo.MaskSerial(serial)}: {err.Trim()}");
        }
    }

    /// <summary>
    /// Chỉ gỡ đúng cổng mapping do WiredScreen tạo trên thiết bị đã chọn.
    /// Tuyệt đối không gọi <c>--remove-all</c>.
    /// </summary>
    public async Task RemoveReverseTunnelAsync(string serial, int remoteAndroidPort, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        await RunAdbAsync(
            ["-s", serial, "reverse", "--remove", $"tcp:{remoteAndroidPort}"],
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetPropAsync(string serial, string propName, CancellationToken ct)
    {
        (int code, string stdout, _) = await RunAdbAsync(["-s", serial, "shell", "getprop", propName], ct).ConfigureAwait(false);
        return code == 0 ? stdout.Trim() : string.Empty;
    }

    private async Task<(int? Width, int? Height)> QueryPhysicalResolutionAsync(string serial, CancellationToken ct)
    {
        (int code, string stdout, _) = await RunAdbAsync(["-s", serial, "shell", "wm", "size"], ct).ConfigureAwait(false);
        if (code != 0)
        {
            return (null, null);
        }

        Match match = Regex.Match(stdout, @"Physical size:\s*(\d+)x(\d+)", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            match = Regex.Match(stdout, @"(\d+)x(\d+)");
        }

        if (match.Success &&
            int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
            int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
        {
            return (w, h);
        }

        return (null, null);
    }

    private async Task<int?> QueryDensityAsync(string serial, CancellationToken ct)
    {
        (int code, string stdout, _) = await RunAdbAsync(["-s", serial, "shell", "wm", "density"], ct).ConfigureAwait(false);
        if (code != 0)
        {
            return null;
        }

        Match match = Regex.Match(stdout, @"(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out int dpi) ? dpi : null;
    }

    private static void ValidateSerial(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new ArgumentException("Phải chỉ định rõ serial thiết bị Android để tránh thao tác nhầm thiết bị khác.", nameof(serial));
        }
    }

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunAdbAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ResolvedAdbPath ??= ResolveAdbExecutable();
        if (string.IsNullOrWhiteSpace(ResolvedAdbPath) || !File.Exists(ResolvedAdbPath))
        {
            return (-1, string.Empty, "Không tìm thấy tệp thực thi adb.exe.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = ResolvedAdbPath,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = new Process { StartInfo = psi };
        proc.Start();

        Task<string> outTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errTask = proc.StandardError.ReadToEndAsync(cancellationToken);

        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
    }
}
