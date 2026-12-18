package com.wiredscreen.client.input

import android.view.MotionEvent
import com.wiredscreen.client.protocol.WireProtocol
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * Chuyển đổi sự kiện cảm ứng đa điểm (`MotionEvent`) và bút S Pen (`TOOL_TYPE_STYLUS` / `TOOL_TYPE_ERASER` + Hover)
 * sang khung nhị phân `TOUCH_FRAME` chuẩn của WiredScreen cho chế độ `DIRECT_TOUCH`:
 * - Quản lý danh sách `acceptedPointers`: nếu một ngón tay bắt đầu chạm (`ACTION_DOWN` / `ACTION_POINTER_DOWN`) ngoài vùng nội dung desktop
 *   (tức chạm vào dải viền đen letterbox/pillarbox), pointer đó bị từ chối ngay từ đầu và toàn bộ chuỗi `MOVE` / `UP` của riêng nó không gửi về Windows!
 * - Đối với các pointer đã bắt đầu hợp lệ bên trong vùng desktop: khi kéo sát hoặc trượt qua mép vùng hiển thị, tọa độ được kẹp mượt về `[0 .. 100_000]`
 *   để thao tác kéo cửa sổ tới rìa màn hình luôn liền mạch và không bao giờ bị mất sự kiện `Touch Up` / `Touch Cancel`.
 * - Hỗ trợ tối đa 10 ngón đồng thời (Pinch-to-Zoom, 2-finger pan, nhấn giữ mở context menu tự nhiên của Windows, S Pen pressure & hover).
 */
