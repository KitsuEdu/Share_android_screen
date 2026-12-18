using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Input;

public readonly record struct ActiveVideoContentRect(
    int OffsetX,
    int OffsetY,
    int Width,
    int Height);

public readonly record struct SurfaceContentRectF(
    float Left,
    float Top,
    float Width,
    float Height)
{
    public float Right => Left + Width;
    public float Bottom => Top + Height;

    public bool Contains(float x, float y) =>
        Width > 0f &&
        Height > 0f &&
        x >= Left &&
        x <= Right &&
        y >= Top &&
        y <= Bottom;
}

public readonly record struct MappedDesktopPoint(
    int DesktopX,
    int DesktopY,
    int LocalSourceX,
    int LocalSourceY,
    int ContactRadiusPx);

/// <summary>
/// Phép biến đổi hình học chính xác giữa 3 không gian tọa độ của WiredScreen:
/// 1. <c>Android SurfaceView / Viewport Coordinates</c> (có thể chứa viền đen Letterbox/Pillarbox của màn hình tablet).
/// 2. <c>Video Encoded Frame Coordinates</c> (<c>StreamWidth x StreamHeight</c> bên trong <c>CodedWidth x CodedHeight</c>,
///    trong đó <c>BgraToNv12Converter</c> có thể đặt thêm viền đen Fit-Center chẵn pixel <c>(offsetX, offsetY, activeW, activeH)</c>).
/// 3. <c>Windows Per-Monitor Physical Virtual Desktop Coordinates</c> (<c>VirtualDesktopLeft .. +SourceWidth - 1</c>, hỗ trợ tọa độ âm cho màn hình bên trái/trên và mọi mức DPI 100%/125%/150%+).
///
/// Đảm bảo sai số làm tròn toán học trong vùng nội dung <= 1 pixel nguồn và chặn mọi thao tác bắt đầu ngoài vùng nội dung desktop.
/// </summary>
public static class CoordinateMapper
{
    public const int NormalizedScale = WireProtocolConstants.NormalizedInputScale; // 100_000

    /// <summary>
    /// Tính chính xác vùng desktop hữu dụng bên trong khung hình encode <c>streamWidth x streamHeight</c>,
    /// khớp 100% từng bit phép làm tròn chẵn <c>&amp; ~1</c> của <c>BgraToNv12Converter.ConvertPreservingAspectRatio</c>.
    /// </summary>
    public static ActiveVideoContentRect ComputeActiveStreamContentRect(
        int sourceWidth,
        int sourceHeight,
        int streamWidth,
        int streamHeight)
    {
        int srcW = Math.Max(2, sourceWidth);
        int srcH = Math.Max(2, sourceHeight);
        int stW = Math.Max(2, streamWidth);
        int stH = Math.Max(2, streamHeight);

        int activeW = stW;
        int activeH = stH;
        int offsetX = 0;
        int offsetY = 0;

        if (srcW != stW || srcH != stH)
        {
            double scaleX = (double)stW / srcW;
            double scaleY = (double)stH / srcH;
            double scale = Math.Min(scaleX, scaleY);

            activeW = Math.Clamp(((int)Math.Round(srcW * scale)) & ~1, 2, stW & ~1);
            activeH = Math.Clamp(((int)Math.Round(srcH * scale)) & ~1, 2, stH & ~1);
            offsetX = ((stW - activeW) / 2) & ~1;
            offsetY = ((stH - activeH) / 2) & ~1;
        }

        return new ActiveVideoContentRect(offsetX, offsetY, activeW, activeH);
    }

