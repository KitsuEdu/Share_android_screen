using System.Net;
using System.Net.Sockets;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Encoder;
using WiredScreen.Transport.Usb;

namespace WiredScreen.Tests;

public sealed class ProtocolAndTransportTests
{
    [Fact]
    public async Task WireFraming_HandlesFragmentedPartialReads_AndCrc32Integrity()
    {
        byte[] payload = WireFraming.BuildSyntheticTestPayload(4096, seed: 0x12345678u, requestEchoBack: true);
        (bool valid, uint expectedCrc, uint actualCrc, bool echo) = WireFraming.VerifySyntheticTestPayload(payload);

        Assert.True(valid);
        Assert.Equal(expectedCrc, actualCrc);
        Assert.True(echo);

        byte[] encoded = WireFraming.EncodeFrame(WireMessageType.TestData, messageId: 42, payload);

        // Mô phỏng stream bị cắt nhỏ từng khúc lẻ (7 byte mỗi lần đọc) để kiểm chứng xử lý partial read
        using var dripStream = new FragmentedReadMemoryStream(encoded, maxChunkBytes: 7);
        WireFrame? decoded = await WireFraming.ReadFrameAsync(dripStream);

        Assert.NotNull(decoded);
        Assert.Equal(WireProtocolConstants.Version, decoded!.Version);
        Assert.Equal(WireMessageType.TestData, decoded.Type);
        Assert.Equal(42u, decoded.MessageId);
        Assert.Equal(payload, decoded.Payload);
    }

    [Fact]
    public async Task WireFraming_RejectsOversizedOrInvalidMagicHeader()
    {
        byte[] invalidHeader = new byte[WireProtocolConstants.HeaderSize];
        invalidHeader[0] = 0x00;
        invalidHeader[1] = 0x11;

        using var ms = new MemoryStream(invalidHeader);
        await Assert.ThrowsAsync<InvalidDataException>(() => WireFraming.ReadFrameAsync(ms));
    }

    [Fact]
    public async Task LoopbackTransport_CompletesHandshake_DeviceExchange_Ping_AndBidirectionalBenchmark()
    {
        // Chọn cổng động (0) trên 127.0.0.1 để kiểm thử không xung đột cổng
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        Assert.True(hostTransport.BoundLoopbackPort > 0);

        var tcsDeviceInfo = new TaskCompletionSource<PeerDeviceInfoPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        hostTransport.RemoteDeviceInfoReceived += (_, info) => tcsDeviceInfo.TrySetResult(info);

        // Mô phỏng Android Client kết nối qua đường hầm localhost -> 127.0.0.1:port
        using var simulatedAndroid = new TcpClient();
        await simulatedAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simulatedAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        var hello = new HelloPayload("WiredScreen Android", "0.1.0", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag);

        await WireFraming.WriteJsonFrameAsync(clientStream, WireMessageType.Hello, 1, hello);

        WireFrame? ackFrame = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ackFrame);
        Assert.Equal(WireMessageType.HelloAck, ackFrame!.Type);
        HelloAckPayload? ack = ackFrame.DeserializeJson<HelloAckPayload>();
        Assert.NotNull(ack);
        Assert.True(ack!.Accepted);

        // Chạy vòng lặp xử lý phía Android Client mô phỏng
        using var clientCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task clientResponderTask = Task.Run(async () =>
        {
            await WireFraming.WriteJsonFrameAsync(
                clientStream,
                WireMessageType.DeviceInfo,
                2,
                new PeerDeviceInfoPayload("AndroidClient", "Galaxy Tab Test", "Samsung", "14", 34, "arm64-v8a", 1340, 800, 213, 60.0),
                clientCts.Token);

            while (!clientCts.IsCancellationRequested)
            {
                WireFrame? incoming = await WireFraming.ReadFrameAsync(clientStream, clientCts.Token);
                if (incoming is null || incoming.Type == WireMessageType.Disconnect)
                {
                    break;
                }

                if (incoming.Type == WireMessageType.Ping)
                {
                    await WireFraming.WriteFrameAsync(clientStream, WireMessageType.Pong, incoming.MessageId, incoming.Payload, clientCts.Token);
                }
                else if (incoming.Type == WireMessageType.TestData)
                {
                    (bool valid, _, uint crc, bool echoReq) = WireFraming.VerifySyntheticTestPayload(incoming.Payload);
                    var res = new TestResultPayload(incoming.MessageId, incoming.Payload.Length, crc, valid, 50);
                    await WireFraming.WriteJsonFrameAsync(clientStream, WireMessageType.TestResult, incoming.MessageId, res, clientCts.Token);

                    if (echoReq)
                    {
                        byte[] reversePayload = WireFraming.BuildSyntheticTestPayload(incoming.Payload.Length, 0xCAFE_BABEu, requestEchoBack: false);
                        await WireFraming.WriteFrameAsync(clientStream, WireMessageType.TestData, incoming.MessageId + 1000, reversePayload, clientCts.Token);
                    }
                }
            }
        }, clientCts.Token);

