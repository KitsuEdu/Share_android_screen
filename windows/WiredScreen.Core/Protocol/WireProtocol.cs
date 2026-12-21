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
    CursorShape = 20,

    // Task 06 Touch Input & Gesture Control Extension (Authenticated USB Loopback Only)
    InputCapabilities = 21,
    InputEnable = 22,
    InputDisable = 23,
    InputModeChanged = 24,
    TouchFrame = 25,
    TouchCancelAll = 26,
    MouseMove = 27,
    MouseButton = 28,
    MouseScroll = 29,
    InputStateReset = 30,
    InputError = 31,
    DisplayGeometry = 32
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
    public const int TouchFrameHeaderSize = 22;    // [0..3: Seq u32][4..11: Gen u64][12..19: TsUs i64][20: Count u8][21: Reserved u8]
    public const int TouchContactRecordSize = 18;  // [0..1: PtrId u16][2: Action u8][3: Tool u8][4..7: NormX100k i32][8..11: NormY100k i32][12..13: Pressure u16][14..15: Radius u16][16: Flags u8][17: Reserved u8]
    public const int MaxTouchContactsPerFrame = 10;
    public const int NormalizedInputScale = 100_000;
    public const int TouchCancelAllPayloadSize = 13; // [0..3: Seq u32][4..11: Gen u64][12: Reason u8]
    public const int MouseMovePayloadSize = 28;      // [0..3: Seq u32][4..11: Gen u64][12..15: Dx256 i32][16..19: Dy256 i32][20..27: TsUs i64]
    public const int MouseButtonPayloadSize = 22;    // [0..3: Seq u32][4..11: Gen u64][12: Button u8][13: Action u8][14..21: TsUs i64]
    public const int MouseScrollPayloadSize = 28;    // [0..3: Seq u32][4..11: Gen u64][12..15: WheelX i32][16..19: WheelY i32][20..27: TsUs i64]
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
    double RefreshRateHz,
    int? NativeWidth = null,
    int? NativeHeight = null,
    IReadOnlyList<double>? SupportedRefreshRates = null);

public sealed record DecoderVideoMode(int Width, int Height, int Fps);

public sealed record PeerCapabilitiesPayload(
    string Role,
    IReadOnlyList<string> H264Codecs,
    bool SupportsHardwareH264,
    bool SupportsLowLatency,
    int MaxSupportedWidth,
    int MaxSupportedHeight,
    int MaxSupportedFps,
    IReadOnlyList<DecoderVideoMode>? H264HardwareModes = null);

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
    double DisplayRefreshHz = 60.0,
    int DecodedCropWidth = 0,
    int DecodedCropHeight = 0,
    int DecodedBufferWidth = 0,
    int DecodedBufferHeight = 0,
    int SurfaceLayoutWidthPx = 0,
    int SurfaceLayoutHeightPx = 0);

public sealed record StreamErrorPayload(
    string SessionId,
    string Code,
    string Message,
    bool Fatal);

public sealed record InputCapabilitiesPayload(
    string SessionId,
    string Role,
    int MaxTouchPoints,
    bool SupportsNativeTouchInjection,
    bool SupportsStylusHoverAndPressure,
    bool SupportsTrackpadRelativeMouse,
    IReadOnlyList<string> SupportedModes);

public sealed record InputPermissionPayload(
    string SessionId,
    ulong DisplayGeneration,
    bool Allowed,
    string ActiveMode,
    string Reason);

public sealed record InputModeChangedPayload(
    string SessionId,
    ulong DisplayGeneration,
    string RequestedByRole,
    string Mode,
    bool HostInputAllowed);

public sealed record InputStateResetPayload(
    string SessionId,
    ulong DisplayGeneration,
    string Reason);

public sealed record InputErrorPayload(
    string SessionId,
    string Code,
    string Message);