    /// <summary>
    /// Tính vùng nội dung desktop hữu dụng trên một khung chứa Android bất kỳ (<c>containerWidth x containerHeight</c>):
    /// xử lý đồng thời cả viền đen ngoài <c>SurfaceView</c> (nếu container lớn hơn tỷ lệ <c>streamWidth:streamHeight</c>)
    /// lẫn viền đen Fit-Center bên trong luồng video H.264 (ví dụ màn hình <c>1920x1080</c> phát trong khung <c>1340x800</c>).
    /// Lưu ý: phần padding macroblock (<c>CodedWidth - StreamWidth</c>, <c>CodedHeight - StreamHeight</c>) đã được <c>MediaCodec</c>
    /// crop sạch qua <c>crop-right / crop-bottom</c> trước khi đưa lên <c>SurfaceView</c>, nên <c>SurfaceView</c> hiển thị đúng <c>StreamWidth x StreamHeight</c>.
    /// </summary>
    public static SurfaceContentRectF ComputeAndroidViewportContentRect(
        float containerWidth,
        float containerHeight,
        int streamWidth,
        int streamHeight,
        int sourceWidth,
        int sourceHeight)
    {
        float cw = Math.Max(1f, containerWidth);
        float ch = Math.Max(1f, containerHeight);
        int stW = Math.Max(2, streamWidth);
        int stH = Math.Max(2, streamHeight);
        int srW = sourceWidth > 0 ? sourceWidth : stW;
        int srH = sourceHeight > 0 ? sourceHeight : stH;

        // Bước 1: Vùng SurfaceView (tỷ lệ stW : stH) nằm căn giữa bên trong container (cw x ch)
        float videoAspect = (float)stW / stH;
        float containerAspect = cw / ch;

        float surfaceW;
        float surfaceH;
        if (containerAspect > videoAspect)
        {
            surfaceH = ch;
            surfaceW = ch * videoAspect;
        }
        else
        {
            surfaceW = cw;
            surfaceH = cw / videoAspect;
        }

        float surfaceLeft = (cw - surfaceW) * 0.5f;
        float surfaceTop = (ch - surfaceH) * 0.5f;

        // Bước 2: Vùng desktop hữu dụng nằm bên trong khung stream (stW x stH)
        ActiveVideoContentRect activeInStream = ComputeActiveStreamContentRect(srW, srH, stW, stH);

        float scaleX = surfaceW / stW;
        float scaleY = surfaceH / stH;

        float contentLeft = surfaceLeft + (activeInStream.OffsetX * scaleX);
        float contentTop = surfaceTop + (activeInStream.OffsetY * scaleY);
        float contentWidth = activeInStream.Width * scaleX;
        float contentHeight = activeInStream.Height * scaleY;

        return new SurfaceContentRectF(contentLeft, contentTop, contentWidth, contentHeight);
    }

    /// <summary>
    /// Chuẩn hóa một điểm chạm trên Android (<c>touchX, touchY</c>) về thang nguyên <c>[0 .. 100_000]</c>.
    /// - Khi <paramref name="clampOutsideToEdge"/> = <c>false</c> (dùng cho <c>ACTION_DOWN / ACTION_POINTER_DOWN</c>):
    ///   trả về <c>false</c> nếu người dùng chạm vào dải viền đen (black bars / letterbox / pillarbox) để tuyệt đối không gửi thao tác sai về Windows.
    /// - Khi <paramref name="clampOutsideToEdge"/> = <c>true</c> (dùng cho <c>ACTION_MOVE / ACTION_UP</c> của contact đã bắt đầu hợp lệ):
    ///   giới hạn mượt về mép <c>[0 .. 100_000]</c> để thao tác kéo ra sát rìa màn hình không bị đứt gãy hoặc mất <c>Touch Up</c>.
    /// </summary>
    public static bool TryNormalizeAndroidTouchPoint(
        float touchX,
        float touchY,
        float containerWidth,
        float containerHeight,
        int streamWidth,
        int streamHeight,
        int sourceWidth,
        int sourceHeight,
        bool clampOutsideToEdge,
        out int normalizedXPermille100,
        out int normalizedYPermille100)
    {
        normalizedXPermille100 = 0;
        normalizedYPermille100 = 0;

        if (float.IsNaN(touchX) || float.IsNaN(touchY) || float.IsInfinity(touchX) || float.IsInfinity(touchY))
        {
            return false;
        }

        SurfaceContentRectF rect = ComputeAndroidViewportContentRect(
            containerWidth,
            containerHeight,
            streamWidth,
            streamHeight,
            sourceWidth,
            sourceHeight);

        if (rect.Width <= 1f || rect.Height <= 1f)
        {
            return false;
        }

        // Dung sai 0.5 px ở biên cho phép chạm đúng cạnh ngoài cùng của SurfaceView
        const float edgeEpsilon = 0.5f;
        bool inside =
            touchX >= (rect.Left - edgeEpsilon) &&
            touchX <= (rect.Right + edgeEpsilon) &&
            touchY >= (rect.Top - edgeEpsilon) &&
            touchY <= (rect.Bottom + edgeEpsilon);

        if (!inside && !clampOutsideToEdge)
        {
            return false;
        }

        double u = (touchX - rect.Left) / (double)rect.Width;
        double v = (touchY - rect.Top) / (double)rect.Height;

        normalizedXPermille100 = Math.Clamp((int)Math.Round(u * NormalizedScale), 0, NormalizedScale);
        normalizedYPermille100 = Math.Clamp((int)Math.Round(v * NormalizedScale), 0, NormalizedScale);
        return true;
    }

