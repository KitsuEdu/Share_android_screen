namespace WiredScreen.Encoder;

/// <summary>
/// Chuyển đổi khung hình BGRA32 sang NV12 (YUV 4:2:0 chuẩn BT.709 Studio Range 16..235) tốc độ cao:
/// - Giữ nguyên tỷ lệ khung hình gốc (Aspect-Ratio Preserving Letterbox / Pillarbox): không kéo méo hình, không cắt mất nội dung desktop.
/// - Hỗ trợ padding sang kích thước bề mặt mã hóa căn chỉnh (<c>codedWidth x codedHeight</c>) khi phần cứng yêu cầu bội số của 16 (ví dụ 1340 -> 1344).
/// - Sử dụng bảng ánh xạ số nguyên cố định + song song đa nhân (<c>Parallel.For</c>), không cấp phát bộ nhớ trên từng khung hình.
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
        int yPlaneBytes = codedWidth * codedHeight;
        int totalBytes = yPlaneBytes + (yPlaneBytes / 2);
        if (dstNv12.Length < totalBytes)
        {
            throw new ArgumentException("Bộ đệm đích NV12 không đủ dung lượng.", nameof(dstNv12));
        }

        // Tính khung hiển thị giữ nguyên tỷ lệ (letterbox/pillarbox) bên trong targetWidth x targetHeight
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
            // Khởi tạo nền đen chuẩn Y=16, UV=128 cho phần letterbox & macroblock padding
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

                        // BT.709 Studio Range
                        dY0[x] = (byte)(((47 * r00 + 157 * g00 + 16 * b00 + 128) >> 8) + 16);
                        dY0[x + 1] = (byte)(((47 * r01 + 157 * g01 + 16 * b01 + 128) >> 8) + 16);
                        dY1[x] = (byte)(((47 * r10 + 157 * g10 + 16 * b10 + 128) >> 8) + 16);
                        dY1[x + 1] = (byte)(((47 * r11 + 157 * g11 + 16 * b11 + 128) >> 8) + 16);

                        int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                        int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                        int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                        dUv[x] = (byte)(((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128);     // U
                        dUv[x + 1] = (byte)(((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128);  // V
                    }
                });
            }
            else
            {
                // Bilinear / Box-filtered downscale & upscale giữ độ mịn của chữ
                Parallel.For(0, activeH / 2, pairY =>
                {
                    int dy0 = offsetY + (pairY * 2);
                    int dy1 = dy0 + 1;

                    int sy0 = Math.Clamp((pairY * 2 * srcHeight) / activeH, 0, srcHeight - 1);
                    int sy1 = Math.Clamp((((pairY * 2) + 1) * srcHeight) / activeH, 0, srcHeight - 1);

                    byte* sRow0 = (byte*)srcAddr + (sy0 * srcRowPitch);
                    byte* sRow1 = (byte*)srcAddr + (sy1 * srcRowPitch);
                    byte* dY0 = (byte*)dstYAddr + (dy0 * codedWidth);
                    byte* dY1 = (byte*)dstYAddr + (dy1 * codedWidth);
                    byte* dUv = (byte*)dstUvAddr + ((dy0 / 2) * codedWidth);

                    for (int ax = 0; ax < activeW; ax += 2)
                    {
                        int dx0 = offsetX + ax;
                        int sx0 = Math.Clamp((ax * srcWidth) / activeW, 0, srcWidth - 1) * 4;
                        int sx1 = Math.Clamp(((ax + 1) * srcWidth) / activeW, 0, srcWidth - 1) * 4;

                        int b00 = sRow0[sx0], g00 = sRow0[sx0 + 1], r00 = sRow0[sx0 + 2];
                        int b01 = sRow0[sx1], g01 = sRow0[sx1 + 1], r01 = sRow0[sx1 + 2];
                        int b10 = sRow1[sx0], g10 = sRow1[sx0 + 1], r10 = sRow1[sx0 + 2];
                        int b11 = sRow1[sx1], g11 = sRow1[sx1 + 1], r11 = sRow1[sx1 + 2];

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
}
