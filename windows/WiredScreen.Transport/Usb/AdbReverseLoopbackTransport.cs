using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Transport.Adb;

namespace WiredScreen.Transport.Usb;

/// <summary>
/// Máy chủ TCP Loopback (chỉ bind vào <c>127.0.0.1</c>, tuyệt đối không bind <c>0.0.0.0</c>)
/// kết hợp ADB Reverse Tunnel cho riêng thiết bị đã chọn.
/// Nâng cấp Task 03:
/// - Tách ưu tiên gói điều khiển (Control Messages) khỏi luồng Video nhị phân (Video Binary Frames).
/// - Hàng đợi khung hình giới hạn (<c>MaxVideoQueueCapacity = 3</c>) chống tích lũy độ trễ và bảo vệ bộ nhớ.
/// - Vòng lặp Heartbeat Ping tự động, đếm lưu lượng byte hai chiều, đếm số lần Reconnect và chuyển tiếp <c>REQUEST_KEYFRAME</c> / <c>STREAM_STATS</c>.
/// </summary>
public sealed class AdbReverseLoopbackTransport : ITransport
{
    public const int MaxVideoQueueCapacity = 2;

    private readonly AdbClient? _adbClient;
    private readonly int _remoteAndroidPort;
    private readonly int _requestedLocalPort;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _cursorSignal = new(0, int.MaxValue);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<WireFrame>> _pendingRequests = new();
    private readonly ConcurrentQueue<(int Length, uint Crc32, bool Valid)> _incomingClientTestBlocks = new();
    private readonly ConcurrentQueue<IndependentCursorShape> _pendingCursorShapes = new();

    private IndependentCursorState? _latestCursorState;
    private Channel<EncodedH264AccessUnit>? _videoChannel;
    private int _pendingVideoFrames;
    private long _totalBytesSent;
    private long _totalBytesReceived;
    private int _authenticatedSessionsCount;

    private TcpListener? _listener;
    private TcpClient? _activeClient;
    private NetworkStream? _activeStream;
    private CancellationTokenSource? _sessionCts;
    private Task? _acceptLoopTask;
    private Task? _usbWatchdogTask;
    private string? _activeDeviceSerial;
    private StreamProfile _activeProfile = StreamProfile.TabA9Target;
    private uint _nextMessageId;
    private bool _tunnelEstablished;

    public bool IsRunning => _listener is not null;
    public bool IsClientAuthenticated { get; private set; }
    public int BoundLoopbackPort { get; private set; }
    public string CurrentSessionId { get; private set; } = string.Empty;
    public long TotalBytesSent => Interlocked.Read(ref _totalBytesSent);
    public long TotalBytesReceived => Interlocked.Read(ref _totalBytesReceived);
    public int ReconnectCount => Math.Max(0, _authenticatedSessionsCount - 1);
    public int PendingVideoQueueDepth => Volatile.Read(ref _pendingVideoFrames);

    public PeerDeviceInfoPayload? RemoteDeviceInfo { get; private set; }
    public PeerCapabilitiesPayload? RemoteCapabilities { get; private set; }

