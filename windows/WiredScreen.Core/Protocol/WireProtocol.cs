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
    Error = 10
}

public static class WireProtocolConstants
{
    public const uint Magic = 0x5753524E; // "WSRN"
    public const byte Version = 1;
    public const int HeaderSize = 24;
    public const int MaxPayloadSize = 4 * 1024 * 1024; // 4 MiB safety cap for Task 01 control & benchmark frames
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

/// <summary>
/// Xử lý framing nhị phân 24-byte Big-Endian an toàn với partial read/write và kiểm tra giới hạn payload.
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

    /// <summary>
    /// Tạo payload nhị phân tổng hợp có kèm 4-byte CRC32 ở đầu để kiểm tra toàn vẹn dữ liệu hai chiều.
    /// Layout: [0..3: ExpectedCrc32 BigEndian][4: Flags (bit0 = RequestEcho)][5..N: Deterministic Pattern].
    /// </summary>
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
            // Xorshift32 nhanh, không cấp phát bộ nhớ phụ, tạo dữ liệu nhị phân đa dạng (không toàn 0)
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
            return null; // Clean EOF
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
        uint messageId = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8, 4));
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
