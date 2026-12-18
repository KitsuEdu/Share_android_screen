using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WiredScreen.Core.Protocol;

public enum WireMessageType : byte
{
    Hello = 1,
    HelloAck = 2,
    DeviceInfo = 3,
    Capabilities = 4,
    Ping = 5,
    Pong = 6,
    TestData = 7,
    TestResult = 8,
    Disconnect = 9,
    Error = 10,

    // Task 03 + Task 04A Streaming Extension
    StreamConfig = 11,
    StreamStart = 12,
    StreamStop = 13,
    VideoConfig = 14,
    VideoFrame = 15,
    RequestKeyframe = 16,
    StreamStats = 17,
    StreamError = 18,

    // Task 05A Low-Latency Independent Cursor Extension (Binary Pure, No JSON/Base64)
    CursorState = 19,
    CursorShape = 20
}

[Flags]
public enum VideoFrameFlags : ushort
{
    None = 0,
    Keyframe = 1 << 0,
    CodecConfig = 1 << 1,
    EndOfStream = 1 << 2
}

public static class WireProtocolConstants
{
    public const uint Magic = 0x5753524E; // "WSRN"
    public const byte Version = 1;
    public const int HeaderSize = 24;
    public const int VideoFrameSubHeaderSize = 16; // [0..7: FrameId UInt64 BE][8..15: PtsUs Int64 BE]
    public const int CursorStatePayloadSize = 25;  // [0..3: Seq UInt32][4: Visible Byte][5..8: ShapeId UInt32][9..12: NormX Int32][13..16: NormY Int32][17..24: TsUs Int64]
    public const int CursorShapeHeaderSize = 20;   // [0..3: ShapeId UInt32][4..7: W Int32][8..11: H Int32][12..15: HotX Int32][16..19: HotY Int32] + BGRA32 pixels
    public const int MaxPayloadSize = 4 * 1024 * 1024; // 4 MiB safety cap before allocation
    public const int DefaultLoopbackPort = 38451;
    public const string ProtocolIdentifier = "WIREDSCREEN-USB-V1";
}

public sealed record WireFrame(
    byte Version,
    WireMessageType Type,
    ushort Flags,
    uint MessageId,
    long TimestampUnixMs,
    byte[] Payload)
{
    public string PayloadAsUtf8() => Encoding.UTF8.GetString(Payload);

    public T? DeserializeJson<T>() => JsonSerializer.Deserialize<T>(Payload, WireJson.Options);
}

public static class WireJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };
}

public sealed record HelloPayload(
    string AppName,
    string AppVersion,
    string Role,
    string ProtocolId,
    string NonceHex,
    string? AuthTagHex = null);

public sealed record HelloAckPayload(
    bool Accepted,
    string SessionId,
    string HostAppVersion,
    string ClientNonceEchoHex,
    string AuthProofHex,
    string SelectedProfileId,
    string? Message = null);

public sealed record PeerDeviceInfoPayload(
    string Role,
    string DeviceName,
    string Manufacturer,
    string OsVersion,
    int ApiOrBuild,
    string Architecture,
    int ScreenWidth,
    int ScreenHeight,
    int DensityDpi,
    double RefreshRateHz);

public sealed record PeerCapabilitiesPayload(
    string Role,
    IReadOnlyList<string> H264Codecs,
    bool SupportsHardwareH264,
    bool SupportsLowLatency,
    int MaxSupportedWidth,
    int MaxSupportedHeight,
    int MaxSupportedFps);

public sealed record TestResultPayload(
    uint CorrelatedMessageId,
    int ReceivedBytes,
    uint ComputedCrc32,
    bool IntegrityValid,
    long ProcessingTimeUs,
    bool RequestEchoBack = false);

public sealed record DisconnectPayload(string Reason);

public sealed record ErrorPayload(string Code, string Message);

