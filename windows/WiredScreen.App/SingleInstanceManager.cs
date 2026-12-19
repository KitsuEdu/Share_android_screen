using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace WiredScreen.App;

/// <summary>
/// Ensures only one WiredScreen Host runs per Windows user session.
/// Uses a per-user Mutex + user-scoped Named Pipe (no extra network port).
/// Secondary launches signal the existing instance to restore/activate its main window.
/// </summary>
public sealed class SingleInstanceManager : IDisposable
{
    private const string ActivateToken = "ACTIVATE";
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly bool _isPrimary;
    private CancellationTokenSource? _listenCts;
    private Task? _listenTask;

    public bool IsPrimaryInstance => _isPrimary;
    public event Action? ActivateRequested;

    public SingleInstanceManager()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..12];
        _mutex = new Mutex(initiallyOwned: true, $@"Local\WiredScreen.SingleInstance.v1.{hash}", out bool createdNew);
        _isPrimary = createdNew;
        _pipeName = $"WiredScreen.SingleInstance.Pipe.v1.{hash}";
    }

    public void StartListeningForActivation()
    {
        if (!_isPrimary || _listenCts is not null) return;
        _listenCts = new CancellationTokenSource();
        var ct = _listenCts.Token;
        _listenTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var security = new PipeSecurity();
                    var userSid = WindowsIdentity.GetCurrent().User;
                    if (userSid is not null)
                    {
                        security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                    }
                    using var server = NamedPipeServerStreamAcl.Create(
                        _pipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 2,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        inBufferSize: 128,
                        outBufferSize: 0,
                        security);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? msg = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.Equals(msg?.Trim(), ActivateToken, StringComparison.Ordinal))
                    {
                        ActivateRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { break; }
            }
        }, ct);
    }

    public bool TrySignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect(timeout: 800);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(ActivateToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_listenCts is not null)
        {
            try { _listenCts.Cancel(); } catch { }
            _listenCts.Dispose();
            _listenCts = null;
        }
        if (_isPrimary)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
