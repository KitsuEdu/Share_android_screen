package com.wiredscreen.client.ui

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.View
import com.wiredscreen.client.protocol.CursorShapePacket
import com.wiredscreen.client.protocol.CursorStatePacket
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * Lớp phủ hiển thị con trỏ chuột Windows độc lập độ trễ cực thấp (Task 05A Phase 08).
 * - Vẽ trực tiếp trên Hardware-Accelerated Canvas của View mà KHÔNG kích hoạt Jetpack Compose Recomposition ở 165 Hz.
 * - Tự động ánh xạ chuẩn xác tọa độ chuẩn hóa [0..10000] từ màn hình nguồn Windows vào đúng vùng hiển thị thực
 *   (kể cả khi desktop 16:9 được letterbox bên trong khung stream 1340x800).
 * - Tỷ lệ kích thước con trỏ khớp đúng tỷ lệ thu phóng giữa màn hình nguồn PC và khung video trên tablet.
 * - Hỗ trợ đầy đủ pointer, I-beam, resize, ẩn khi con trỏ sang màn hình khác hoặc khi ngắt kết nối.
 */
class CursorOverlayView(context: Context) : View(context) {

    private data class CachedCursorBitmap(
        val bitmap: Bitmap,
        val widthPx: Int,
        val heightPx: Int,
        val hotspotX: Int,
        val hotspotY: Int
    )

    private val paint = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
    private val dstRect = RectF()
    private val shapeCache = ConcurrentHashMap<Long, CachedCursorBitmap>()

    @Volatile
    private var streamWidth: Int = 1920

    @Volatile
    private var streamHeight: Int = 1080

    @Volatile
    private var sourceWidth: Int = 1920

    @Volatile
    private var sourceHeight: Int = 1080

    @Volatile
    private var lastSequence: Long = -1L

    @Volatile
    private var cursorVisible: Boolean = false

    @Volatile
    private var activeShapeId: Long = 0L

    @Volatile
    private var normXPermille10: Int = 5000

    @Volatile
    private var normYPermille10: Int = 5000

    init {
        isClickable = false
        isFocusable = false
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
        setWillNotDraw(false)
    }

    fun updateGeometry(streamW: Int, streamH: Int, srcW: Int, srcH: Int) {
        streamWidth = streamW.coerceAtLeast(1)
        streamHeight = streamH.coerceAtLeast(1)
        sourceWidth = if (srcW > 0) srcW else streamWidth
        sourceHeight = if (srcH > 0) srcH else streamHeight
        postInvalidateOnAnimation()
    }

    fun applyCursorShape(packet: CursorShapePacket) {
        val bmp = Bitmap.createBitmap(
            packet.argbPixels,
            packet.width,
            packet.height,
            Bitmap.Config.ARGB_8888
        )

        if (shapeCache.size > 24) {
            shapeCache.clear()
        }

        shapeCache[packet.shapeId] = CachedCursorBitmap(
            bitmap = bmp,
            widthPx = packet.width,
            heightPx = packet.height,
            hotspotX = packet.hotspotX,
            hotspotY = packet.hotspotY
        )

        if (activeShapeId == packet.shapeId && cursorVisible) {
            postInvalidateOnAnimation()
        }
    }

    fun applyCursorState(packet: CursorStatePacket) {
        // Bỏ qua các gói cũ nếu số thứ tự nhỏ hơn (trừ gói đặc biệt reset/stop 0xFFFFFFFF hoặc phiên mới seq <= 2)
        if (packet.sequenceNumber != 0xFFFF_FFFFL && packet.sequenceNumber > 2L && packet.sequenceNumber < lastSequence) {
            return
        }
        lastSequence = if (packet.sequenceNumber == 0xFFFF_FFFFL) -1L else packet.sequenceNumber
        cursorVisible = packet.isVisible
        activeShapeId = packet.shapeId
        normXPermille10 = packet.normalizedXPermille10
        normYPermille10 = packet.normalizedYPermille10
        postInvalidateOnAnimation()
    }

    fun clearCursor() {
        lastSequence = -1L
        cursorVisible = false
        postInvalidateOnAnimation()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        if (!cursorVisible) return

        val vw = width.toFloat()
        val vh = height.toFloat()
        if (vw <= 1f || vh <= 1f) return

        val entry = shapeCache[activeShapeId] ?: return

        // Tính đúng vùng nội dung desktop thực tế bên trong khung stream (khớp 100% với Fit-Center/Letterbox của Windows Encoder)
        val stW = streamWidth.toFloat()
        val stH = streamHeight.toFloat()
        val srW = sourceWidth.toFloat()
        val srH = sourceHeight.toFloat()

        val encodeFitScale = min(stW / srW, stH / srH)
        val activeStreamW = ((srW * encodeFitScale).roundToInt() and 1.inv()).coerceIn(2, streamWidth)
        val activeStreamH = ((srH * encodeFitScale).roundToInt() and 1.inv()).coerceIn(2, streamHeight)
        val streamOffsetX = (((streamWidth - activeStreamW) / 2) and 1.inv()).toFloat()
        val streamOffsetY = (((streamHeight - activeStreamH) / 2) and 1.inv()).toFloat()

        // Quy đổi từ không gian stream sang không gian pixel của View đang đè khít lên SurfaceView
        val viewScaleX = vw / stW
        val viewScaleY = vh / stH

        val contentLeft = streamOffsetX * viewScaleX
        val contentTop = streamOffsetY * viewScaleY
        val contentWidth = activeStreamW * viewScaleX
        val contentHeight = activeStreamH * viewScaleY

        val fx = (normXPermille10.coerceIn(0, 10_000)) / 10_000f
        val fy = (normYPermille10.coerceIn(0, 10_000)) / 10_000f

        val cursorTipX = contentLeft + fx * contentWidth
        val cursorTipY = contentTop + fy * contentHeight

        // Tỷ lệ thu phóng con trỏ từ độ phân giải gốc màn hình Windows sang kích thước thực tế trên tablet
        val sourceToViewScale = (contentWidth / srW).coerceIn(0.45f, 3.0f)
        val drawW = (entry.widthPx * sourceToViewScale).coerceAtLeast(8f)
        val drawH = (entry.heightPx * sourceToViewScale).coerceAtLeast(8f)
        val hotOffsetX = entry.hotspotX * sourceToViewScale
        val hotOffsetY = entry.hotspotY * sourceToViewScale

        dstRect.set(
            cursorTipX - hotOffsetX,
            cursorTipY - hotOffsetY,
            cursorTipX - hotOffsetX + drawW,
            cursorTipY - hotOffsetY + drawH
        )

        canvas.drawBitmap(entry.bitmap, null, dstRect, paint)
    }
}