public sealed record StreamConfigPayload(
    string SessionId,
    ulong StreamGeneration,
    string CodecMime,
    int Width,
    int Height,
    int CodedWidth,
    int CodedHeight,
    int Fps,
    int BitrateBps,
    string EncoderName,
    bool IsHardwareEncoder,
    string SourceKind,
    string SourceName,
    int SourceWidth = 0,
    int SourceHeight = 0);

public sealed record StreamStartPayload(
    string SessionId,
    ulong StreamGeneration);

public sealed record StreamStopPayload(
    string SessionId,
    ulong StreamGeneration,
    string Reason);

public sealed record RequestKeyframePayload(
    string SessionId,
    string Reason,
    ulong LastDecodedFrameId);

public sealed record StreamStatsPayload(
    string SessionId,
    double ReceivedFps,
    double DecodedFps,
    double RenderedFps,
    string DecoderName,
    bool IsHardwareDecoder,
    double AverageDecodeMs,
    int QueueDepth,
    long DroppedFrames,
    double AppMemoryMb,
    int BatteryPercent,
    double BatteryTempCelsius,
    double FrameIntervalP95Ms = 0.0,
    double DisplayRefreshHz = 60.0);

public sealed record StreamErrorPayload(
    string SessionId,
    string Code,
    string Message,
    bool Fatal);

/// <summary>
/// Xử lý framing nhị phân 24-byte Big-Endian an toàn với partial read/write và kiểm tra giới hạn payload.
/// Gói VIDEO_CONFIG và VIDEO_FRAME truyền nhị phân thuần (16-byte subheader + H.264 Annex-B NAL), tuyệt đối không dùng JSON/Base64.
/// </summary>
public static class WireFraming
{
    private static readonly byte[] SharedSessionDomainKey =
        Encoding.UTF8.GetBytes("WiredScreen.LocalLoopback.SessionGuard.v1");

    public static string GenerateNonceHex(int byteCount = 16)
    {
        Span<byte> bytes = stackalloc byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    public static string ComputeSessionProofHex(string firstNonceHex, string secondNonceHex, string role)
    {
        string material = $"{WireProtocolConstants.ProtocolIdentifier}:{role}:{firstNonceHex}:{secondNonceHex}";
        byte[] mac = HMACSHA256.HashData(SharedSessionDomainKey, Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(mac);
    }

    /// <summary>
    /// CRC-32 IEEE 802.3 (tương thích chuẩn <c>java.util.zip.CRC32</c> trên Android).
    /// </summary>
    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                uint mask = (uint)-(int)(crc & 1u);
                crc = (crc >> 1) ^ (0xEDB8_8320u & mask);
            }
        }

