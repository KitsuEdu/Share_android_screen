namespace WiredScreen.Encoder;

/// <summary>
/// Chuyển đổi khung hình BGRA32 sang NV12 (YUV 4:2:0 chuẩn BT.709 Studio Range 16..235) tốc độ cao:
/// - Giữ nguyên tỷ lệ khung hình gốc (Aspect-Ratio Preserving Fit Center / Letterbox): không kéo giãn, không méo giao diện,
///   không cắt mất Taskbar hay 4 cạnh desktop.
/// - Khi thu phóng độ phân giải (ví dụ màn hình 1920x1080 xuống cấu hình 1340x800 hoặc 1600x900), sử dụng
///   nội suy song tuyến tính dấu phẩy tĩnh 8-bit (2x2 Fixed-Point Bilinear Filtering) để giữ độ mịn và độ nét của chữ nhỏ.
/// - Hỗ trợ padding sang kích thước bề mặt mã hóa căn chỉnh (<c>codedWidth x codedHeight</c>) khi phần cứng yêu cầu bội số 16.
/// </summary>
public static class BgraToNv12Converter
{
    public static unsafe void ConvertPreservingAspectRatio(
        byte[] srcBgra,
        int srcWidth,
        int srcHeight,
        int srcRowPitch,
        byte[] dstNv12,
        int targetWidth,
        int targetHeight,
        int codedWidth,
        int codedHeight)
    {
        ArgumentNullException.ThrowIfNull(srcBgra);
        ArgumentNullException.ThrowIfNull(dstNv12);

        if (srcWidth < 2 || srcHeight < 2 || targetWidth < 2 || targetHeight < 2 || codedWidth < targetWidth || codedHeight < targetHeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(srcWidth),
                $"Kích thước chuyển đổi BGRA->NV12 không hợp lệ: Src={srcWidth}x{srcHeight}, Target={targetWidth}x{targetHeight}, Coded={codedWidth}x{codedHeight}.");
        }

        int minRowBytes = srcWidth * 4;
        if (srcRowPitch < minRowBytes)
        {
            throw new ArgumentException($"srcRowPitch ({srcRowPitch}) nhỏ hơn kích thước dòng BGRA tối thiểu ({minRowBytes}).", nameof(srcRowPitch));
        }

        long requiredSrcBytes = ((long)(srcHeight - 1) * srcRowPitch) + minRowBytes;
        if (srcBgra.LongLength < requiredSrcBytes)
        {
            throw new ArgumentException(
                $"Bộ đệm nguồn BGRA ({srcBgra.Length} bytes) nhỏ hơn dung lượng khung hình yêu cầu ({requiredSrcBytes} bytes cho {srcWidth}x{srcHeight}, pitch={srcRowPitch}).",
                nameof(srcBgra));
        }

        int yPlaneBytes = codedWidth * codedHeight;
        int totalBytes = yPlaneBytes + (yPlaneBytes / 2);
        if (dstNv12.Length < totalBytes)
        {
            throw new ArgumentException("Bộ đệm đích NV12 không đủ dung lượng.", nameof(dstNv12));
        }

        int activeW = targetWidth;
        int activeH = targetHeight;
        int offsetX = 0;
        int offsetY = 0;

        if (srcWidth != targetWidth || srcHeight != targetHeight)
        {
            double scaleX = (double)targetWidth / srcWidth;
            double scaleY = (double)targetHeight / srcHeight;
            double scale = Math.Min(scaleX, scaleY);

            activeW = Math.Clamp(((int)Math.Round(srcWidth * scale)) & ~1, 2, targetWidth & ~1);
            activeH = Math.Clamp(((int)Math.Round(srcHeight * scale)) & ~1, 2, targetHeight & ~1);
            offsetX = ((targetWidth - activeW) / 2) & ~1;
            offsetY = ((targetHeight - activeH) / 2) & ~1;
        }

        bool hasBorderOrPad = offsetX > 0 || offsetY > 0 || activeW < codedWidth || activeH < codedHeight;
        if (hasBorderOrPad)
        {
            dstNv12.AsSpan(0, yPlaneBytes).Fill(16);
            dstNv12.AsSpan(yPlaneBytes, yPlaneBytes / 2).Fill(128);
        }

        bool isDirect1To1 = (srcWidth == activeW) && (srcHeight == activeH) && (offsetX == 0) && (offsetY == 0);

