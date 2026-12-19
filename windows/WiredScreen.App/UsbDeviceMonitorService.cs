using System.Diagnostics;
using System.IO;
using WiredScreen.Transport.Adb;

namespace WiredScreen.App;

/// <summary>
/// Event-driven USB device monitor using a single long-lived `adb track-devices` stream.
/// - ZERO high-frequency polling when idle.
/// - ZERO `adb kill-server` calls.
/// - Debounces rapid USB attach/detach bursts to avoid reconnect storms.
/// </summary>
public sealed class UsbDeviceMonitorService : IDisposable
{
    private readonly AdbClient _adbClient;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _monitorTask;
    private Process? _trackProcess;
    private string _lastSnapshot = string.Empty;
    private bool _disposed;

    public event EventHandler<string>? DevicesChanged;
    public event EventHandler<string>? LogEmitted;

    public bool IsRunning
    {
        get { lock (_gate) return _cts is not null && !_cts.IsCancellationRequested; }
    }

    public UsbDeviceMonitorService(AdbClient adbClient)
    {
        _adbClient = adbClient;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _cts is not null) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _monitorTask = Task.Run(() => MonitorLoopAsync(ct), ct);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Process? proc;
        lock (_gate)
        {
            cts = _cts;
            proc = _trackProcess;
            _cts = null;
            _trackProcess = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: false);
            }
            catch { }
            proc.Dispose();
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        int backoffMs = 2000;
        while (!ct.IsCancellationRequested)
        {
            string? adbPath = _adbClient.ResolvedAdbPath ?? AdbClient.ResolveAdbExecutable();
            if (string.IsNullOrWhiteSpace(adbPath) || !File.Exists(adbPath))
            {
                try { await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = adbPath,
                    Arguments = "track-devices",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc is null)
                {
                    await Task.Delay(backoffMs, ct).ConfigureAwait(false);
                    backoffMs = Math.Min(30_000, backoffMs * 2);
                    continue;
                }

                lock (_gate) _trackProcess = proc;
                backoffMs = 2000;
                LogEmitted?.Invoke(this, "[USB Monitor] Đang theo dõi thiết bị USB theo sự kiện (adb track-devices).");

                char[] lenBuf = new char[4];
                while (!ct.IsCancellationRequested && !proc.HasExited)
                {
                    int read = 0;
                    while (read < 4)
                    {
                        int n = await proc.StandardOutput.ReadAsync(lenBuf.AsMemory(read, 4 - read), ct).ConfigureAwait(false);
                        if (n <= 0) goto StreamEnded;
                        read += n;
                    }

                    string hex = new string(lenBuf);
                    if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int payloadLen) || payloadLen < 0 || payloadLen > 65536)
                    {
                        break;
                    }

                    string payload = string.Empty;
                    if (payloadLen > 0)
                    {
                        char[] body = new char[payloadLen];
                        int bodyRead = 0;
                        while (bodyRead < payloadLen)
                        {
                            int n = await proc.StandardOutput.ReadAsync(body.AsMemory(bodyRead, payloadLen - bodyRead), ct).ConfigureAwait(false);
                            if (n <= 0) goto StreamEnded;
                            bodyRead += n;
                        }
                        payload = new string(body);
                    }

                    if (!string.Equals(payload, _lastSnapshot, StringComparison.Ordinal))
                    {
                        _lastSnapshot = payload;
                        // Short debounce to absorb rapid USB re-enumeration bursts.
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        if (!ct.IsCancellationRequested)
                        {
                            DevicesChanged?.Invoke(this, payload);
                        }
                    }
                }

            StreamEnded:
                lock (_gate) { if (ReferenceEquals(_trackProcess, proc)) _trackProcess = null; }
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: false); } catch { }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogEmitted?.Invoke(this, $"[USB Monitor] Tạm gián đoạn theo dõi USB: {ex.Message}");
            }

            try { await Task.Delay(backoffMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoffMs = Math.Min(30_000, backoffMs * 2);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }
}
