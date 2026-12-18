using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Transport.Adb;

namespace WiredScreen.Transport.Usb;

/// <summary>
/// Máy chủ TCP Loopback (chỉ bind vào <c>127.0.0.1</c>, tuyệt đối không bind <c>0.0.0.0</c>)
/// kết hợp ADB Reverse Tunnel cho riêng thiết bị đã chọn.
/// Hỗ trợ xác thực phiên HMAC nonce, trao đổi thông tin thiết bị hai chiều, Ping/Pong RTT,
/// kiểm thử băng thông &amp; CRC-32 hai chiều, và tự động dọn dẹp tunnel khi ngắt kết nối.
/// </summary>
public sealed class AdbReverseLoopbackTransport : ITransport
{
    private readonly AdbClient? _adbClient;
    private readonly int _remoteAndroidPort;
    private readonly int _requestedLocalPort;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<WireFrame>> _pendingRequests = new();
    private readonly ConcurrentQueue<(int Length, uint Crc32, bool Valid)> _incomingClientTestBlocks = new();

    private TcpListener? _listener;
    private TcpClient? _activeClient;
    private NetworkStream? _activeStream;
    private CancellationTokenSource? _sessionCts;
    private Task? _acceptLoopTask;
    private string? _activeDeviceSerial;
    private StreamProfile _activeProfile = StreamProfile.TabA9Target;
    private uint _nextMessageId;
    private bool _tunnelEstablished;

    public bool IsRunning => _listener is not null;
    public bool IsClientAuthenticated { get; private set; }
    public int BoundLoopbackPort { get; private set; }

    public PeerDeviceInfoPayload? RemoteDeviceInfo { get; private set; }
    public PeerCapabilitiesPayload? RemoteCapabilities { get; private set; }

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<ConnectionState>? StateChanged;
    public event EventHandler<double>? PingUpdated;
    public event EventHandler<PeerDeviceInfoPayload>? RemoteDeviceInfoReceived;
    public event EventHandler<PeerCapabilitiesPayload>? RemoteCapabilitiesReceived;

    public AdbReverseLoopbackTransport(
        AdbClient? adbClient = null,
        int remoteAndroidPort = WireProtocolConstants.DefaultLoopbackPort,
        int localWindowsPort = WireProtocolConstants.DefaultLoopbackPort)
    {
        _adbClient = adbClient;
        _remoteAndroidPort = remoteAndroidPort;
        _requestedLocalPort = localWindowsPort;
    }

    public async Task StartSessionAsync(string deviceSerial, StreamProfile activeProfile, CancellationToken cancellationToken = default)
    {
        await DisconnectAsync("Restarting session", cancellationToken).ConfigureAwait(false);

        _activeDeviceSerial = deviceSerial;
        _activeProfile = activeProfile;
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        EmitState(ConnectionState.Connecting);

        // Chỉ lắng nghe trên 127.0.0.1 (Loopback) để đảm bảo an toàn mạng nội bộ công ty
        _listener = new TcpListener(IPAddress.Loopback, _requestedLocalPort);
        _listener.Server.NoDelay = true;
        _listener.Start(backlog: 2);

        BoundLoopbackPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        EmitLog($"Đã mở TCP Loopback Server tại 127.0.0.1:{BoundLoopbackPort} (chỉ nội bộ máy).");

        if (_adbClient is not null && !string.IsNullOrWhiteSpace(deviceSerial))
        {
            await _adbClient.SetupReverseTunnelAsync(deviceSerial, _remoteAndroidPort, BoundLoopbackPort, _sessionCts.Token).ConfigureAwait(false);
            _tunnelEstablished = true;
            EmitLog($"Đã thiết lập ADB Reverse Tunnel (tcp:{_remoteAndroidPort} -> 127.0.0.1:{BoundLoopbackPort}) cho thiết bị {AndroidDeviceInfo.MaskSerial(deviceSerial)}.");
        }

        _acceptLoopTask = Task.Run(() => AcceptClientsLoopAsync(_sessionCts.Token));
    }