        fixed (byte* pSrcBase = srcBgra)
        fixed (byte* pDstBase = dstNv12)
        {
            nint srcAddr = (nint)pSrcBase;
            nint dstYAddr = (nint)pDstBase;
            nint dstUvAddr = (nint)(pDstBase + yPlaneBytes);

            if (isDirect1To1)
            {
                Parallel.For(0, activeH / 2, pairY =>
                {
                    int y0 = pairY * 2;
                    int y1 = y0 + 1;

                    byte* sRow0 = (byte*)srcAddr + (y0 * srcRowPitch);
                    byte* sRow1 = (byte*)srcAddr + (y1 * srcRowPitch);
                    byte* dY0 = (byte*)dstYAddr + (y0 * codedWidth);
                    byte* dY1 = (byte*)dstYAddr + (y1 * codedWidth);
                    byte* dUv = (byte*)dstUvAddr + (pairY * codedWidth);

                    for (int x = 0; x < activeW; x += 2)
                    {
                        int sx0 = x * 4;
                        int sx1 = sx0 + 4;

                        int b00 = sRow0[sx0], g00 = sRow0[sx0 + 1], r00 = sRow0[sx0 + 2];
                        int b01 = sRow0[sx1], g01 = sRow0[sx1 + 1], r01 = sRow0[sx1 + 2];
                        int b10 = sRow1[sx0], g10 = sRow1[sx0 + 1], r10 = sRow1[sx0 + 2];
                        int b11 = sRow1[sx1], g11 = sRow1[sx1 + 1], r11 = sRow1[sx1 + 2];

                        dY0[x] = (byte)(((47 * r00 + 157 * g00 + 16 * b00 + 128) >> 8) + 16);
                        dY0[x + 1] = (byte)(((47 * r01 + 157 * g01 + 16 * b01 + 128) >> 8) + 16);
                        dY1[x] = (byte)(((47 * r10 + 157 * g10 + 16 * b10 + 128) >> 8) + 16);
                        dY1[x + 1] = (byte)(((47 * r11 + 157 * g11 + 16 * b11 + 128) >> 8) + 16);

                        int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                        dUv[x] = (byte)(((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128);
                        dUv[x + 1] = (byte)(((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128);
                    }
                });
            }
            else
            {
                // 2x2 Fixed-Point Bilinear Interpolation (8-bit fractional precision: 0..256)
                int maxSrcX = Math.Max(0, srcWidth - 1);
                int maxSrcY = Math.Max(0, srcHeight - 1);
                long stepXFp = ((long)srcWidth << 8) / activeW;
                long stepYFp = ((long)srcHeight << 8) / activeH;

                Parallel.For(0, activeH / 2, pairY =>
                {
                    int ay0 = pairY * 2;
                    int ay1 = ay0 + 1;
                    int dy0 = offsetY + ay0;
                    int dy1 = dy0 + 1;

                    byte* dY0 = (byte*)dstYAddr + (dy0 * codedWidth);
                    byte* dY1 = (byte*)dstYAddr + (dy1 * codedWidth);
                    byte* dUv = (byte*)dstUvAddr + ((dy0 / 2) * codedWidth);

                    long sy0Fp = ay0 * stepYFp;
                    long sy1Fp = ay1 * stepYFp;

                    int sy0A = Math.Min((int)(sy0Fp >> 8), maxSrcY);
                    int sy0B = Math.Min(sy0A + 1, maxSrcY);
                    int wy0 = (int)(sy0Fp & 0xFF);
                    int iwy0 = 256 - wy0;

                    int sy1A = Math.Min((int)(sy1Fp >> 8), maxSrcY);
                    int sy1B = Math.Min(sy1A + 1, maxSrcY);
                    int wy1 = (int)(sy1Fp & 0xFF);
                    int iwy1 = 256 - wy1;

                    byte* r0A = (byte*)srcAddr + (sy0A * srcRowPitch);
                    byte* r0B = (byte*)srcAddr + (sy0B * srcRowPitch);
                    byte* r1A = (byte*)srcAddr + (sy1A * srcRowPitch);
                    byte* r1B = (byte*)srcAddr + (sy1B * srcRowPitch);

                    for (int ax = 0; ax < activeW; ax += 2)
                    {
                        int dx0 = offsetX + ax;

                        SampleBilinearRgb(r0A, r0B, iwy0, wy0, ax * stepXFp, maxSrcX, out int r00, out int g00, out int b00);
                        SampleBilinearRgb(r0A, r0B, iwy0, wy0, (ax + 1) * stepXFp, maxSrcX, out int r01, out int g01, out int b01);
                        SampleBilinearRgb(r1A, r1B, iwy1, wy1, ax * stepXFp, maxSrcX, out int r10, out int g10, out int b10);
                        SampleBilinearRgb(r1A, r1B, iwy1, wy1, (ax + 1) * stepXFp, maxSrcX, out int r11, out int g11, out int b11);

                        dY0[dx0] = (byte)(((47 * r00 + 157 * g00 + 16 * b00 + 128) >> 8) + 16);
                        dY0[dx0 + 1] = (byte)(((47 * r01 + 157 * g01 + 16 * b01 + 128) >> 8) + 16);
                        dY1[dx0] = (byte)(((47 * r10 + 157 * g10 + 16 * b10 + 128) >> 8) + 16);
                        dY1[dx0 + 1] = (byte)(((47 * r11 + 157 * g11 + 16 * b11 + 128) >> 8) + 16);

                        int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                        dUv[dx0] = (byte)(((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128);
                        dUv[dx0 + 1] = (byte)(((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128);
                    }
                });
            }
        }
    }

    private static unsafe void SampleBilinearRgb(
        byte* rowA,
        byte* rowB,
        int invWy,
        int wy,
        long sxFp,
        int maxSrcX,
        out int r,
        out int g,
        out int b)
    {
        int sxA = Math.Min((int)(sxFp >> 8), maxSrcX);
        int sxB = Math.Min(sxA + 1, maxSrcX);
        int wx = (int)(sxFp & 0xFF);
        int invWx = 256 - wx;

        int oA = sxA * 4;
        int oB = sxB * 4;

        int w00 = invWx * invWy;
        int w01 = wx * invWy;
        int w10 = invWx * wy;
        int w11 = wx * wy;

        b = (rowA[oA] * w00 + rowA[oB] * w01 + rowB[oA] * w10 + rowB[oB] * w11 + 32768) >> 16;
        g = (rowA[oA + 1] * w00 + rowA[oB + 1] * w01 + rowB[oA + 1] * w10 + rowB[oB + 1] * w11 + 32768) >> 16;
        r = (rowA[oA + 2] * w00 + rowA[oB + 2] * w01 + rowB[oA + 2] * w10 + rowB[oB + 2] * w11 + 32768) >> 16;
    }
}