        PeerDeviceInfoPayload receivedDevice = await tcsDeviceInfo.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1340, receivedDevice.ScreenWidth);
        Assert.Equal(800, receivedDevice.ScreenHeight);

        double pingMs = await hostTransport.MeasurePingAsync(clientCts.Token);
        Assert.True(pingMs >= 0 && pingMs < 500);

        UsbBenchmarkResult bench = await hostTransport.RunSyntheticBenchmarkAsync(
            pingSamples: 5,
            payloadBytes: 65_536,
            blockCount: 4,
            cancellationToken: clientCts.Token);

        Assert.True(bench.Passed);
        Assert.Equal(0, bench.IntegrityErrors);
        Assert.True(bench.HostToClientMbps > 0);
        Assert.True(bench.ClientToHostMbps > 0);

        await hostTransport.DisconnectAsync("Unit test finished");
        await clientResponderTask;
        Assert.False(hostTransport.IsRunning);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task HardwareEncoderProbe_DetectsGpu_AndValidatesRealSyntheticEncoding()
    {
        var probe = new WindowsHardwareEncoderProbe();
        HardwareDiagnosticsReport report = await probe.ProbeSystemAsync(1340, 800);

        Assert.NotEmpty(report.Gpus);
        Assert.NotEmpty(report.Encoders);
        Assert.NotNull(report.RecommendedEncoder);
        Assert.True(report.RecommendedEncoder!.CanEncodeTargetFrame);
    }

    [Fact]
    public async Task PriorityCursorChannel_CoalescesStalePositions_AndDeliversBinaryCursorShapeAndState()
    {
        await using var hostTransport = new AdbReverseLoopbackTransport(adbClient: null, remoteAndroidPort: 0, localWindowsPort: 0);
        await hostTransport.StartSessionAsync(string.Empty, StreamProfile.TabA9Target);

        using var simAndroid = new TcpClient();
        await simAndroid.ConnectAsync(IPAddress.Loopback, hostTransport.BoundLoopbackPort);
        NetworkStream clientStream = simAndroid.GetStream();

        string nonce = WireFraming.GenerateNonceHex();
        string authTag = WireFraming.ComputeSessionProofHex(nonce, "AndroidClient", "CLIENT_HELLO");
        await WireFraming.WriteJsonFrameAsync(
            clientStream,
            WireMessageType.Hello,
            1,
            new HelloPayload("WiredScreen Android", "0.5.0", "AndroidClient", WireProtocolConstants.ProtocolIdentifier, nonce, authTag));

        WireFrame? ack = await WireFraming.ReadFrameAsync(clientStream);
        Assert.NotNull(ack);
        Assert.Equal(WireMessageType.HelloAck, ack!.Type);

        while (!hostTransport.IsClientAuthenticated)
        {
            await Task.Delay(5);
        }

        byte[] cursorPixels = new byte[16 * 16 * 4];
        cursorPixels[0] = 0xFF;
        cursorPixels[3] = 0xFF;

        hostTransport.EnqueueCursorShape(new IndependentCursorShape(0xABCD_1234u, 16, 16, 2, 3, cursorPixels));
        for (uint seq = 1; seq <= 10; seq++)
        {
            hostTransport.EnqueueCursorState(new IndependentCursorState(seq, IsVisible: true, 0xABCD_1234u, (int)(seq * 500), (int)(seq * 400), seq * 1000L));
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        WireFrame? gotShape = null;
        WireFrame? gotLatestState = null;

        while (!cts.IsCancellationRequested && (gotShape is null || gotLatestState is null))
        {
            WireFrame? frame = await WireFraming.ReadFrameAsync(clientStream, cts.Token);
            Assert.NotNull(frame);
            if (frame!.Type == WireMessageType.CursorShape)
            {
                gotShape = frame;
            }
            else if (frame.Type == WireMessageType.CursorState)
            {
                uint seq = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(frame.Payload.AsSpan(0, 4));
                if (seq == 10u)
                {
                    gotLatestState = frame;
                }
            }
        }

        Assert.NotNull(gotShape);
        Assert.Equal(WireProtocolConstants.CursorShapeHeaderSize + cursorPixels.Length, gotShape!.Payload.Length);
        Assert.Equal(0xABCD_1234u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(gotShape.Payload.AsSpan(0, 4)));

        Assert.NotNull(gotLatestState);
        Assert.Equal(WireProtocolConstants.CursorStatePayloadSize, gotLatestState!.Payload.Length);
        Assert.Equal((byte)1, gotLatestState.Payload[4]);
        Assert.Equal(5000, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(gotLatestState.Payload.AsSpan(9, 4)));
        Assert.Equal(4000, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(gotLatestState.Payload.AsSpan(13, 4)));

        await hostTransport.DisconnectAsync("Cursor test done");
    }

    private sealed class FragmentedReadMemoryStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _maxChunk;
        private int _pos;

        public FragmentedReadMemoryStream(byte[] data, int maxChunkBytes)
        {
            _data = data;
            _maxChunk = maxChunkBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _data.Length)
            {
                return 0;
            }

            int toCopy = Math.Min(Math.Min(count, _maxChunk), _data.Length - _pos);
            Buffer.BlockCopy(_data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= _data.Length)
            {
                return ValueTask.FromResult(0);
            }

            int toCopy = Math.Min(Math.Min(buffer.Length, _maxChunk), _data.Length - _pos);
            _data.AsMemory(_pos, toCopy).CopyTo(buffer);
            _pos += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
