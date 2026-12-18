namespace WiredScreen.Encoder;

/// <summary>
/// Phân tích luồng byte H.264 Annex-B để trích xuất SPS (NAL 7), PPS (NAL 8) và nhận diện IDR Keyframe (NAL 5).
/// </summary>
public static class H264NalParser
{
    public static void InspectAnnexB(
        ReadOnlySpan<byte> data,
        out bool hasIdrSlice,
        out byte[]? extractedSpsPps)
    {
        hasIdrSlice = false;
        extractedSpsPps = null;

        List<byte>? configAccum = null;
        int i = 0;
        int len = data.Length;

        while (i < len - 3)
        {
            int startCodeLen = GetStartCodeLength(data, i);
            if (startCodeLen == 0)
            {
                i++;
                continue;
            }

            int nalHeaderIdx = i + startCodeLen;
            if (nalHeaderIdx >= len)
            {
                break;
            }

            int nalType = data[nalHeaderIdx] & 0x1F;

            // Tìm vị trí bắt đầu của NAL kế tiếp
            int nextStart = nalHeaderIdx + 1;
            while (nextStart < len - 3 && GetStartCodeLength(data, nextStart) == 0)
            {
                nextStart++;
            }

            if (nextStart >= len - 3 && GetStartCodeLength(data, nextStart) == 0)
            {
                nextStart = len;
            }

            if (nalType == 5)
            {
                hasIdrSlice = true;
            }
            else if (nalType == 7 || nalType == 8)
            {
                configAccum ??= new List<byte>(128);
                // Chuẩn hóa về start code 4-byte 00 00 00 01 cho Android MediaCodec CSD
                configAccum.Add(0);
                configAccum.Add(0);
                configAccum.Add(0);
                configAccum.Add(1);
                for (int k = nalHeaderIdx; k < nextStart; k++)
                {
                    configAccum.Add(data[k]);
                }
            }

            i = nextStart;
        }

        if (configAccum is { Count: > 0 })
        {
            extractedSpsPps = configAccum.ToArray();
        }
    }

    private static int GetStartCodeLength(ReadOnlySpan<byte> data, int index)
    {
        if (index + 3 < data.Length &&
            data[index] == 0 && data[index + 1] == 0 && data[index + 2] == 0 && data[index + 3] == 1)
        {
            return 4;
        }

        if (index + 2 < data.Length &&
            data[index] == 0 && data[index + 1] == 0 && data[index + 2] == 1)
        {
            return 3;
        }

        return 0;
    }
}