class GestureProcessor(
    private val sender: TouchInputSender,
    private val onStylusObserved: () -> Unit,
    private val onActiveContactCountChanged: (Int) -> Unit
) {
    private val acceptedPointers = LinkedHashSet<Int>()
    private var hoverActivePointerId: Int? = null
    private var displayGeneration: Long = 0L

    fun updateGeneration(generation: Long) {
        if (displayGeneration != generation) {
            cancelAllActiveContacts(sendNetworkCancel = true, reasonCode = 2)
            displayGeneration = generation
        }
    }

    fun cancelAllActiveContacts(sendNetworkCancel: Boolean, reasonCode: Byte = 1) {
        val hadActive = acceptedPointers.isNotEmpty() || hoverActivePointerId != null
        acceptedPointers.clear()
        hoverActivePointerId = null
        onActiveContactCountChanged(0)

        if (sendNetworkCancel && hadActive && displayGeneration > 0L) {
            sender.enqueueTouchCancelAll(displayGeneration, reasonCode)
        } else {
            sender.clearPendingMovesOnly()
        }
    }

    fun onTouchEvent(
        event: MotionEvent,
        viewWidth: Float,
        viewHeight: Float,
        streamWidth: Int,
        streamHeight: Int,
        sourceWidth: Int,
        sourceHeight: Int
    ): Boolean {
        val gen = displayGeneration
        if (gen <= 0L) return false

        val tsUs = System.nanoTime() / 1000L
        val minViewDim = min(viewWidth, viewHeight).coerceAtLeast(1f)

        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                if (event.actionMasked == MotionEvent.ACTION_DOWN) {
                    acceptedPointers.clear()
                    hoverActivePointerId = null
                }

                val idx = event.actionIndex
                val pid = event.getPointerId(idx)
                if (pid < 0 || pid >= 256 || acceptedPointers.size >= WireProtocol.MAX_TOUCH_CONTACTS) {
                    return true
                }

                val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                    touchX = event.getX(idx),
                    touchY = event.getY(idx),
                    viewWidth = viewWidth,
                    viewHeight = viewHeight,
                    streamWidth = streamWidth,
                    streamHeight = streamHeight,
                    sourceWidth = sourceWidth,
                    sourceHeight = sourceHeight,
                    clampOutsideToEdge = false // Từ chối nếu chạm bắt đầu trên dải black bar!
                ) ?: return true

                acceptedPointers.add(pid)
                onActiveContactCountChanged(acceptedPointers.size)

                val sample = buildContactSample(
                    event = event,
                    pointerIndex = idx,
                    pointerId = pid,
                    actionCode = TouchActionCode.DOWN,
                    norm = norm,
                    minViewDim = minViewDim,
                    isPrimary = acceptedPointers.firstOrNull() == pid
                )

                sender.enqueueTouchFrame(
                    displayGeneration = gen,
                    clientTimestampUs = tsUs,
                    contacts = listOf(sample),
                    isPureMoveOrHover = false
                )
                return true
            }

            MotionEvent.ACTION_MOVE -> {
                if (acceptedPointers.isEmpty()) return true

                val moveContacts = ArrayList<WireProtocol.BinaryTouchContact>(acceptedPointers.size)
                val primaryId = acceptedPointers.firstOrNull()

                for (i in 0 until event.pointerCount) {
                    val pid = event.getPointerId(i)
                    if (!acceptedPointers.contains(pid)) continue

                    val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                        touchX = event.getX(i),
                        touchY = event.getY(i),
                        viewWidth = viewWidth,
                        viewHeight = viewHeight,
                        streamWidth = streamWidth,
                        streamHeight = streamHeight,
                        sourceWidth = sourceWidth,
                        sourceHeight = sourceHeight,
                        clampOutsideToEdge = true
                    ) ?: continue

                    moveContacts.add(
                        buildContactSample(
                            event = event,
                            pointerIndex = i,
                            pointerId = pid,
                            actionCode = TouchActionCode.MOVE,
                            norm = norm,
                            minViewDim = minViewDim,
                            isPrimary = (pid == primaryId)
                        )
                    )
                }

                if (moveContacts.isNotEmpty()) {
                    sender.enqueueTouchFrame(
                        displayGeneration = gen,
                        clientTimestampUs = tsUs,
                        contacts = moveContacts,
                        isPureMoveOrHover = true
                    )
                }
                return true
            }

            MotionEvent.ACTION_POINTER_UP, MotionEvent.ACTION_UP -> {
                val idx = event.actionIndex
                val pid = event.getPointerId(idx)
                val wasAccepted = acceptedPointers.contains(pid)
                val primaryIdBeforeRemove = acceptedPointers.firstOrNull()

                if (wasAccepted) {
                    val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                        touchX = event.getX(idx),
                        touchY = event.getY(idx),
                        viewWidth = viewWidth,
                        viewHeight = viewHeight,
                        streamWidth = streamWidth,
                        streamHeight = streamHeight,
                        sourceWidth = sourceWidth,
                        sourceHeight = sourceHeight,
                        clampOutsideToEdge = true
                    ) ?: NormalizedTouchPoint(0, 0)

                    val upSample = buildContactSample(
                        event = event,
                        pointerIndex = idx,
                        pointerId = pid,
                        actionCode = TouchActionCode.UP,
                        norm = norm,
                        minViewDim = minViewDim,
                        isPrimary = (pid == primaryIdBeforeRemove)
                    )

                    acceptedPointers.remove(pid)
                    if (event.actionMasked == MotionEvent.ACTION_UP) {
                        acceptedPointers.clear()
                    }
                    onActiveContactCountChanged(acceptedPointers.size)

                    sender.enqueueTouchFrame(
                        displayGeneration = gen,
                        clientTimestampUs = tsUs,
                        contacts = listOf(upSample),
                        isPureMoveOrHover = false
                    )
                } else if (event.actionMasked == MotionEvent.ACTION_UP) {
                    acceptedPointers.clear()
                    onActiveContactCountChanged(0)
                }
                return true
            }

            MotionEvent.ACTION_CANCEL -> {
                cancelAllActiveContacts(sendNetworkCancel = true, reasonCode = 3)
                return true
            }
        }

        return false
    }

    fun onHoverEvent(
        event: MotionEvent,
        viewWidth: Float,
        viewHeight: Float,
        streamWidth: Int,
        streamHeight: Int,
        sourceWidth: Int,
        sourceHeight: Int
    ): Boolean {
        val gen = displayGeneration
        if (gen <= 0L || acceptedPointers.isNotEmpty()) return false
        if (event.pointerCount <= 0) return false

        val toolType = event.getToolType(0)
        if (toolType != MotionEvent.TOOL_TYPE_STYLUS && toolType != MotionEvent.TOOL_TYPE_ERASER) {
            return false
        }
        onStylusObserved()

        val pid = event.getPointerId(0).coerceIn(0, 255)
        val tsUs = System.nanoTime() / 1000L

        when (event.actionMasked) {
            MotionEvent.ACTION_HOVER_ENTER, MotionEvent.ACTION_HOVER_MOVE -> {
                val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                    touchX = event.getX(0),
                    touchY = event.getY(0),
                    viewWidth = viewWidth,
                    viewHeight = viewHeight,
                    streamWidth = streamWidth,
                    streamHeight = streamHeight,
                    sourceWidth = sourceWidth,
                    sourceHeight = sourceHeight,
                    clampOutsideToEdge = false
                )
                if (norm == null) {
                    if (hoverActivePointerId != null) {
                        hoverActivePointerId = null
                        sender.enqueueTouchCancelAll(gen, reasonCode = 4)
                    }
                    return true
                }

                hoverActivePointerId = pid
                val hoverSample = WireProtocol.BinaryTouchContact(
                    pointerId = pid,
                    actionCode = TouchActionCode.HOVER_MOVE,
                    toolCode = if (toolType == MotionEvent.TOOL_TYPE_ERASER) TouchToolCode.ERASER else TouchToolCode.STYLUS,
                    normX100k = norm.normX100k,
                    normY100k = norm.normY100k,
                    pressure1024 = 0,
                    radiusPermille10 = 40,
                    flags = 0
                )
                sender.enqueueTouchFrame(gen, tsUs, listOf(hoverSample), isPureMoveOrHover = true)
                return true
            }

            MotionEvent.ACTION_HOVER_EXIT -> {
                if (hoverActivePointerId != null) {
                    hoverActivePointerId = null
                    val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                        touchX = event.getX(0),
                        touchY = event.getY(0),
                        viewWidth = viewWidth,
                        viewHeight = viewHeight,
                        streamWidth = streamWidth,
                        streamHeight = streamHeight,
                        sourceWidth = sourceWidth,
                        sourceHeight = sourceHeight,
                        clampOutsideToEdge = true
                    ) ?: NormalizedTouchPoint(50_000, 50_000)

                    val exitSample = WireProtocol.BinaryTouchContact(
                        pointerId = pid,
                        actionCode = TouchActionCode.HOVER_EXIT,
                        toolCode = TouchToolCode.STYLUS,
                        normX100k = norm.normX100k,
                        normY100k = norm.normY100k,
                        pressure1024 = 0,
                        radiusPermille10 = 40,
                        flags = 0
                    )
                    sender.enqueueTouchFrame(gen, tsUs, listOf(exitSample), isPureMoveOrHover = false)
                }
                return true
            }
        }

        return false
    }

    private fun buildContactSample(
        event: MotionEvent,
        pointerIndex: Int,
        pointerId: Int,
        actionCode: Byte,
        norm: NormalizedTouchPoint,
        minViewDim: Float,
        isPrimary: Boolean
    ): WireProtocol.BinaryTouchContact {
        val toolCode = when (event.getToolType(pointerIndex)) {
            MotionEvent.TOOL_TYPE_STYLUS -> {
                onStylusObserved()
                TouchToolCode.STYLUS
            }
            MotionEvent.TOOL_TYPE_ERASER -> {
                onStylusObserved()
                TouchToolCode.ERASER
            }
            else -> TouchToolCode.FINGER
        }

        val rawPressure = event.getPressure(pointerIndex)
        val pressure1024 = if (rawPressure.isFinite() && rawPressure > 0f) {
            (rawPressure.coerceIn(0.05f, 1.0f) * 1024f).roundToInt().coerceIn(32, 1024)
        } else {
            512
        }

        val touchMajorPx = event.getTouchMajor(pointerIndex)
        val radiusPermille10 = if (touchMajorPx.isFinite() && touchMajorPx > 1f) {
            (((touchMajorPx * 0.5f) / minViewDim) * 10_000f).roundToInt().coerceIn(20, 1500)
        } else {
            80
        }

        val stylusButtonPressed = (event.buttonState and MotionEvent.BUTTON_STYLUS_PRIMARY) != 0
        var flags = 0
        if (isPrimary) flags = flags or 0x01
        if (stylusButtonPressed) flags = flags or 0x02

        return WireProtocol.BinaryTouchContact(
            pointerId = pointerId,
            actionCode = actionCode,
            toolCode = toolCode,
            normX100k = norm.normX100k,
            normY100k = norm.normY100k,
            pressure1024 = pressure1024,
            radiusPermille10 = radiusPermille10,
            flags = flags.toByte()
        )
    }
}