        return ~crc;
    }

    public static void WriteVideoSubHeader(Span<byte> destination, ulong frameId, long presentationTimestampUs)
    {
        BinaryPrimitives.WriteUInt64BigEndian(destination[0..8], frameId);
        BinaryPrimitives.WriteInt64BigEndian(destination[8..16], presentationTimestampUs);
    }

    public static (ulong FrameId, long PresentationTimestampUs) ReadVideoSubHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < WireProtocolConstants.VideoFrameSubHeaderSize)
        {
            throw new InvalidDataException($"Payload video quá ngắn ({payload.Length} bytes).");
        }

        ulong frameId = BinaryPrimitives.ReadUInt64BigEndian(payload[0..8]);
        long ptsUs = BinaryPrimitives.ReadInt64BigEndian(payload[8..16]);
        return (frameId, ptsUs);
    }

    public static void WriteCursorStatePayload(
        Span<byte> destination,
        uint sequenceNumber,
        bool isVisible,
        uint shapeId,
        int normalizedXPermille10,
        int normalizedYPermille10,
        long timestampUs)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination[0..4], sequenceNumber);
        destination[4] = isVisible ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(destination[5..9], shapeId);
        BinaryPrimitives.WriteInt32BigEndian(destination[9..13], normalizedXPermille10);
        BinaryPrimitives.WriteInt32BigEndian(destination[13..17], normalizedYPermille10);
        BinaryPrimitives.WriteInt64BigEndian(destination[17..25], timestampUs);
    }

    public static byte[] EncodeCursorShapePayload(
        uint shapeId,
        int width,
        int height,
        int hotspotX,
        int hotspotY,
        ReadOnlySpan<byte> bgraPixels)
    {
        byte[] payload = new byte[WireProtocolConstants.CursorShapeHeaderSize + bgraPixels.Length];
        Span<byte> span = payload;
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], shapeId);
        BinaryPrimitives.WriteInt32BigEndian(span[4..8], width);
        BinaryPrimitives.WriteInt32BigEndian(span[8..12], height);
        BinaryPrimitives.WriteInt32BigEndian(span[12..16], hotspotX);
        BinaryPrimitives.WriteInt32BigEndian(span[16..20], hotspotY);
        bgraPixels.CopyTo(span[WireProtocolConstants.CursorShapeHeaderSize..]);
        return payload;
    }

    public static byte[] BuildSyntheticTestPayload(int totalBytes, uint seed, bool requestEchoBack)
    {
        if (totalBytes < 16 || totalBytes > WireProtocolConstants.MaxPayloadSize)
        {
            throw new ArgumentOutOfRangeException(nameof(totalBytes), $"Kích thước test payload phải từ 16 đến {WireProtocolConstants.MaxPayloadSize} byte.");
        }

        byte[] buffer = new byte[totalBytes];
        buffer[4] = requestEchoBack ? (byte)1 : (byte)0;

        uint state = seed == 0 ? 0x9E3779B9u : seed;
        for (int i = 5; i < totalBytes; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            buffer[i] = (byte)(state & 0xFF);
        }

        uint crc = ComputeCrc32(buffer.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(0, 4), crc);
        return buffer;
    }

    public static (bool IsValid, uint ExpectedCrc, uint ActualCrc, bool EchoRequested) VerifySyntheticTestPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5)
        {
            return (false, 0, 0, false);
        }

        uint expected = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
        bool echoRequested = (payload[4] & 0x01) != 0;
        uint actual = ComputeCrc32(payload[4..]);
        return (expected == actual, expected, actual, echoRequested);
    }

    public static byte[] EncodeFrame(WireMessageType type, uint messageId, ReadOnlySpan<byte> payload, ushort flags = 0, long? timestampUnixMs = null)
    {
        if (payload.Length > WireProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidOperationException($"Payload vượt giới hạn cho phép ({payload.Length} > {WireProtocolConstants.MaxPayloadSize} bytes).");
        }

        byte[] packet = new byte[WireProtocolConstants.HeaderSize + payload.Length];
        WriteHeader(packet.AsSpan(0, WireProtocolConstants.HeaderSize), type, flags, messageId, timestampUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (uint)payload.Length);
        payload.CopyTo(packet.AsSpan(WireProtocolConstants.HeaderSize));
        return packet;
    }

    public static void WriteHeader(Span<byte> header, WireMessageType type, ushort flags, uint messageId, long timestampUnixMs, uint payloadLength)
    {
        BinaryPrimitives.WriteUInt32BigEndian(header[0..4], WireProtocolConstants.Magic);
        header[4] = WireProtocolConstants.Version;
        header[5] = (byte)type;
        BinaryPrimitives.WriteUInt16BigEndian(header[6..8], flags);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..12], messageId);
        BinaryPrimitives.WriteInt64BigEndian(header[12..20], timestampUnixMs);
        BinaryPrimitives.WriteUInt32BigEndian(header[20..24], payloadLength);
    }

    public static async Task WriteFrameAsync(Stream stream, WireMessageType type, uint messageId, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default, ushort flags = 0)
    {
        if (payload.Length > WireProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidOperationException($"Payload vượt giới hạn cho phép ({payload.Length} > {WireProtocolConstants.MaxPayloadSize} bytes).");
        }

        byte[] header = new byte[WireProtocolConstants.HeaderSize];
        WriteHeader(header, type, flags, messageId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (uint)payload.Length);

        await stream.WriteAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (!payload.IsEmpty)
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task WriteVideoBinaryFrameAsync(
        Stream stream,
        WireMessageType type,
        uint messageId,
        ushort flags,
        ulong frameId,
        long ptsUs,
        ReadOnlyMemory<byte> annexBData,
        CancellationToken cancellationToken = default)
    {
        int totalPayloadLen = WireProtocolConstants.VideoFrameSubHeaderSize + annexBData.Length;
        if (totalPayloadLen > WireProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidOperationException($"Khung video vượt giới hạn an toàn ({totalPayloadLen} > {WireProtocolConstants.MaxPayloadSize} bytes).");
        }

        int wireTotal = WireProtocolConstants.HeaderSize + totalPayloadLen;
        byte[] pooled = System.Buffers.ArrayPool<byte>.Shared.Rent(wireTotal);
        try
        {
            WriteHeader(pooled.AsSpan(0, WireProtocolConstants.HeaderSize), type, flags, messageId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), (uint)totalPayloadLen);
            WriteVideoSubHeader(pooled.AsSpan(WireProtocolConstants.HeaderSize, WireProtocolConstants.VideoFrameSubHeaderSize), frameId, ptsUs);
            if (!annexBData.IsEmpty)
            {
                annexBData.Span.CopyTo(pooled.AsSpan(WireProtocolConstants.HeaderSize + WireProtocolConstants.VideoFrameSubHeaderSize));
            }

            // Gộp thành 1 lần gọi WriteAsync duy nhất với ArrayPool để giảm phân mảnh syscall TCP/ADB USB và 0 cấp phát rác GC
            await stream.WriteAsync(pooled.AsMemory(0, wireTotal), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(pooled);
        }
    }

    public static Task WriteJsonFrameAsync<T>(Stream stream, WireMessageType type, uint messageId, T payloadObject, CancellationToken cancellationToken = default)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payloadObject, WireJson.Options);
        return WriteFrameAsync(stream, type, messageId, jsonBytes, cancellationToken);
    }

    public static async Task<WireFrame?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[WireProtocolConstants.HeaderSize];
        int firstRead = await ReadExactOrEofAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (firstRead == 0)
        {
            return null;
        }

        uint magic = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
        if (magic != WireProtocolConstants.Magic)
        {
            throw new InvalidDataException($"Magic header không hợp lệ: 0x{magic:X8} (kỳ vọng 0x{WireProtocolConstants.Magic:X8}).");
        }

        byte version = header[4];
        if (version != WireProtocolConstants.Version)
        {
            throw new InvalidDataException($"Phiên bản giao thức không tương thích: {version} (hỗ trợ: {WireProtocolConstants.Version}).");
        }

        byte rawType = header[5];
        if (!Enum.IsDefined(typeof(WireMessageType), rawType))
        {
            throw new InvalidDataException($"MessageType không xác định: {rawType}.");
        }

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(6, 2));
        uint messageId = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        long timestampMs = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(12, 8));
        uint payloadLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20, 4));

        if (payloadLength > WireProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidDataException($"Kích thước payload vượt quá giới hạn an toàn: {payloadLength} bytes.");
        }

        byte[] payload = payloadLength == 0 ? Array.Empty<byte>() : new byte[payloadLength];
        if (payloadLength > 0)
        {
            await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        }

        return new WireFrame(version, (WireMessageType)rawType, flags, messageId, timestampMs, payload);
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                {
                    return 0;
                }

                throw new EndOfStreamException($"Luồng bị đóng giữa chừng khi đang đọc header ({offset}/{buffer.Length} bytes).");
            }

            offset += read;
        }

        return offset;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException($"Luồng bị đóng giữa chừng khi đang đọc payload ({offset}/{buffer.Length} bytes).");
            }

            offset += read;
        }
    }
}