public sealed record DisplayGeometryPayload(
    string SessionId,
    ulong DisplayGeneration,
    string SourceId,
    string SourceName,
    string SourceKind,
    int VirtualDesktopLeft,
    int VirtualDesktopTop,
    int SourceWidth,
    int SourceHeight,
    int StreamWidth,
    int StreamHeight,
    int CodedWidth,
    int CodedHeight,
    int ActiveContentOffsetX,
    int ActiveContentOffsetY,
    int ActiveContentWidth,
    int ActiveContentHeight,
    int DpiScalePercent,
    string Orientation);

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

    public static byte[] EncodeTouchFramePayload(
        uint sequenceNumber,
        ulong displayGeneration,
        long clientTimestampUs,
        ReadOnlySpan<WiredScreen.Core.Models.TouchContactSample> contacts)
    {
        if (contacts.IsEmpty || contacts.Length > WireProtocolConstants.MaxTouchContactsPerFrame)
        {
            throw new ArgumentOutOfRangeException(
                nameof(contacts),
                $"Số lượng điểm chạm trong TOUCH_FRAME phải từ 1 đến {WireProtocolConstants.MaxTouchContactsPerFrame} (nhận {contacts.Length}).");
        }

        byte[] payload = new byte[WireProtocolConstants.TouchFrameHeaderSize + (contacts.Length * WireProtocolConstants.TouchContactRecordSize)];
        Span<byte> span = payload;
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], sequenceNumber);
        BinaryPrimitives.WriteUInt64BigEndian(span[4..12], displayGeneration);
        BinaryPrimitives.WriteInt64BigEndian(span[12..20], clientTimestampUs);
        span[20] = (byte)contacts.Length;
        span[21] = 0;

        int offset = WireProtocolConstants.TouchFrameHeaderSize;
        for (int i = 0; i < contacts.Length; i++)
        {
            ref readonly var c = ref contacts[i];
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), c.PointerId);
            span[offset + 2] = (byte)c.Action;
            span[offset + 3] = (byte)c.ToolKind;
            BinaryPrimitives.WriteInt32BigEndian(span.Slice(offset + 4, 4), c.NormalizedXPermille100);
            BinaryPrimitives.WriteInt32BigEndian(span.Slice(offset + 8, 4), c.NormalizedYPermille100);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset + 12, 2), c.PressurePermille);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset + 14, 2), c.ContactRadiusPermille10);
            span[offset + 16] = c.Flags;
            span[offset + 17] = 0;
            offset += WireProtocolConstants.TouchContactRecordSize;
        }

        return payload;
    }

    public static bool TryDecodeTouchFramePayload(ReadOnlySpan<byte> payload, out WiredScreen.Core.Models.TouchFramePacket? packet, out string error)
    {
        packet = null;
        error = string.Empty;

        if (payload.Length < WireProtocolConstants.TouchFrameHeaderSize)
        {
            error = $"Payload TOUCH_FRAME quá ngắn ({payload.Length} bytes).";
            return false;
        }

        uint seq = BinaryPrimitives.ReadUInt32BigEndian(payload[0..4]);
        ulong gen = BinaryPrimitives.ReadUInt64BigEndian(payload[4..12]);
        long tsUs = BinaryPrimitives.ReadInt64BigEndian(payload[12..20]);
        byte count = payload[20];

        if (count == 0 || count > WireProtocolConstants.MaxTouchContactsPerFrame)
        {
            error = $"Số điểm chạm TOUCH_FRAME không hợp lệ ({count}).";
            return false;
        }

        int expectedBytes = WireProtocolConstants.TouchFrameHeaderSize + (count * WireProtocolConstants.TouchContactRecordSize);
        if (payload.Length != expectedBytes)
        {
            error = $"Kích thước payload TOUCH_FRAME sai lệch ({payload.Length} != {expectedBytes}).";
            return false;
        }

        var contacts = new WiredScreen.Core.Models.TouchContactSample[count];
        int offset = WireProtocolConstants.TouchFrameHeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort pointerId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2));
            byte rawAction = payload[offset + 2];
            byte rawTool = payload[offset + 3];
            int normX = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(offset + 4, 4));
            int normY = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(offset + 8, 4));
            ushort pressure = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset + 12, 2));
            ushort radius = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset + 14, 2));
            byte flags = payload[offset + 16];

            if (!Enum.IsDefined(typeof(WiredScreen.Core.Models.TouchContactAction), rawAction))
            {
                error = $"TouchContactAction không hợp lệ: {rawAction}.";
                return false;
            }

            if (pointerId >= 256)
            {
                error = $"PointerId vượt giới hạn an toàn: {pointerId}.";
                return false;
            }

            if (normX < -20_000 || normX > 120_000 || normY < -20_000 || normY > 120_000)
            {
                error = $"Tọa độ cảm ứng chuẩn hóa nằm ngoài biên cho phép: ({normX}, {normY}).";
                return false;
            }

            var tool = Enum.IsDefined(typeof(WiredScreen.Core.Models.TouchToolKind), rawTool)
                ? (WiredScreen.Core.Models.TouchToolKind)rawTool
                : WiredScreen.Core.Models.TouchToolKind.Finger;

            contacts[i] = new WiredScreen.Core.Models.TouchContactSample(
                PointerId: pointerId,
                Action: (WiredScreen.Core.Models.TouchContactAction)rawAction,
                ToolKind: tool,
                NormalizedXPermille100: Math.Clamp(normX, 0, WireProtocolConstants.NormalizedInputScale),
                NormalizedYPermille100: Math.Clamp(normY, 0, WireProtocolConstants.NormalizedInputScale),
                PressurePermille: Math.Min(pressure, (ushort)1024),
                ContactRadiusPermille10: Math.Min(radius, (ushort)10_000),
                Flags: flags);

            offset += WireProtocolConstants.TouchContactRecordSize;
        }

        packet = new WiredScreen.Core.Models.TouchFramePacket(seq, gen, tsUs, contacts);
        return true;
    }

    public static byte[] EncodeTouchCancelAllPayload(uint sequenceNumber, ulong displayGeneration, byte reasonCode)
    {
        byte[] payload = new byte[WireProtocolConstants.TouchCancelAllPayloadSize];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), sequenceNumber);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), displayGeneration);
        payload[12] = reasonCode;
        return payload;
    }

    public static bool TryDecodeTouchCancelAllPayload(ReadOnlySpan<byte> payload, out WiredScreen.Core.Models.TouchCancelAllPacket? packet)
    {
        packet = null;
        if (payload.Length != WireProtocolConstants.TouchCancelAllPayloadSize)
        {
            return false;
        }

        uint seq = BinaryPrimitives.ReadUInt32BigEndian(payload[0..4]);
        ulong gen = BinaryPrimitives.ReadUInt64BigEndian(payload[4..12]);
        packet = new WiredScreen.Core.Models.TouchCancelAllPacket(seq, gen, payload[12]);
        return true;
    }

    public static byte[] EncodeMouseMovePayload(in WiredScreen.Core.Models.MouseMovePacket move)
    {
        byte[] payload = new byte[WireProtocolConstants.MouseMovePayloadSize];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), move.SequenceNumber);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), move.DisplayGeneration);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(12, 4), move.DeltaXSubpixel256);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(16, 4), move.DeltaYSubpixel256);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(20, 8), move.ClientTimestampUs);
        return payload;
    }

    public static bool TryDecodeMouseMovePayload(ReadOnlySpan<byte> payload, out WiredScreen.Core.Models.MouseMovePacket move)
    {
        move = default;
        if (payload.Length != WireProtocolConstants.MouseMovePayloadSize)
        {
            return false;
        }

        uint seq = BinaryPrimitives.ReadUInt32BigEndian(payload[0..4]);
        ulong gen = BinaryPrimitives.ReadUInt64BigEndian(payload[4..12]);
        int dx = BinaryPrimitives.ReadInt32BigEndian(payload[12..16]);
        int dy = BinaryPrimitives.ReadInt32BigEndian(payload[16..20]);
        long ts = BinaryPrimitives.ReadInt64BigEndian(payload[20..28]);

        // Chặn giá trị nhảy biên bất thường (> 8192 px mỗi gói)
        const int maxDeltaSubpixel = 8192 * 256;
        if (Math.Abs((long)dx) > maxDeltaSubpixel || Math.Abs((long)dy) > maxDeltaSubpixel)
        {
            return false;
        }

        move = new WiredScreen.Core.Models.MouseMovePacket(seq, gen, dx, dy, ts);
        return true;
    }

    public static byte[] EncodeMouseButtonPayload(in WiredScreen.Core.Models.MouseButtonPacket btn)
    {
        byte[] payload = new byte[WireProtocolConstants.MouseButtonPayloadSize];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), btn.SequenceNumber);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), btn.DisplayGeneration);
        payload[12] = (byte)btn.Button;
        payload[13] = (byte)btn.Action;
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(14, 8), btn.ClientTimestampUs);
        return payload;
    }

    public static bool TryDecodeMouseButtonPayload(ReadOnlySpan<byte> payload, out WiredScreen.Core.Models.MouseButtonPacket btn)
    {
        btn = default;
        if (payload.Length != WireProtocolConstants.MouseButtonPayloadSize)
        {
            return false;
        }

        uint seq = BinaryPrimitives.ReadUInt32BigEndian(payload[0..4]);
        ulong gen = BinaryPrimitives.ReadUInt64BigEndian(payload[4..12]);
        byte rawButton = payload[12];
        byte rawAction = payload[13];
        long ts = BinaryPrimitives.ReadInt64BigEndian(payload[14..22]);

        if (!Enum.IsDefined(typeof(WiredScreen.Core.Models.RemoteMouseButton), rawButton) ||
            !Enum.IsDefined(typeof(WiredScreen.Core.Models.RemoteMouseButtonAction), rawAction))
        {
            return false;
        }

        btn = new WiredScreen.Core.Models.MouseButtonPacket(
            seq,
            gen,
            (WiredScreen.Core.Models.RemoteMouseButton)rawButton,
            (WiredScreen.Core.Models.RemoteMouseButtonAction)rawAction,
            ts);
        return true;
    }

    public static byte[] EncodeMouseScrollPayload(in WiredScreen.Core.Models.MouseScrollPacket scroll)
    {
        byte[] payload = new byte[WireProtocolConstants.MouseScrollPayloadSize];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), scroll.SequenceNumber);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), scroll.DisplayGeneration);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(12, 4), scroll.WheelDeltaX);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(16, 4), scroll.WheelDeltaY);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(20, 8), scroll.ClientTimestampUs);
        return payload;
    }

    public static bool TryDecodeMouseScrollPayload(ReadOnlySpan<byte> payload, out WiredScreen.Core.Models.MouseScrollPacket scroll)
    {
        scroll = default;
        if (payload.Length != WireProtocolConstants.MouseScrollPayloadSize)
        {
            return false;
        }

        uint seq = BinaryPrimitives.ReadUInt32BigEndian(payload[0..4]);
        ulong gen = BinaryPrimitives.ReadUInt64BigEndian(payload[4..12]);
        int wx = BinaryPrimitives.ReadInt32BigEndian(payload[12..16]);
        int wy = BinaryPrimitives.ReadInt32BigEndian(payload[16..20]);
        long ts = BinaryPrimitives.ReadInt64BigEndian(payload[20..28]);

        const int maxWheelDelta = 120 * 64;
        if (Math.Abs((long)wx) > maxWheelDelta || Math.Abs((long)wy) > maxWheelDelta)
        {
            return false;
        }

        scroll = new WiredScreen.Core.Models.MouseScrollPacket(seq, gen, wx, wy, ts);
        return true;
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