    public bool IsAuthenticatedDevice(string? serial) => IsClientAuthenticated &&
        !string.IsNullOrEmpty(serial) && string.Equals(serial, _activeDeviceSerial, StringComparison.Ordinal);

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<ConnectionState>? StateChanged;
    public event EventHandler<double>? PingUpdated;
    public event EventHandler<PeerDeviceInfoPayload>? RemoteDeviceInfoReceived;
    public event EventHandler<PeerCapabilitiesPayload>? RemoteCapabilitiesReceived;
    public event EventHandler? KeyframeRequestedByClient;
    public event EventHandler<StreamStatsPayload>? ClientStatsReceived;
    public event EventHandler<StreamErrorPayload>? ClientStreamErrorReceived;
    public event EventHandler<InputCapabilitiesPayload>? ClientInputCapabilitiesReceived;
    public event EventHandler<InputModeChangedPayload>? ClientInputModeChanged;
    public event EventHandler<TouchFramePacket>? ClientTouchFrameReceived;
    public event EventHandler<TouchCancelAllPacket>? ClientTouchCancelAllReceived;
    public event EventHandler<MouseMovePacket>? ClientMouseMoveReceived;
    public event EventHandler<MouseButtonPacket>? ClientMouseButtonReceived;
    public event EventHandler<MouseScrollPacket>? ClientMouseScrollReceived;
    public event EventHandler<InputStateResetPayload>? ClientInputStateResetReceived;
    public event EventHandler<InputErrorPayload>? ClientInputErrorReceived;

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
        Interlocked.Exchange(ref _totalBytesSent, 0);
        Interlocked.Exchange(ref _totalBytesReceived, 0);
        _authenticatedSessionsCount = 0;
        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        EmitState(ConnectionState.PreparingTunnel);