    private async Task AcceptClientsLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient? incoming = null;
            try
            {
                incoming = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                incoming.NoDelay = true;
                incoming.ReceiveBufferSize = 512 * 1024;
                incoming.SendBufferSize = 512 * 1024;

                var remoteEp = incoming.Client.RemoteEndPoint as IPEndPoint;
                if (remoteEp is null || !IPAddress.IsLoopback(remoteEp.Address))
                {
                    EmitLog("Từ chối kết nối không phải từ loopback 127.0.0.1.");
                    incoming.Dispose();
                    continue;
                }

                EmitLog($"Nhận kết nối TCP từ loopback {remoteEp}. Bắt đầu xác thực HELLO...");
                await HandleClientSessionAsync(incoming, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                incoming?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                incoming?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                incoming?.Dispose();
                EmitLog($"Lỗi phiên kết nối USB: {ex.Message}");
                if (!ct.IsCancellationRequested)
                {
                    EmitState(ConnectionState.Connecting);
                }
            }
        }
    }

    private async Task HandleClientSessionAsync(TcpClient client, CancellationToken ct)
    {
        // Đóng client cũ nếu tablet vừa reconnect sau khi rớt cáp tạm thời
        CloseActiveClientOnly();

        _activeClient = client;
        _activeStream = client.GetStream();
        IsClientAuthenticated = false;

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(TimeSpan.FromSeconds(6));

        WireFrame? helloFrame = await WireFraming.ReadFrameAsync(_activeStream, handshakeCts.Token).ConfigureAwait(false);
        if (helloFrame is null || helloFrame.Type != WireMessageType.Hello)
        {
            await SendErrorAndCloseAsync("HANDSHAKE_EXPECTED_HELLO", "Gói đầu tiên phải là HELLO.", ct).ConfigureAwait(false);
            return;
        }

        HelloPayload? hello = helloFrame.DeserializeJson<HelloPayload>();
        if (hello is null ||
            !string.Equals(hello.ProtocolId, WireProtocolConstants.ProtocolIdentifier, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(hello.NonceHex))
        {
            await SendErrorAndCloseAsync("HANDSHAKE_INVALID_PROTOCOL", "Thông tin giao thức HELLO không hợp lệ.", ct).ConfigureAwait(false);
            return;
        }

        // Xác thực HMAC phiên tối thiểu để ngăn tiến trình lạ trên máy tự ý kết nối vào cổng loopback
        string expectedClientTag = WireFraming.ComputeSessionProofHex(hello.NonceHex, hello.Role, "CLIENT_HELLO");
        if (!string.Equals(hello.AuthTagHex, expectedClientTag, StringComparison.OrdinalIgnoreCase))
        {
            await SendErrorAndCloseAsync("HANDSHAKE_AUTH_FAILED", "Xác thực phiên không hợp lệ.", ct).ConfigureAwait(false);
            return;
        }

        string sessionId = Guid.NewGuid().ToString("N")[..12];
        string hostProof = WireFraming.ComputeSessionProofHex(hello.NonceHex, sessionId, "HOST_ACK");

        var ack = new HelloAckPayload(
            Accepted: true,
            SessionId: sessionId,
            HostAppVersion: "0.1.0",
            ClientNonceEchoHex: hello.NonceHex,
            AuthProofHex: hostProof,
            SelectedProfileId: _activeProfile.Id,
            Message: "Handshake OK");

        await SendJsonInternalAsync(WireMessageType.HelloAck, NextId(), ack, ct).ConfigureAwait(false);

        IsClientAuthenticated = true;
        EmitLog($"Handshake xác thực thành công với {hello.AppName} v{hello.AppVersion} (Session: {sessionId}).");
        EmitState(ConnectionState.Connected);

        // Gửi thông tin Host Windows sang Android
        var hostInfo = new PeerDeviceInfoPayload(
            Role: "WindowsHost",
            DeviceName: "WiredScreen Windows Host",
            Manufacturer: "Microsoft Windows",
            OsVersion: RuntimeInformation.OSDescription,
            ApiOrBuild: Environment.OSVersion.Version.Build,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            ScreenWidth: _activeProfile.Width > 0 ? _activeProfile.Width : 1340,
            ScreenHeight: _activeProfile.Height > 0 ? _activeProfile.Height : 800,
            DensityDpi: 96,
            RefreshRateHz: _activeProfile.Fps);

        await SendJsonInternalAsync(WireMessageType.DeviceInfo, NextId(), hostInfo, ct).ConfigureAwait(false);

        var hostCaps = new PeerCapabilitiesPayload(
            Role: "WindowsHost",
            H264Codecs: ["video/avc"],
            SupportsHardwareH264: true,
            SupportsLowLatency: _activeProfile.LowLatency,
            MaxSupportedWidth: 2560,
            MaxSupportedHeight: 1600,
            MaxSupportedFps: 60);

        await SendJsonInternalAsync(WireMessageType.Capabilities, NextId(), hostCaps, ct).ConfigureAwait(false);

        // Vòng lặp đọc gói tin từ Android Client
        try
        {
            while (!ct.IsCancellationRequested && _activeStream is not null)
            {
                WireFrame? frame = await WireFraming.ReadFrameAsync(_activeStream, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    EmitLog("Thiết bị Android đã đóng luồng kết nối TCP.");
                    break;
                }

                await DispatchIncomingFrameAsync(frame, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            FailAllPendingRequests("Kết nối TCP với thiết bị Android đã kết thúc.");
            IsClientAuthenticated = false;
            CloseActiveClientOnly();
            if (!ct.IsCancellationRequested)
            {
                EmitLog("Phiên kết nối tạm ngắt. Máy chủ vẫn sẵn sàng chờ thiết bị tự động kết nối lại...");
                EmitState(ConnectionState.Connecting);
            }
        }
    }

    private async Task DispatchIncomingFrameAsync(WireFrame frame, CancellationToken ct)
    {
        switch (frame.Type)
        {
            case WireMessageType.DeviceInfo:
            {
                PeerDeviceInfoPayload? info = frame.DeserializeJson<PeerDeviceInfoPayload>();
                if (info is not null)
                {
                    RemoteDeviceInfo = info;
                    EmitLog($"Thông tin Android: {info.Manufacturer} {info.DeviceName} | Android {info.OsVersion} (API {info.ApiOrBuild}) | Màn hình {info.ScreenWidth}x{info.ScreenHeight} @ {info.RefreshRateHz:0.#}Hz ({info.DensityDpi} dpi).");
                    RemoteDeviceInfoReceived?.Invoke(this, info);
                }
                break;
            }

            case WireMessageType.Capabilities:
            {
                PeerCapabilitiesPayload? caps = frame.DeserializeJson<PeerCapabilitiesPayload>();
                if (caps is not null)
                {
                    RemoteCapabilities = caps;
                    EmitLog($"Năng lực Decoder Android: HW H.264={caps.SupportsHardwareH264}, LowLatency={caps.SupportsLowLatency}, Tối đa {caps.MaxSupportedWidth}x{caps.MaxSupportedHeight}@{caps.MaxSupportedFps}fps, Codecs=[{string.Join(", ", caps.H264Codecs)}].");
                    RemoteCapabilitiesReceived?.Invoke(this, caps);
                }
                break;
            }

            case WireMessageType.Ping:
            {
                await SendRawInternalAsync(WireMessageType.Pong, frame.MessageId, frame.Payload, ct).ConfigureAwait(false);
                break;
            }

            case WireMessageType.Pong:
            {
                if (_pendingRequests.TryRemove(frame.MessageId, out TaskCompletionSource<WireFrame>? tcs))
                {
                    tcs.TrySetResult(frame);
                }
                break;
            }

            case WireMessageType.TestData:
            {
                var sw = Stopwatch.StartNew();
                (bool valid, _, uint actualCrc, bool echoRequested) = WireFraming.VerifySyntheticTestPayload(frame.Payload);
                sw.Stop();

                _incomingClientTestBlocks.Enqueue((frame.Payload.Length, actualCrc, valid));

                var result = new TestResultPayload(
                    CorrelatedMessageId: frame.MessageId,
                    ReceivedBytes: frame.Payload.Length,
                    ComputedCrc32: actualCrc,
                    IntegrityValid: valid,
                    ProcessingTimeUs: (long)(sw.Elapsed.TotalMilliseconds * 1000.0));

                await SendJsonInternalAsync(WireMessageType.TestResult, frame.MessageId, result, ct).ConfigureAwait(false);

                if (echoRequested)
                {
                    byte[] replyData = WireFraming.BuildSyntheticTestPayload(frame.Payload.Length, frame.MessageId ^ 0xA5A5_5A5Au, requestEchoBack: false);
                    await SendRawInternalAsync(WireMessageType.TestData, NextId(), replyData, ct).ConfigureAwait(false);
                }
                break;
            }

            case WireMessageType.TestResult:
            {
                if (_pendingRequests.TryRemove(frame.MessageId, out TaskCompletionSource<WireFrame>? tcs))
                {
                    tcs.TrySetResult(frame);
                }
                break;
            }

            case WireMessageType.Disconnect:
            {
                DisconnectPayload? disc = frame.DeserializeJson<DisconnectPayload>();
                EmitLog($"Android Client thông báo ngắt kết nối: {disc?.Reason ?? "User disconnect"}.");
                CloseActiveClientOnly();
                break;
            }

            case WireMessageType.Error:
            {
                ErrorPayload? err = frame.DeserializeJson<ErrorPayload>();
                EmitLog($"Lỗi từ Android Client [{err?.Code}]: {err?.Message}");
                break;
            }
        }
    }

    public async Task<double> MeasurePingAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        uint msgId = NextId();
        byte[] pingPayload = BitConverter.GetBytes(Stopwatch.GetTimestamp());
        var tcs = new TaskCompletionSource<WireFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[msgId] = tcs;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var sw = Stopwatch.StartNew();
            await SendRawInternalAsync(WireMessageType.Ping, msgId, pingPayload, timeoutCts.Token).ConfigureAwait(false);
            using CancellationTokenRegistration reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
            await tcs.Task.ConfigureAwait(false);
            sw.Stop();

            double rttMs = sw.Elapsed.TotalMilliseconds;
            PingUpdated?.Invoke(this, rttMs);
            return rttMs;
        }
        finally
        {
            _pendingRequests.TryRemove(msgId, out _);
        }
    }

    public async Task<UsbBenchmarkResult> RunSyntheticBenchmarkAsync(
        int pingSamples = 20,
        int payloadBytes = 262_144,
        int blockCount = 16,
        CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        while (_incomingClientTestBlocks.TryDequeue(out _))
        {
        }

        // 1. Đo RTT (Ping/Pong)
        var rtts = new List<double>(pingSamples);
        for (int i = 0; i < pingSamples; i++)
        {
            double rtt = await MeasurePingAsync(cancellationToken).ConfigureAwait(false);
            rtts.Add(rtt);
        }

        rtts.Sort();
        double minRtt = rtts[0];
        double maxRtt = rtts[^1];
        double avgRtt = rtts.Average();
        int p95Idx = Math.Clamp((int)Math.Ceiling(rtts.Count * 0.95) - 1, 0, rtts.Count - 1);
        double p95Rtt = rtts[p95Idx];

        // 2. Đo chiều PC -> Android (với xác thực CRC-32 từng khối)
        int integrityErrors = 0;
        long hostToClientBytes = 0;
        var swDown = Stopwatch.StartNew();

        for (int b = 0; b < blockCount; b++)
        {
            uint msgId = NextId();
            bool askClientEchoOnLastHalf = b >= (blockCount / 2);
            byte[] block = WireFraming.BuildSyntheticTestPayload(payloadBytes, (uint)(0x1000 + b), requestEchoBack: false);

            var tcs = new TaskCompletionSource<WireFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingRequests[msgId] = tcs;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            try
            {
                await SendRawInternalAsync(WireMessageType.TestData, msgId, block, timeoutCts.Token).ConfigureAwait(false);
                using CancellationTokenRegistration reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
                WireFrame ackFrame = await tcs.Task.ConfigureAwait(false);
                TestResultPayload? res = ackFrame.DeserializeJson<TestResultPayload>();
                if (res is null || !res.IntegrityValid || res.ReceivedBytes != payloadBytes)
                {
                    integrityErrors++;
                }

                hostToClientBytes += payloadBytes;
            }
            finally
            {
                _pendingRequests.TryRemove(msgId, out _);
            }
        }

        swDown.Stop();
        double hostToClientMbps = (hostToClientBytes * 8.0) / (Math.Max(0.001, swDown.Elapsed.TotalSeconds) * 1_000_000.0);

        // 3. Đo chiều Android -> PC (yêu cầu Client phản hồi khối nhị phân cùng kích thước)
        long clientToHostBytes = 0;
        var swUp = Stopwatch.StartNew();

        for (int b = 0; b < blockCount; b++)
        {
            uint msgId = NextId();
            // Gửi gói mồi 64-byte có cờ echoRequested=true để yêu cầu Android gửi khối ngược lại hoặc đo echo hai chiều
            byte[] echoBlock = WireFraming.BuildSyntheticTestPayload(payloadBytes, (uint)(0x5000 + b), requestEchoBack: true);

            var tcs = new TaskCompletionSource<WireFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingRequests[msgId] = tcs;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            try
            {
                await SendRawInternalAsync(WireMessageType.TestData, msgId, echoBlock, timeoutCts.Token).ConfigureAwait(false);
                using CancellationTokenRegistration reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
                WireFrame ackFrame = await tcs.Task.ConfigureAwait(false);
                TestResultPayload? res = ackFrame.DeserializeJson<TestResultPayload>();
                if (res is null || !res.IntegrityValid)
                {
                    integrityErrors++;
                }

                // Chờ nhận khối dữ liệu chiều Android -> PC
                var waitSw = Stopwatch.StartNew();
                while (_incomingClientTestBlocks.IsEmpty && waitSw.ElapsedMilliseconds < 3000 && !cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(2, cancellationToken).ConfigureAwait(false);
                }

                if (_incomingClientTestBlocks.TryDequeue(out var upItem))
                {
                    clientToHostBytes += upItem.Length;
                    if (!upItem.Valid)
                    {
                        integrityErrors++;
                    }
                }
                else
                {
                    integrityErrors++;
                }
            }
            finally
            {
                _pendingRequests.TryRemove(msgId, out _);
            }
        }

        swUp.Stop();
        // Chiều thứ 3 bao gồm cả gửi + nhận (round-trip bulk), nên tốc độ hiệu dụng một chiều xấp xỉ * 2 lượng dữ liệu phản hồi
        double clientToHostMbps = ((clientToHostBytes * 2.0) * 8.0) / (Math.Max(0.001, swUp.Elapsed.TotalSeconds) * 1_000_000.0);

        long totalBytes = hostToClientBytes + (clientToHostBytes * 2);
        var summary = new UsbBenchmarkResult(
            SampleCount: pingSamples,
            PayloadSizeBytes: payloadBytes,
            MinRttMs: Math.Round(minRtt, 2),
            AverageRttMs: Math.Round(avgRtt, 2),
            P95RttMs: Math.Round(p95Rtt, 2),
            MaxRttMs: Math.Round(maxRtt, 2),
            HostToClientMbps: Math.Round(hostToClientMbps, 2),
            ClientToHostMbps: Math.Round(clientToHostMbps, 2),
            TotalBytesTransferred: totalBytes,
            IntegrityErrors: integrityErrors,
            Passed: integrityErrors == 0);

        EmitLog($"Benchmark USB hoàn tất: RTT TB={summary.AverageRttMs} ms (P95={summary.P95RttMs} ms) | PC->Android={summary.HostToClientMbps} Mbps | Bi-dir={summary.ClientToHostMbps} Mbps | Lỗi CRC={summary.IntegrityErrors}.");
        return summary;
    }

    public async Task DisconnectAsync(string reason = "Host requested disconnect", CancellationToken cancellationToken = default)
    {
        if (IsClientAuthenticated && _activeStream is not null)
        {
            try
            {
                await SendJsonInternalAsync(WireMessageType.Disconnect, NextId(), new DisconnectPayload(reason), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Bỏ qua lỗi ghi nếu socket đã đứt
            }
        }

        if (_sessionCts is not null)
        {
            await _sessionCts.CancelAsync().ConfigureAwait(false);
        }

        CloseActiveClientOnly();

        if (_listener is not null)
        {
            try
            {
                _listener.Stop();
            }
            catch
            {
            }

            _listener = null;
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }

            _acceptLoopTask = null;
        }

        if (_tunnelEstablished && _adbClient is not null && !string.IsNullOrWhiteSpace(_activeDeviceSerial))
        {
            try
            {
                await _adbClient.RemoveReverseTunnelAsync(_activeDeviceSerial, _remoteAndroidPort, CancellationToken.None).ConfigureAwait(false);
                EmitLog($"Đã dọn dẹp riêng ADB reverse tunnel tcp:{_remoteAndroidPort} trên {AndroidDeviceInfo.MaskSerial(_activeDeviceSerial)}.");
            }
            catch (Exception ex)
            {
                EmitLog($"Cảnh báo khi gỡ tunnel: {ex.Message}");
            }

            _tunnelEstablished = false;
        }

        IsClientAuthenticated = false;
        BoundLoopbackPort = 0;
        FailAllPendingRequests("Phiên truyền tải đã dừng.");
        EmitState(ConnectionState.Disconnected);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync("Application shutting down").ConfigureAwait(false);
        _sessionCts?.Dispose();
        _writeLock.Dispose();
    }

    private async Task SendErrorAndCloseAsync(string code, string message, CancellationToken ct)
    {
        EmitLog($"Từ chối phiên [{code}]: {message}");
        try
        {
            await SendJsonInternalAsync(WireMessageType.Error, NextId(), new ErrorPayload(code, message), ct).ConfigureAwait(false);
        }
        catch
        {
        }

        CloseActiveClientOnly();
    }

    private async Task SendJsonInternalAsync<T>(WireMessageType type, uint msgId, T payload, CancellationToken ct)
    {
        NetworkStream? stream = _activeStream;
        if (stream is null)
        {
            throw new InvalidOperationException("Chưa có luồng kết nối TCP hoạt động.");
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WireFraming.WriteJsonFrameAsync(stream, type, msgId, payload, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task SendRawInternalAsync(WireMessageType type, uint msgId, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        NetworkStream? stream = _activeStream;
        if (stream is null)
        {
            throw new InvalidOperationException("Chưa có luồng kết nối TCP hoạt động.");
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WireFraming.WriteFrameAsync(stream, type, msgId, payload, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void CloseActiveClientOnly()
    {
        try
        {
            _activeStream?.Dispose();
        }
        catch
        {
        }

        try
        {
            _activeClient?.Dispose();
        }
        catch
        {
        }

        _activeStream = null;
        _activeClient = null;
    }

    private void FailAllPendingRequests(string reason)
    {
        foreach (var kv in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetException(new IOException(reason));
            }
        }
    }

    private void EnsureConnected()
    {
        if (!IsClientAuthenticated || _activeStream is null)
        {
            throw new InvalidOperationException("Chưa có thiết bị Android nào hoàn tất xác thực kết nối.");
        }
    }

    private uint NextId() => Interlocked.Increment(ref _nextMessageId);

    private void EmitLog(string message)
    {
        LogEmitted?.Invoke(this, message);
    }

    private void EmitState(ConnectionState state)
    {
        StateChanged?.Invoke(this, state);
    }
}
