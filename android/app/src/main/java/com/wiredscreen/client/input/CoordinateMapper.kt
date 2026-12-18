package com.wiredscreen.client.input

import com.wiredscreen.client.protocol.WireProtocol
import kotlin.math.min
import kotlin.math.roundToInt

data class ActiveContentRectF(
    val left: Float,
    val top: Float,
    val width: Float,
    val height: Float
) {
    val right: Float get() = left + width
    val bottom: Float get() = top + height
}

data class NormalizedTouchPoint(
    val normX100k: Int,
    val normY100k: Int
)

/**
 * Phép biến đổi ngược chính xác giữa tọa độ pixel trên `SurfaceView` / `View` của Android
 * và không gian chuẩn hóa `[0 .. 100_000]` của vùng nội dung desktop Windows hữu dụng:
 * - Khớp 100% phép làm tròn chẵn `& ~1` của `BgraToNv12Converter` và `CursorOverlayView` (kể cả khi `1920x1080`
 *   hoặc `1920x1200` được Fit-Center vào khung `1340x800` có dải viền đen letterbox/pillarbox bên trong luồng video!).
 * - Khi `clampOutsideToEdge = false` (`ACTION_DOWN` / `ACTION_POINTER_DOWN`): từ chối mọi điểm chạm bắt đầu trên viền đen.
 * - Khi `clampOutsideToEdge = true` (`ACTION_MOVE` / `ACTION_UP` của điểm chạm đã active): kẹp mượt về `[0 .. 100_000]`
 *   để kéo cửa sổ sát cạnh không bị đứt gãy hay mất `Touch Up`.
 */
object CoordinateMapper {

    const val SCALE: Int = WireProtocol.NORMALIZED_INPUT_SCALE // 100_000

    fun computeContentRectInSurfaceView(
        viewWidth: Float,
        viewHeight: Float,
        streamWidth: Int,
        streamHeight: Int,
        sourceWidth: Int,
        sourceHeight: Int
    ): ActiveContentRectF {
        val vw = viewWidth.coerceAtLeast(1f)
        val vh = viewHeight.coerceAtLeast(1f)
        val stW = streamWidth.coerceAtLeast(2)
        val stH = streamHeight.coerceAtLeast(2)
        val srW = if (sourceWidth > 0) sourceWidth else stW
        val srH = if (sourceHeight > 0) sourceHeight else stH

        var activeStreamW = stW
        var activeStreamH = stH
        var streamOffsetX = 0f
        var streamOffsetY = 0f

        if (srW != stW || srH != stH) {
            val encodeFitScale = min(stW.toFloat() / srW.toFloat(), stH.toFloat() / srH.toFloat())
            activeStreamW = ((srW * encodeFitScale).roundToInt() and 1.inv()).coerceIn(2, stW and 1.inv())
            activeStreamH = ((srH * encodeFitScale).roundToInt() and 1.inv()).coerceIn(2, stH and 1.inv())
            streamOffsetX = (((stW - activeStreamW) / 2) and 1.inv()).toFloat()
            streamOffsetY = (((stH - activeStreamH) / 2) and 1.inv()).toFloat()
        }

        val viewScaleX = vw / stW.toFloat()
        val viewScaleY = vh / stH.toFloat()

        return ActiveContentRectF(
            left = streamOffsetX * viewScaleX,
            top = streamOffsetY * viewScaleY,
            width = activeStreamW * viewScaleX,
            height = activeStreamH * viewScaleY
        )
    }

    fun normalizeSurfaceTouchPoint(
        touchX: Float,
        touchY: Float,
        viewWidth: Float,
        viewHeight: Float,
        streamWidth: Int,
        streamHeight: Int,
        sourceWidth: Int,
        sourceHeight: Int,
        clampOutsideToEdge: Boolean
    ): NormalizedTouchPoint? {
        if (!touchX.isFinite() || !touchY.isFinite()) return null

        val rect = computeContentRectInSurfaceView(
            viewWidth = viewWidth,
            viewHeight = viewHeight,
            streamWidth = streamWidth,
            streamHeight = streamHeight,
            sourceWidth = sourceWidth,
            sourceHeight = sourceHeight
        )
        if (rect.width <= 1f || rect.height <= 1f) return null

        val eps = 0.5f
        val inside = touchX >= (rect.left - eps) &&
            touchX <= (rect.right + eps) &&
            touchY >= (rect.top - eps) &&
            touchY <= (rect.bottom + eps)

        if (!inside && !clampOutsideToEdge) {
            return null
        }

        val u = ((touchX - rect.left).toDouble() / rect.width.toDouble())
        val v = ((touchY - rect.top).toDouble() / rect.height.toDouble())

        val nx = (u * SCALE).roundToInt().coerceIn(0, SCALE)
        val ny = (v * SCALE).roundToInt().coerceIn(0, SCALE)
        return NormalizedTouchPoint(nx, ny)
    }
}