        if (_adbClient is not null && !string.IsNullOrWhiteSpace(deviceSerial))
        {
            string devState = await _adbClient.GetDeviceStateAsync(deviceSerial, _sessionCts.Token).ConfigureAwait(false);
            if (string.Equals(devState, "unauthorized", StringComparison.OrdinalIgnoreCase))
            {
                EmitState(ConnectionState.DeviceUnauthorized);
                throw new InvalidOperationException("Thiết bị Android chưa cấp quyền USB Debugging (Unauthorized). Hãy mở màn hình tablet và nhấn 'Cho phép'.");
            }

            if (!string.Equals(devState, "device", StringComparison.OrdinalIgnoreCase))
            {
                EmitState(ConnectionState.WaitingForDevice);
                throw new InvalidOperationException($"Thiết bị USB {AndroidDeviceInfo.MaskSerial(deviceSerial)} chưa sẵn sàng (trạng thái: '{(string.IsNullOrEmpty(devState) ? "disconnected" : devState)}').");
            }
        }

        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _requestedLocalPort);
            _listener.Server.NoDelay = true;
            _listener.Start(backlog: 2);
        }
        catch (SocketException sx) when (sx.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            _listener = null;
            EmitState(ConnectionState.Error);
            throw new InvalidOperationException(
                $"Cổng nội bộ 127.0.0.1:{_requestedLocalPort} đang bị chiếm bởi một tiến trình WiredScreen Host khác đang chạy nền. Hãy đóng bản WiredScreen cũ rồi nhấn Kết nối USB lại.");
        }

        BoundLoopbackPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        EmitLog($"Đã mở TCP Loopback Server tại 127.0.0.1:{BoundLoopbackPort} (chỉ nội bộ máy).");

        // Khởi chạy vòng lặp Accept TRƯỚC KHI mở ADB Reverse để listener sẵn sàng 100% ngay khoảnh khắc Android kết nối tới!
        _acceptLoopTask = Task.Run(() => AcceptClientsLoopAsync(_sessionCts.Token));

        if (_adbClient is not null && !string.IsNullOrWhiteSpace(deviceSerial))
        {
            await _adbClient.SetupReverseTunnelAsync(deviceSerial, _remoteAndroidPort, BoundLoopbackPort, _sessionCts.Token).ConfigureAwait(false);
            bool verified = await _adbClient.VerifyReverseTunnelActiveAsync(deviceSerial, _remoteAndroidPort, _sessionCts.Token).ConfigureAwait(false);
            if (!verified)
            {
                throw new InvalidOperationException($"Không xác nhận được ánh xạ ADB Reverse tcp:{_remoteAndroidPort} trên thiết bị {AndroidDeviceInfo.MaskSerial(deviceSerial)}.");
            }

            _tunnelEstablished = true;
            EmitLog($"Đã thiết lập và xác minh ADB Reverse Tunnel (tcp:{_remoteAndroidPort} -> 127.0.0.1:{BoundLoopbackPort}) cho thiết bị {AndroidDeviceInfo.MaskSerial(deviceSerial)}.");
            EmitState(ConnectionState.WaitingForClient);

            // Đánh thức nhẹ MainActivity (singleTop) trên đúng thiết bị đã chọn để Android tự kết nối tức thì mà không cần người dùng bấm nút trên tablet
            _ = Task.Run(async () =>
            {
                try { await _adbClient.WakeClientForAutoConnectAsync(deviceSerial, _sessionCts.Token).ConfigureAwait(false); }
                catch { }
            });

            _usbWatchdogTask = Task.Run(() => MonitorUsbTunnelAndReplugLoopAsync(_sessionCts.Token));
        }
        else
        {
            EmitState(ConnectionState.WaitingForClient);
        }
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
                incoming.ReceiveBufferSize = 256 * 1024;
                incoming.SendBufferSize = 256 * 1024;

                var remoteEp = incoming.Client.RemoteEndPoint as IPEndPoint;
                if (remoteEp is null || !IPAddress.IsLoopback(remoteEp.Address))
                {
                    EmitLog("Từ chối kết nối không phải từ loopback 127.0.0.1.");
                    incoming.Dispose();
                    continue;
                }

                EmitLog($"Nhận kết nối TCP từ loopback {remoteEp}. Bắt đầu xác thực HMAC HELLO...");
                EmitState(ConnectionState.Authenticating);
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
                    EmitState(_authenticatedSessionsCount > 0 ? ConnectionState.Reconnecting : ConnectionState.WaitingForClient);
                }
            }
        }
    }

    private async Task HandleClientSessionAsync(TcpClient client, CancellationToken ct)
    {
        CloseActiveClientOnly();

        _activeClient = client;
        _activeStream = client.GetStream();
        IsClientAuthenticated = false;
        RemoteDeviceInfo = null;
        RemoteCapabilities = null;

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(TimeSpan.FromSeconds(6));

        WireFrame? helloFrame = await WireFraming.ReadFrameAsync(_activeStream, handshakeCts.Token).ConfigureAwait(false);
        if (helloFrame is null || helloFrame.Type != WireMessageType.Hello)
        {
            await SendErrorAndCloseAsync("HANDSHAKE_EXPECTED_HELLO", "Gói đầu tiên phải là HELLO.", ct).ConfigureAwait(false);
            return;
        }

        Interlocked.Add(ref _totalBytesReceived, WireProtocolConstants.HeaderSize + helloFrame.Payload.Length);

        HelloPayload? hello = helloFrame.DeserializeJson<HelloPayload>();
        if (hello is null ||
            !string.Equals(hello.ProtocolId, WireProtocolConstants.ProtocolIdentifier, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(hello.NonceHex))
        {
            await SendErrorAndCloseAsync("HANDSHAKE_INVALID_PROTOCOL", "Thông tin giao thức HELLO không hợp lệ.", ct).ConfigureAwait(false);
            return;
        }

        string expectedClientTag = WireFraming.ComputeSessionProofHex(hello.NonceHex, hello.Role, "CLIENT_HELLO");
        if (!string.Equals(hello.AuthTagHex, expectedClientTag, StringComparison.OrdinalIgnoreCase))
        {
            await SendErrorAndCloseAsync("HANDSHAKE_AUTH_FAILED", "Xác thực phiên không hợp lệ.", ct).ConfigureAwait(false);
            return;
        }

        string sessionId = Guid.NewGuid().ToString("N")[..12];
        CurrentSessionId = sessionId;
        string hostProof = WireFraming.ComputeSessionProofHex(hello.NonceHex, sessionId, "HOST_ACK");

        var ack = new HelloAckPayload(
            Accepted: true,
            SessionId: sessionId,
            HostAppVersion: "0.9.0",
            ClientNonceEchoHex: hello.NonceHex,
            AuthProofHex: hostProof,
            SelectedProfileId: _activeProfile.Id,
            Message: "Handshake OK");

        await SendJsonInternalAsync(WireMessageType.HelloAck, NextId(), ack, ct).ConfigureAwait(false);

        _authenticatedSessionsCount++;
        ResetBoundedVideoChannel();
        IsClientAuthenticated = true;

        EmitLog($"Handshake xác thực thành công với {hello.AppName} v{hello.AppVersion} (Session: {sessionId}, Lần kết nối #{_authenticatedSessionsCount}).");
        EmitState(ConnectionState.Connected);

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
            MaxSupportedWidth: 3840,
            MaxSupportedHeight: 2160,
            MaxSupportedFps: 60);

        await SendJsonInternalAsync(WireMessageType.Capabilities, NextId(), hostCaps, ct).ConfigureAwait(false);

        using var clientSessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task cursorSenderTask = Task.Run(() => DrainCursorUpdatesLoopAsync(clientSessionCts.Token));
        Task videoSenderTask = Task.Run(() => DrainVideoChannelLoopAsync(clientSessionCts.Token));
        Task heartbeatTask = Task.Run(() => HeartbeatLoopAsync(clientSessionCts.Token));

        try
        {
            while (!clientSessionCts.IsCancellationRequested && _activeStream is not null)
            {
                WireFrame? frame = await WireFraming.ReadFrameAsync(_activeStream, clientSessionCts.Token).ConfigureAwait(false);
                if (frame is null)
                {
                    EmitLog("Thiết bị Android đã đóng luồng kết nối TCP.");
                    break;
                }

                Interlocked.Add(ref _totalBytesReceived, WireProtocolConstants.HeaderSize + frame.Payload.Length);
                await DispatchIncomingFrameAsync(frame, clientSessionCts.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            // Task 10 FIX: Mark unauthenticated and fail pending requests FIRST before awaiting background loops,
            // preventing races with Disconnect/Resume callers and HeartbeatLoopAsync waiting on Ping TCS.
            IsClientAuthenticated = false;
            FailAllPendingRequests("Kết nối TCP với thiết bị Android đã kết thúc.");
            await clientSessionCts.CancelAsync().ConfigureAwait(false);
            ClearVideoQueue();
            _videoChannel?.Writer.TryComplete();

            try { await Task.WhenAll(cursorSenderTask, videoSenderTask, heartbeatTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }

            CloseActiveClientOnly();
            if (!ct.IsCancellationRequested)
            {
                EmitLog("Phiên kết nối tạm ngắt. Đang ở chế độ Reconnecting chờ Android tự kết nối lại...");
                EmitState(ConnectionState.Reconnecting);
            }
        }
    }

    private void ResetBoundedVideoChannel()
    {
        Interlocked.Exchange(ref _pendingVideoFrames, 0);
        _videoChannel = Channel.CreateBounded<EncodedH264AccessUnit>(new BoundedChannelOptions(MaxVideoQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public bool TryEnqueueVideoFrame(EncodedH264AccessUnit unit)
    {
        Channel<EncodedH264AccessUnit>? ch = _videoChannel;
        if (!IsClientAuthenticated || ch is null)
        {
            return false;
        }

        // Kiểm tra dung lượng hàng đợi nghiêm ngặt để không tạo backlog gây tích lũy độ trễ
        if (Volatile.Read(ref _pendingVideoFrames) >= MaxVideoQueueCapacity)
        {
            return false;
        }

        if (ch.Writer.TryWrite(unit))
        {
            Interlocked.Increment(ref _pendingVideoFrames);
            return true;
        }

        return false;
    }

    public void EnqueueCursorShape(IndependentCursorShape shape)
    {
        if (!IsClientAuthenticated)
        {
            return;
        }

        // Giới hạn tối đa 4 hình dạng đang chờ để tránh tích lũy
        while (_pendingCursorShapes.Count >= 4 && _pendingCursorShapes.TryDequeue(out _))
        {
        }

        _pendingCursorShapes.Enqueue(shape);
        _cursorSignal.Release();
    }

    public void EnqueueCursorState(IndependentCursorState state)
    {
        if (!IsClientAuthenticated)
        {
            return;
        }

        // Gộp (coalesce) mọi cập nhật tọa độ chuột cũ chưa kịp gửi, chỉ giữ duy nhất tọa độ mới nhất!
        IndependentCursorState? prev = Interlocked.Exchange(ref _latestCursorState, state);
        if (prev is null)
        {
            _cursorSignal.Release();
        }
    }

    public void ClearVideoQueue()
    {
        Interlocked.Exchange(ref _latestCursorState, null);
        while (_pendingCursorShapes.TryDequeue(out _))
        {
        }

        Channel<EncodedH264AccessUnit>? ch = _videoChannel;
        if (ch is null)
        {
            Interlocked.Exchange(ref _pendingVideoFrames, 0);
            return;
        }

        while (ch.Reader.TryRead(out EncodedH264AccessUnit? dropped))
        {
            dropped.ReturnBufferCallback?.Invoke();
            int after = Interlocked.Decrement(ref _pendingVideoFrames);
            if (after < 0)
            {
                Interlocked.Exchange(ref _pendingVideoFrames, 0);
            }
        }
    }

    private async Task FlushPendingCursorPacketsInlineAsync(NetworkStream stream, CancellationToken ct)
    {
        while (_pendingCursorShapes.TryDequeue(out IndependentCursorShape? shape))
        {
            byte[] shapePayload = WireFraming.EncodeCursorShapePayload(
                shape.ShapeId,
                shape.Width,
                shape.Height,
                shape.HotspotX,
                shape.HotspotY,
                shape.BgraPixels);

            uint msgId = NextId();
            int totalWire = WireProtocolConstants.HeaderSize + shapePayload.Length;
            byte[] wireBuf = System.Buffers.ArrayPool<byte>.Shared.Rent(totalWire);
            try
            {
                WireFraming.WriteHeader(wireBuf.AsSpan(0, WireProtocolConstants.HeaderSize), WireMessageType.CursorShape, 0, msgId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (uint)shapePayload.Length);
                shapePayload.CopyTo(wireBuf.AsSpan(WireProtocolConstants.HeaderSize));
                await stream.WriteAsync(wireBuf.AsMemory(0, totalWire), ct).ConfigureAwait(false);
                Interlocked.Add(ref _totalBytesSent, totalWire);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(wireBuf);
            }
        }

        IndependentCursorState? cursor = Interlocked.Exchange(ref _latestCursorState, null);
        if (cursor is not null)
        {
            uint msgId = NextId();
            const int totalWire = WireProtocolConstants.HeaderSize + WireProtocolConstants.CursorStatePayloadSize;
            byte[] wireBuf = System.Buffers.ArrayPool<byte>.Shared.Rent(totalWire);
            try
            {
                WireFraming.WriteHeader(wireBuf.AsSpan(0, WireProtocolConstants.HeaderSize), WireMessageType.CursorState, 0, msgId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), WireProtocolConstants.CursorStatePayloadSize);
                WireFraming.WriteCursorStatePayload(
                    wireBuf.AsSpan(WireProtocolConstants.HeaderSize, WireProtocolConstants.CursorStatePayloadSize),
                    cursor.SequenceNumber,
                    cursor.IsVisible,
                    cursor.ShapeId,
                    cursor.NormalizedXPermille10,
                    cursor.NormalizedYPermille10,
                    cursor.TimestampUs);
                await stream.WriteAsync(wireBuf.AsMemory(0, totalWire), ct).ConfigureAwait(false);
                Interlocked.Add(ref _totalBytesSent, totalWire);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(wireBuf);
            }
        }
    }

    private async Task DrainCursorUpdatesLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _cursorSignal.WaitAsync(ct).ConfigureAwait(false);

            NetworkStream? stream = _activeStream;
            if (stream is null || !IsClientAuthenticated)
            {
                continue;
            }

            if (_latestCursorState is null && _pendingCursorShapes.IsEmpty)
            {
                continue;
            }

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await FlushPendingCursorPacketsInlineAsync(stream, ct).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
    }

    private async Task DrainVideoChannelLoopAsync(CancellationToken ct)
    {
        Channel<EncodedH264AccessUnit>? ch = _videoChannel;
        if (ch is null)
        {
            return;
        }

        while (await ch.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (ch.Reader.TryRead(out EncodedH264AccessUnit? unit))
            {
                try
                {
                    int rem = Interlocked.Decrement(ref _pendingVideoFrames);
                    if (rem < 0)
                    {
                        Interlocked.Exchange(ref _pendingVideoFrames, 0);
                    }

                    NetworkStream? stream = _activeStream;
                    if (stream is null || !IsClientAuthenticated)
                    {
                        continue;
                    }

                    ushort flags = unit.IsKeyframe ? (ushort)VideoFrameFlags.Keyframe : (ushort)VideoFrameFlags.None;
                    uint msgId = NextId();

                    await _writeLock.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        // Ưu tiên đẩy ngay gói con trỏ chuột (chỉ 49 byte) lên trước khối dữ liệu video lớn để chuột không bao giờ bị kẹt!
                        if (_latestCursorState is not null || !_pendingCursorShapes.IsEmpty)
                        {
                            await FlushPendingCursorPacketsInlineAsync(stream, ct).ConfigureAwait(false);
                        }

                        await WireFraming.WriteVideoBinaryFrameAsync(
                            stream,
                            WireMessageType.VideoFrame,
                            msgId,
                            flags,
                            unit.FrameId,
                            unit.PresentationTimestampUs,
                            unit.Data.AsMemory(0, unit.Length),
                            ct).ConfigureAwait(false);

                        Interlocked.Add(ref _totalBytesSent, WireProtocolConstants.HeaderSize + WireProtocolConstants.VideoFrameSubHeaderSize + unit.Length);
                    }
                    finally
                    {
                        _writeLock.Release();
                    }
                }
                finally
                {
                    unit.ReturnBufferCallback?.Invoke();
                }
            }
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            if (IsClientAuthenticated)
            {
                await MeasurePingAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2500));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (!IsClientAuthenticated)
            {
                continue;
            }

            try
            {
                await MeasurePingAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Lỗi ping đơn lẻ sẽ được vòng đọc chính phát hiện nếu đứt socket
            }
        }
    }

    public Task SendControlMessageAsync<T>(WireMessageType type, T payload, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        return SendJsonInternalAsync(type, NextId(), payload, cancellationToken);
    }

    public async Task SendCodecConfigAsync(ulong streamGeneration, ReadOnlyMemory<byte> annexBSpsPps, long ptsUs, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        NetworkStream? stream = _activeStream;
        if (stream is null)
        {
            throw new InvalidOperationException("Chưa có luồng TCP hoạt động.");
        }

        uint msgId = NextId();
        ushort flags = (ushort)VideoFrameFlags.CodecConfig;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WireFraming.WriteVideoBinaryFrameAsync(
                stream,
                WireMessageType.VideoConfig,
                msgId,
                flags,
                streamGeneration,
                ptsUs,
                annexBSpsPps,
                cancellationToken).ConfigureAwait(false);

            Interlocked.Add(ref _totalBytesSent, WireProtocolConstants.HeaderSize + WireProtocolConstants.VideoFrameSubHeaderSize + annexBSpsPps.Length);
        }
        finally
        {
            _writeLock.Release();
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
                    EmitLog($"Năng lực Decoder Android: HW H.264={caps.SupportsHardwareH264}, LowLatency={caps.SupportsLowLatency}, Tối đa {caps.MaxSupportedWidth}x{caps.MaxSupportedHeight}@{caps.MaxSupportedFps}fps.");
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

            case WireMessageType.RequestKeyframe:
            {
                RequestKeyframePayload? req = frame.DeserializeJson<RequestKeyframePayload>();
                EmitLog($"Android Client yêu cầu IDR Keyframe đồng bộ lại (Lý do: {req?.Reason ?? "Surface/Resync"}).");
                KeyframeRequestedByClient?.Invoke(this, EventArgs.Empty);
                break;
            }

            case WireMessageType.StreamStats:
            {
                StreamStatsPayload? stats = frame.DeserializeJson<StreamStatsPayload>();
                if (stats is not null)
                {
                    ClientStatsReceived?.Invoke(this, stats);
                }
                break;
            }

            case WireMessageType.StreamError:
            {
                StreamErrorPayload? sErr = frame.DeserializeJson<StreamErrorPayload>();
                if (sErr is not null)
                {
                    EmitLog($"Cảnh báo Decoder Android [{sErr.Code}]: {sErr.Message}");
                    ClientStreamErrorReceived?.Invoke(this, sErr);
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

            case WireMessageType.InputCapabilities:
            {
                InputCapabilitiesPayload? icaps = frame.DeserializeJson<InputCapabilitiesPayload>();
                if (icaps is not null)
                {
                    ClientInputCapabilitiesReceived?.Invoke(this, icaps);
                }
                break;
            }

            case WireMessageType.InputModeChanged:
            {
                InputModeChangedPayload? modeMsg = frame.DeserializeJson<InputModeChangedPayload>();
                if (modeMsg is not null)
                {
                    ClientInputModeChanged?.Invoke(this, modeMsg);
                }
                break;
            }

            case WireMessageType.TouchFrame:
            {
                if (WireFraming.TryDecodeTouchFramePayload(frame.Payload, out TouchFramePacket? touchFrame, out string touchErr) && touchFrame is not null)
                {
                    ClientTouchFrameReceived?.Invoke(this, touchFrame);
                }
                else
                {
                    EmitLog($"[Input Security] Đã bỏ qua gói TOUCH_FRAME không hợp lệ: {touchErr}");
                }
                break;
            }

            case WireMessageType.TouchCancelAll:
            {
                if (WireFraming.TryDecodeTouchCancelAllPayload(frame.Payload, out TouchCancelAllPacket? cancelAll) && cancelAll is not null)
                {
                    ClientTouchCancelAllReceived?.Invoke(this, cancelAll);
                }
                break;
            }

            case WireMessageType.MouseMove:
            {
                if (WireFraming.TryDecodeMouseMovePayload(frame.Payload, out MouseMovePacket move))
                {
                    ClientMouseMoveReceived?.Invoke(this, move);
                }
                break;
            }

            case WireMessageType.MouseButton:
            {
                if (WireFraming.TryDecodeMouseButtonPayload(frame.Payload, out MouseButtonPacket btn))
                {
                    ClientMouseButtonReceived?.Invoke(this, btn);
                }
                break;
            }

            case WireMessageType.MouseScroll:
            {
                if (WireFraming.TryDecodeMouseScrollPayload(frame.Payload, out MouseScrollPacket scroll))
                {
                    ClientMouseScrollReceived?.Invoke(this, scroll);
                }
                break;
            }

            case WireMessageType.InputStateReset:
            {
                InputStateResetPayload? rst = frame.DeserializeJson<InputStateResetPayload>();
                if (rst is not null)
                {
                    ClientInputStateResetReceived?.Invoke(this, rst);
                }
                break;
            }

            case WireMessageType.InputError:
            {
                InputErrorPayload? iErr = frame.DeserializeJson<InputErrorPayload>();
                if (iErr is not null)
                {
                    EmitLog($"Cảnh báo Input từ Android [{iErr.Code}]: {iErr.Message}");
                    ClientInputErrorReceived?.Invoke(this, iErr);
                }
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

        int integrityErrors = 0;
        long hostToClientBytes = 0;
        var swDown = Stopwatch.StartNew();

        for (int b = 0; b < blockCount; b++)
        {
            uint msgId = NextId();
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

        long clientToHostBytes = 0;
        var swUp = Stopwatch.StartNew();

        for (int b = 0; b < blockCount; b++)
        {
            uint msgId = NextId();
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
        ClearVideoQueue();
        _videoChannel?.Writer.TryComplete();

        if (IsClientAuthenticated && _activeStream is not null)
        {
            try
            {
                using var byeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                byeCts.CancelAfter(TimeSpan.FromMilliseconds(500));
                await SendJsonInternalAsync(WireMessageType.Disconnect, NextId(), new DisconnectPayload(reason), byeCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (_listener is not null)
        {
            try { _listener.Stop(); } catch { }
            _listener = null;
        }

        CloseActiveClientOnly();

        if (_sessionCts is not null)
        {
            try { await _sessionCts.CancelAsync().ConfigureAwait(false); } catch { }
        }

        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            _acceptLoopTask = null;
        }

        if (_usbWatchdogTask is not null)
        {
            try { await _usbWatchdogTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            _usbWatchdogTask = null;
        }

        if (_tunnelEstablished && _adbClient is not null && !string.IsNullOrWhiteSpace(_activeDeviceSerial))
        {
            try
            {
                using var rmCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _adbClient.RemoveReverseTunnelAsync(_activeDeviceSerial, _remoteAndroidPort, rmCts.Token).ConfigureAwait(false);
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

        byte[] jsonBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, WireJson.Options);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WireFraming.WriteFrameAsync(stream, type, msgId, jsonBytes, ct).ConfigureAwait(false);
            Interlocked.Add(ref _totalBytesSent, WireProtocolConstants.HeaderSize + jsonBytes.Length);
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
            Interlocked.Add(ref _totalBytesSent, WireProtocolConstants.HeaderSize + payload.Length);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void CloseActiveClientOnly()
    {
        try { _activeStream?.Dispose(); } catch { }
        try { _activeClient?.Dispose(); } catch { }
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

    private async Task MonitorUsbTunnelAndReplugLoopAsync(CancellationToken ct)
    {
        bool wasCableMissing = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1500, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || IsClientAuthenticated || _adbClient is null || string.IsNullOrWhiteSpace(_activeDeviceSerial) || BoundLoopbackPort <= 0)
                {
                    continue;
                }

                string state = await _adbClient.GetDeviceStateAsync(_activeDeviceSerial, ct).ConfigureAwait(false);
                if (string.Equals(state, "device", StringComparison.OrdinalIgnoreCase))
                {
                    bool tunnelAlive = await _adbClient.VerifyReverseTunnelActiveAsync(_activeDeviceSerial, _remoteAndroidPort, ct).ConfigureAwait(false);
                    if (!tunnelAlive)
                    {
                        await _adbClient.SetupReverseTunnelAsync(_activeDeviceSerial, _remoteAndroidPort, BoundLoopbackPort, ct).ConfigureAwait(false);
                        _tunnelEstablished = true;
                        EmitLog($"[USB Auto-Recovery] Đã tự động khôi phục ADB Reverse Tunnel (tcp:{_remoteAndroidPort} -> 127.0.0.1:{BoundLoopbackPort}) sau khi cắm lại cáp USB.");
                        _ = _adbClient.WakeClientForAutoConnectAsync(_activeDeviceSerial, ct);
                    }
                    else if (wasCableMissing)
                    {
                        _ = _adbClient.WakeClientForAutoConnectAsync(_activeDeviceSerial, ct);
                    }
                    wasCableMissing = false;
                }
                else if (string.Equals(state, "unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    wasCableMissing = true;
                    EmitState(ConnectionState.DeviceUnauthorized);
                }
                else
                {
                    wasCableMissing = true;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    private uint NextId() => Interlocked.Increment(ref _nextMessageId);

    private void EmitLog(string message) => LogEmitted?.Invoke(this, message);

    private void EmitState(ConnectionState state) => StateChanged?.Invoke(this, state);
}
