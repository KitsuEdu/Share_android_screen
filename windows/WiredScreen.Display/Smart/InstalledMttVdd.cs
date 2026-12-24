using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace WiredScreen.Display.Smart;

[SupportedOSPlatform("windows")]
public sealed record InstalledMttVdd(string InstanceId, string Version, string PublishedInf, string PackageFingerprint)
{
    public bool MatchesCurrentDevice()
    {
        var current = VirtualDisplayProvider.QueryInstalledMttVddPnpDevice();
        return current.IsPresent && current.DeviceInstanceId == InstanceId && current.DriverVersion == Version &&
               current.PublishedInf == PublishedInf;
    }

    public static (bool IsPresent, bool IsDisabled, string? InstanceId, string? DriverVersion) ProbeDevice()
    {
        var pnp = VirtualDisplayProvider.QueryInstalledMttVddPnpDevice();
        return (pnp.IsPresent, pnp.ProblemCode == 22, pnp.DeviceInstanceId, pnp.DriverVersion);
    }

    public static InstalledMttVdd Verify()
    {
        var pnp = VirtualDisplayProvider.QueryInstalledMttVddPnpDevice();
        if (!pnp.IsPresent || pnp.HasProblem || pnp.DriverVersion != "11.30.4.434" ||
            pnp.DeviceInstanceId is not { } instance ||
            !Regex.IsMatch(instance, @"\AROOT\\DISPLAY\\[0-9A-F]+\z", RegexOptions.IgnoreCase) ||
            pnp.PublishedInf is not { } published || !Regex.IsMatch(published, @"\Aoem\d+\.inf\z", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Cần driver MttVDD tương thích 11.30.4.434 đang hoạt động.");

        string windows = Path.GetDirectoryName(Environment.SystemDirectory)!;
        string publishedPath = Path.Combine(windows, "INF", published);
        var sourcePath = new StringBuilder(1024);
        if (!SetupGetInfDriverStoreLocationW(publishedPath, IntPtr.Zero, null, sourcePath, sourcePath.Capacity, out _))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        string inf = Path.GetFullPath(sourcePath.ToString());
        string driverStore = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository") + Path.DirectorySeparatorChar;
        if (!inf.StartsWith(driverStore, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(inf).Equals("mttvdd.inf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("INF đang dùng không thuộc gói MttVDD trong Driver Store.");

        string package = Path.GetDirectoryName(inf)!;
        string catalog = Path.Combine(package, "MttVDD.cat");
        string dll = Path.Combine(package, "MttVDD.dll");
        string infHash = VddPackageVerifier.ComputeFileSha256Hex(inf);
        if (infHash != VddPackageVerifier.ComputeFileSha256Hex(publishedPath) ||
            !VddPackageVerifier.VerifyInstalledCatalog(catalog, inf, dll))
            throw new InvalidOperationException("Không xác minh được Authenticode hoặc thành viên INF/DLL trong catalog của driver.");

        return new(instance, pnp.DriverVersion, published,
            string.Join(":", infHash, VddPackageVerifier.ComputeFileSha256Hex(dll),
                VddPackageVerifier.ComputeFileSha256Hex(catalog)));
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupGetInfDriverStoreLocationW(string fileName, IntPtr alternatePlatform,
        string? localeName, StringBuilder returnBuffer, int bufferSize, out int requiredSize);
}
