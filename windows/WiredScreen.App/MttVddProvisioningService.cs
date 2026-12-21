using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using WiredScreen.Core.Services;
using WiredScreen.Display.Smart;

namespace WiredScreen.App;

internal sealed class MttVddProvisioningService
{
    internal static readonly IReadOnlyList<DisplayModeInfo> StandardModes = Array.AsReadOnly<DisplayModeInfo>(
        [new(1340, 800, 60), new(1920, 1200, 60), new(2304, 1440, 60), new(2560, 1600, 60)]);

    private static string BackupRoot => Path.Combine(AppDataPaths.Root, "driver-backups", "mttvdd");
    private static string Configuration => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,
        "VirtualDisplayDriver", "vdd_settings.xml");

    private readonly WindowsDisplayConfigurationBackend _backend = new();

    internal sealed record Plan(InstalledMttVdd Driver, MttVddDisplaySnapshot Baseline, byte[] Before, byte[] After,
        IReadOnlyList<DisplayModeInfo> Added, string? RecoveryDirectory = null);

    private sealed record Backup(InstalledMttVdd Driver, MttVddDisplaySnapshot Baseline, string BeforeHash, string AfterHash,
        IReadOnlyList<DisplayModeInfo> Added);

    public IReadOnlyList<DisplayModeInfo> Preview(IReadOnlyList<DisplayModeInfo> requested)
    {
        InstalledMttVdd.Verify();
        return MttVddModeConfiguration.Append60HzModes(ReadConfiguration(), requested).Added;
    }

    public async Task<MttVddDisplaySnapshot> ExecuteAsync(VirtualDisplayBinding? binding, IReadOnlyList<DisplayModeInfo> requested, bool restore)
    {
        var driver = InstalledMttVdd.Verify();
        bool activated = _backend.ActivateMttProvisioningTarget(binding);
        MttVddDisplaySnapshot? active = null;
        try
        {
            active = _backend.ReadMttProvisioningSnapshot(driver, binding);
            var plan = Prepare(binding, requested, restore);
            await ApplyAsync(plan);
            return _backend.ReadMttProvisioningSnapshot(driver, active.Binding);
        }
        finally
        {
            if (activated && active is not null)
                _backend.DeactivateMttProvisioningTarget(active, driver);
        }
    }

    private static byte[] ReadConfiguration()
    {
        CheckConfigurationPath();
        using var file = new FileStream(Configuration, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 262144) throw new InvalidDataException("Kích thước XML MttVDD không hợp lệ.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static void CheckConfigurationPath()
    {
        foreach (string path in new[] { Path.GetDirectoryName(Configuration)!, Configuration })
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Cấu hình MttVDD không được dùng liên kết hoặc điểm phân tích lại.");
    }

    public Plan Prepare(VirtualDisplayBinding? binding, IReadOnlyList<DisplayModeInfo> requested, bool restore)
    {
        if (WindowsDisplayConfigurationBackend.HasVirtualRecovery)
            throw new InvalidOperationException("Hãy kết thúc phiên và khôi phục topology màn hình ảo trước khi thiết lập driver.");
        var driver = InstalledMttVdd.Verify();
        var snapshot = _backend.ReadMttProvisioningSnapshot(driver, binding);
        var before = ReadConfiguration();
        if (!restore)
        {
            var missing = requested.Where(m => !snapshot.Modes.Any(s =>
                s.Width == m.Width && s.Height == m.Height && s.RefreshRateHz == m.RefreshRateHz)).ToArray();
            var update = MttVddModeConfiguration.Append60HzModes(before, missing);
            if (update.Added.Count != missing.Length)
                throw new InvalidOperationException("XML đã có mode mà Windows chưa công bố. Hãy kiểm tra driver trước khi ghi.");
            return new(driver, snapshot, before, update.Candidate, update.Added);
        }

        if (Directory.Exists(BackupRoot))
        {
            foreach (string folder in Directory.EnumerateDirectories(BackupRoot).OrderDescending(StringComparer.Ordinal))
            {
                var manifest = Path.Combine(folder, "backup.json");
                if (!File.Exists(manifest)) continue;
                var saved = JsonSerializer.Deserialize<Backup>(File.ReadAllBytes(manifest));
                if (saved is null || saved.Driver != driver || saved.Baseline.Binding != snapshot.Binding ||
                    saved.AfterHash != Hash(before)) continue;
                byte[] original = File.ReadAllBytes(Path.Combine(folder, "original.xml"));
                if (saved.BeforeHash != Hash(original) ||
                    !MttVddModeConfiguration.Append60HzModes(original, saved.Added).Candidate.AsSpan().SequenceEqual(before))
                    throw new InvalidDataException("Bản sao XML không khớp giao dịch đã lưu.");
                return new(driver, snapshot, before, original, [], folder);
            }
        }
        throw new InvalidOperationException("Không tìm thấy bản sao khớp driver và XML hiện tại.");
    }

    public async Task ApplyAsync(Plan plan)
    {
        if (plan.RecoveryDirectory is null && plan.Added.Count == 0) return;

        Directory.CreateDirectory(BackupRoot);
        using var operationLock = new FileStream(Path.Combine(BackupRoot, "transaction.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        EnsureUnchanged(plan);
        // Verify the non-elevated account can write. Only PnPUtil needs an administrator token.
        using (File.Open(Configuration, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) { }

        string backup = Path.Combine(BackupRoot, $"{DateTime.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backup);
        WriteDurable(Path.Combine(backup, "original.xml"), plan.Before);
        WriteDurable(Path.Combine(backup, "candidate.xml"), plan.After);
        WriteDurable(Path.Combine(backup, "backup.json"), JsonSerializer.SerializeToUtf8Bytes(
            new Backup(plan.Driver, plan.Baseline, Hash(plan.Before), Hash(plan.After), plan.Added)));
        if (Hash(File.ReadAllBytes(Path.Combine(backup, "original.xml"))) != Hash(plan.Before))
            throw new InvalidDataException("Không đọc lại được bản sao XML nguyên byte.");

        using var restart = await MttVddRestartSession.OpenAsync();
        EnsureUnchanged(plan);
        try
        {
            await MttVddProvisioningTransaction.RunAsync(plan.Before, plan.After, ReadConfiguration, ReplaceConfiguration,
                restart.RestartAsync, applied => VerifyAfterRestartAsync(plan, applied ? plan.Added : [], applied ? plan.After : plan.Before));
        }
        catch (AggregateException failure)
        {
            throw new InvalidOperationException($"Chưa xác minh được khôi phục. Bản sao: {backup}. {failure.Message}", failure);
        }
        File.WriteAllText(Path.Combine(backup, "result.txt"), "COMMITTED");
    }

    private void EnsureUnchanged(Plan plan)
    {
        if (WindowsDisplayConfigurationBackend.HasVirtualRecovery || InstalledMttVdd.Verify() != plan.Driver ||
            _backend.ReadMttProvisioningSnapshot(plan.Driver, plan.Baseline.Binding).PhysicalTopology != plan.Baseline.PhysicalTopology ||
            !ReadConfiguration().AsSpan().SequenceEqual(plan.Before))
            throw new InvalidOperationException("Phiên, driver, topology hoặc XML đã thay đổi. Hãy xem lại trước khi thiết lập.");
    }

    private async Task VerifyAfterRestartAsync(Plan plan, IReadOnlyList<DisplayModeInfo> required, byte[] expected)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (InstalledMttVdd.Verify() != plan.Driver || !ReadConfiguration().AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException("Driver hoặc XML sau reload không khớp.");
                _backend.ActivateMttProvisioningTarget(plan.Baseline.Binding);
                _backend.ValidateMttProvisionedModes(plan.Baseline, plan.Driver, required);
                return;
            }
            catch (Exception ex) when (attempt < 14 && ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                await Task.Delay(500);
            }
        }
    }

    private static void ReplaceConfiguration(byte[] bytes)
    {
        CheckConfigurationPath();
        string temp = Path.Combine(Path.GetDirectoryName(Configuration)!, $"wiredscreen-{Guid.NewGuid():N}.tmp");
        try
        {
            WriteDurable(temp, bytes);
            File.Replace(temp, Configuration, null);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void WriteDurable(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
