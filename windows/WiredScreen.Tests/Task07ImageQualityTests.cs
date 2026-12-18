using System.Runtime.Versioning;
using WiredScreen.Core.Models;
using WiredScreen.Encoder;
using WiredScreen.Input;

namespace WiredScreen.Tests;

[SupportedOSPlatform("windows")]
public sealed class Task07ImageQualityTests
{
    [Fact]
    public void Direct1To1SpatialBypass_PreservesExactSinglePixelCheckerboardLuma_WithoutBilinearBlur()
    {
        const int w = 64;
        const int h = 32;
        byte[] bgra = new byte[w * h * 4];

        // Tạo mẫu bàn cờ 1x1 pixel tuyệt đối: điểm chẵn đen (0,0,0), điểm lẻ trắng (255,255,255)
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte c = (((x + y) & 1) == 0) ? (byte)0 : (byte)255;
                int idx = ((y * w) + x) * 4;
                bgra[idx + 0] = c;
                bgra[idx + 1] = c;
                bgra[idx + 2] = c;
                bgra[idx + 3] = 255;
            }
        }

        byte[] nv12 = new byte[w * h * 3 / 2];
        BgraToNv12Converter.ConvertPreservingAspectRatio(
            srcBgra: bgra,
            srcWidth: w,
            srcHeight: h,
            srcRowPitch: w * 4,
            dstNv12: nv12,
            targetWidth: w,
            targetHeight: h,
            codedWidth: w,
            codedHeight: h,
            algorithm: VideoScalingAlgorithm.AutoAdaptive,
            sharpness: VideoSharpnessLevel.Off);

        // Khi src == dst, bộ lọc phải bypass spatial filter 100%, giữ đúng Y=16 (đen) và Y=235 (trắng) cho từng pixel 1x1!
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte expectedY = (((x + y) & 1) == 0) ? (byte)16 : (byte)235;
                Assert.Equal(expectedY, nv12[(y * w) + x]);
            }
        }
    }

    [Fact]
    public void Bt709StudioRange_PureWhiteAndPureBlack_HaveExactNeutralChroma128_AndStudioLumaBounds()
    {
        const int w = 32;
        const int h = 16;
        byte[] bgra = new byte[w * h * 4];

        // Nửa trên trắng tinh (255,255,255), nửa dưới đen tuyền (0,0,0)
        for (int y = 0; y < h; y++)
        {
            byte c = y < (h / 2) ? (byte)255 : (byte)0;
            for (int x = 0; x < w; x++)
            {
                int idx = ((y * w) + x) * 4;
                bgra[idx + 0] = c;
                bgra[idx + 1] = c;
                bgra[idx + 2] = c;
                bgra[idx + 3] = 255;
            }
        }

        byte[] nv12 = new byte[w * h * 3 / 2];
        BgraToNv12Converter.ConvertPreservingAspectRatio(
            bgra, w, h, w * 4, nv12, w, h, w, h,
            VideoScalingAlgorithm.BicubicCatmullRom,
            VideoSharpnessLevel.Off);

        for (int y = 0; y < h / 2; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Assert.Equal(235, nv12[(y * w) + x]);
            }
        }

        for (int y = h / 2; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Assert.Equal(16, nv12[(y * w) + x]);
            }
        }

        // Toàn bộ mặt phẳng UV phải trung tính tuyệt đối Cb=128, Cr=128 (không còn lỗi lệch trắng Cb=127 cũ!)
        int uvStart = w * h;
        for (int i = uvStart; i < nv12.Length; i++)
        {
            Assert.Equal(128, nv12[i]);
        }
    }

    [Theory]
    [InlineData(VideoScalingAlgorithm.BicubicCatmullRom)]
    [InlineData(VideoScalingAlgorithm.Lanczos2)]
    [InlineData(VideoScalingAlgorithm.AreaBox)]
    [InlineData(VideoScalingAlgorithm.BilinearFast)]
    public void DownscaleAlgorithms_SharpBlackOnWhiteTextEdge_NeverProduceRingingHaloOvershoot(VideoScalingAlgorithm algorithm)
    {
        const int srcW = 160;
        const int srcH = 96;
        const int dstW = 120;
        const int dstH = 72;

        byte[] bgra = new byte[srcW * srcH * 4];
        Array.Fill(bgra, (byte)255);

        // Vẽ các nét chữ dọc 1px và khối đen sắc cạnh trên nền trắng
        for (int y = 10; y < 86; y++)
        {
            for (int x = 20; x < 140; x++)
            {
                bool isBlack = (x == 31) || (x == 47) || (x >= 70 && x <= 95);
                if (!isBlack) continue;
                int idx = ((y * srcW) + x) * 4;
                bgra[idx + 0] = 0;
                bgra[idx + 1] = 0;
                bgra[idx + 2] = 0;
                bgra[idx + 3] = 255;
            }
        }

        byte[] nv12 = new byte[dstW * dstH * 3 / 2];
        BgraToNv12Converter.ConvertPreservingAspectRatio(
            bgra, srcW, srcH, srcW * 4,
            nv12, dstW, dstH, dstW, dstH,
            algorithm, VideoSharpnessLevel.Off);

        // Nền trắng tối đa là Y=235, nét đen tối thiểu là Y=16 -> nhờ local neighborhood clamping,
        // không được có bất kỳ pixel nào vọt quá 235 (viền sáng halo quanh chữ đen) hoặc tụt dưới 16!
        int yCount = dstW * dstH;
        bool sawPreservedThinLineEnergy = false;
        for (int i = 0; i < yCount; i++)
        {
            byte yVal = nv12[i];
            Assert.InRange(yVal, (byte)16, (byte)235);
            if (yVal < 180)
            {
                sawPreservedThinLineEnergy = true;
            }
        }
        Assert.True(sawPreservedThinLineEnergy);
    }

    [Fact]
    public void EdgeGuardedLumaSharpening_DoesNotAmplifySubtleFlatBackgroundNoise_AndRespectsStudioBounds()
    {
        const int w = 64;
        const int h = 64;
        byte[] bgra = new byte[w * h * 4];

        // Tạo nền xám có nhiễu nhỏ +/- 1 đơn vị để kiểm chứng ngưỡng chống nhiễu nền phẳng
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte gray = (byte)(128 + ((x + y) & 1));
                int idx = ((y * w) + x) * 4;
                bgra[idx + 0] = gray;
                bgra[idx + 1] = gray;
                bgra[idx + 2] = gray;
                bgra[idx + 3] = 255;
            }
        }

        byte[] nv12Off = new byte[w * h * 3 / 2];
        byte[] nv12High = new byte[w * h * 3 / 2];

        BgraToNv12Converter.ConvertPreservingAspectRatio(
            bgra, w, h, w * 4, nv12Off, w, h, w, h,
            VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.Off);
        BgraToNv12Converter.ConvertPreservingAspectRatio(
            bgra, w, h, w * 4, nv12High, w, h, w, h,
            VideoScalingAlgorithm.AutoAdaptive, VideoSharpnessLevel.High);

        // Ngưỡng |diff| <= 2 giữ nguyên 100% nền phẳng, không sinh hạt nhiễu trên background UI!
        Assert.Equal(nv12Off, nv12High);
    }

    [Fact]
    public void StreamResolutionPlanner_EliminatesSilent1920x1200Cap_AndAvoidsUselessPreUpscaling()
    {
        var nativeTabletOpt = new ResolutionOption("Native Tablet", 0, 0, ResolutionSelectionMode.NativeTablet);
        var originalOpt = new ResolutionOption("Original Source", 0, 0, ResolutionSelectionMode.OriginalSource);
        var autoFitOpt = new ResolutionOption("Auto Fit", 0, 0, ResolutionSelectionMode.AutoFit);
        var custom4kOpt = new ResolutionOption("3840x2160", 3840, 2160, ResolutionSelectionMode.Custom);

        // 1. Nguồn 2560x1600 @ 200% phát sang Tab S9 FE (2304x1440):
        // Trước v0.7.0 bị kẹp ngầm về 1920x1200 (2 lần scale); nay downscale đúng 1 lần về 2304x1440 (1:1 trên màn Tablet)!
        ResolvedStreamDimensions s9Native = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            nativeTabletOpt, sourceWidth: 2560, sourceHeight: 1600, tabletWidth: 2304, tabletHeight: 1440);
        Assert.Equal(2304, s9Native.Width);
        Assert.Equal(1440, s9Native.Height);

        ResolvedStreamDimensions s9AutoFit = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            autoFitOpt, sourceWidth: 2560, sourceHeight: 1600, tabletWidth: 2304, tabletHeight: 1440);
        Assert.Equal(2304, s9AutoFit.Width);
        Assert.Equal(1440, s9AutoFit.Height);

        // 2. Nguồn 2304x1440 phát sang Tab S9 FE (2304x1440): 0 lần resize (Pixel-Perfect 1:1)!
        ResolvedStreamDimensions exact1To1 = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            nativeTabletOpt, sourceWidth: 2304, sourceHeight: 1440, tabletWidth: 2304, tabletHeight: 1440);
        Assert.Equal(2304, exact1To1.Width);
        Assert.Equal(1440, exact1To1.Height);
        Assert.Null(exact1To1.FallbackOrNoteReason);

        // 3. Nguồn 1280x800 nhỏ hơn màn Tab S9 FE (2304x1440): KHÔNG upscale vô ích trước Encoder!
        ResolvedStreamDimensions smallerSrc = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            nativeTabletOpt, sourceWidth: 1280, sourceHeight: 800, tabletWidth: 2304, tabletHeight: 1440);
        Assert.Equal(1280, smallerSrc.Width);
        Assert.Equal(800, smallerSrc.Height);
        Assert.Contains("Không upscale trước Encoder", smallerSrc.FallbackOrNoteReason);

        // 4. Original Source giữ đúng 2560x1600 khi phần cứng hỗ trợ
        ResolvedStreamDimensions orig2560 = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            originalOpt, sourceWidth: 2560, sourceHeight: 1600, tabletWidth: 2304, tabletHeight: 1440, decoderMaxWidth: 3840, decoderMaxHeight: 2160);
        Assert.Equal(2560, orig2560.Width);
        Assert.Equal(1600, orig2560.Height);

        // 5. Fallback minh bạch khi vượt giới hạn Decoder
        ResolvedStreamDimensions decFallback = StreamResolutionPlanner.ResolveTargetStreamDimensions(
            custom4kOpt, sourceWidth: 3840, sourceHeight: 2160, tabletWidth: 1340, tabletHeight: 800, decoderMaxWidth: 1920, decoderMaxHeight: 1088);
        Assert.Equal(1920, decFallback.Width);
        Assert.Equal(1080, decFallback.Height);
        Assert.NotNull(decFallback.FallbackOrNoteReason);
    }

    [Theory]
    [InlineData(2560, 1600, 2304, 1440)]
    [InlineData(2304, 1440, 2304, 1440)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(1280, 800, 1280, 800)]
    [InlineData(1920, 1080, 2304, 1440)]
    public void CoordinateMapping_RemainsAccurateWithinOnePixel_AcrossAllNewStreamingResolutions(
        int sourceW, int sourceH, int streamW, int streamH)
    {
        // Mô phỏng Dummy Plug nằm dưới màn hình chính ở tọa độ (312, 1080)
        var geom = new DisplayInputGeometry(
            DisplayGeneration: 7,
            SourceId: "DISPLAY2",
            SourceName: "Dummy Plug",
            SourceKind: DisplaySourceKind.PhysicalMonitor,
            VirtualDesktopLeft: 312,
            VirtualDesktopTop: 1080,
            SourceWidth: sourceW,
            SourceHeight: sourceH,
            StreamWidth: streamW,
            StreamHeight: streamH,
            CodedWidth: (streamW + 15) & ~15,
            CodedHeight: (streamH + 15) & ~15,
            DpiScalePercent: 200,
            Orientation: DisplayOrientationKind.Landscape);

        // Chạm chính giữa vùng hiển thị thực tế của Android container (2304x1440)
        SurfaceContentRectF rect = CoordinateMapper.ComputeAndroidViewportContentRect(
            2304f, 1440f, streamW, streamH, sourceW, sourceH);

        float centerTouchX = rect.Left + (rect.Width * 0.5f);
        float centerTouchY = rect.Top + (rect.Height * 0.5f);

        bool okCenter = CoordinateMapper.TryNormalizeAndroidTouchPoint(
            centerTouchX, centerTouchY, 2304f, 1440f, streamW, streamH, sourceW, sourceH,
            clampOutsideToEdge: false, out int normX, out int normY);
        Assert.True(okCenter);

        bool mappedOkCenter = CoordinateMapper.TryMapNormalizedToDesktopPixel(geom, normX, normY, 0, out MappedDesktopPoint mappedCenter);
        Assert.True(mappedOkCenter);
        Assert.InRange(Math.Abs(mappedCenter.DesktopX - (312 + (sourceW / 2))), 0, 1);
        Assert.InRange(Math.Abs(mappedCenter.DesktopY - (1080 + (sourceH / 2))), 0, 1);

        // Chạm sát góc dưới phải
        bool okCorner = CoordinateMapper.TryNormalizeAndroidTouchPoint(
            rect.Right - 0.5f, rect.Bottom - 0.5f, 2304f, 1440f, streamW, streamH, sourceW, sourceH,
            clampOutsideToEdge: true, out int cornerNormX, out int cornerNormY);
        Assert.True(okCorner);

        bool mappedOkCorner = CoordinateMapper.TryMapNormalizedToDesktopPixel(geom, cornerNormX, cornerNormY, 0, out MappedDesktopPoint mappedCorner);
        Assert.True(mappedOkCorner);
        Assert.InRange(Math.Abs(mappedCorner.DesktopX - (312 + sourceW - 1)), 0, 1);
        Assert.InRange(Math.Abs(mappedCorner.DesktopY - (1080 + sourceH - 1)), 0, 1);
    }

    [Fact]
    public void SpsProfileLevelParser_IdentifiesHighProfileAndLevelAccurately()
    {
        // SPS NAL header (0x67) + profile_idc=100 (High) + constraint_flags=0x00 + level_idc=51 (L5.1)
        byte[] annexBSps = [0x00, 0x00, 0x00, 0x01, 0x67, 100, 0x00, 51, 0xAC, 0xD9];
        string summary = MediaFoundationH264VideoEncoder.ExtractH264ProfileLevelFromSps(annexBSps);
        Assert.Equal("High@L5.1", summary);
    }
}