    /// <summary>
    /// Ánh xạ tọa độ chuẩn hóa <c>[0 .. 100_000]</c> sang tọa độ pixel vật lý thực tế của màn hình đích trong không gian
    /// Windows Virtual Desktop (<c>[VirtualDesktopLeft .. VirtualDesktopLeft + SourceWidth - 1]</c>).
    /// Đảm bảo khóa cứng trong phạm vi của đúng màn hình đang streaming — không bao giờ nhảy sang màn hình khác!
    /// </summary>
    public static bool TryMapNormalizedToDesktopPixel(
        DisplayInputGeometry geometry,
        int normalizedXPermille100,
        int normalizedYPermille100,
        ushort contactRadiusPermille10,
        out MappedDesktopPoint mapped)
    {
        mapped = default;

        if (geometry.SourceWidth <= 0 || geometry.SourceHeight <= 0)
        {
            return false;
        }

        int clampedNormX = Math.Clamp(normalizedXPermille100, 0, NormalizedScale);
        int clampedNormY = Math.Clamp(normalizedYPermille100, 0, NormalizedScale);

        int maxLocalX = Math.Max(0, geometry.SourceWidth - 1);
        int maxLocalY = Math.Max(0, geometry.SourceHeight - 1);

        int localX = Math.Clamp(
            (int)Math.Round((clampedNormX / (double)NormalizedScale) * maxLocalX),
            0,
            maxLocalX);
        int localY = Math.Clamp(
            (int)Math.Round((clampedNormY / (double)NormalizedScale) * maxLocalY),
            0,
            maxLocalY);

        int desktopX = geometry.VirtualDesktopLeft + localX;
        int desktopY = geometry.VirtualDesktopTop + localY;

        int minDim = Math.Min(geometry.SourceWidth, geometry.SourceHeight);
        int radiusPx = contactRadiusPermille10 > 0
            ? Math.Clamp((int)Math.Round((contactRadiusPermille10 / 10_000.0) * minDim), 2, 64)
            : Math.Clamp((int)Math.Round(4.0 * (Math.Max(100, geometry.DpiScalePercent) / 100.0)), 2, 24);

        mapped = new MappedDesktopPoint(
            DesktopX: desktopX,
            DesktopY: desktopY,
            LocalSourceX: localX,
            LocalSourceY: localY,
            ContactRadiusPx: radiusPx);
        return true;
    }

    /// <summary>
    /// Quy đổi độ dịch chuyển tương đối của chế độ Bàn di chuột (Trackpad) theo tỷ lệ DPI của màn hình đích
    /// và giữ lại phần dư sub-pixel để di chuyển con trỏ mượt ở tốc độ chậm mà không bị khựng bậc thang.
    /// </summary>
    public static (int PixelDeltaX, int PixelDeltaY) AccumulateTrackpadRelativeMotion(
        int deltaXSubpixel256,
        int deltaYSubpixel256,
        int targetMonitorDpiPercent,
        ref double remainderX,
        ref double remainderY)
    {
        double dpiFactor = Math.Clamp(targetMonitorDpiPercent / 100.0, 0.75, 3.0);
        double totalX = remainderX + ((deltaXSubpixel256 / 256.0) * dpiFactor);
        double totalY = remainderY + ((deltaYSubpixel256 / 256.0) * dpiFactor);

        int movePxX = (int)Math.Truncate(totalX);
        int movePxY = (int)Math.Truncate(totalY);

        remainderX = totalX - movePxX;
        remainderY = totalY - movePxY;

        return (movePxX, movePxY);
    }

    /// <summary>
    /// Kẹp một tọa độ chuột bất kỳ vào đúng biên hình chữ nhật của màn hình đang được phép điều khiển.
    /// </summary>
    public static (int ClampedX, int ClampedY) ClampToDisplayBounds(DisplayInputGeometry geometry, int candidateDesktopX, int candidateDesktopY)
    {
        int minX = geometry.VirtualDesktopLeft;
        int minY = geometry.VirtualDesktopTop;
        int maxX = geometry.VirtualDesktopLeft + Math.Max(1, geometry.SourceWidth) - 1;
        int maxY = geometry.VirtualDesktopTop + Math.Max(1, geometry.SourceHeight) - 1;

        return (
            Math.Clamp(candidateDesktopX, minX, maxX),
            Math.Clamp(candidateDesktopY, minY, maxY));
    }
}
