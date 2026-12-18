package com.wiredscreen.client.input

import android.view.MotionEvent
import com.wiredscreen.client.protocol.WireProtocol
import kotlin.math.abs
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * Chuyển đổi sự kiện cảm ứng đa điểm (`MotionEvent`) và bút S Pen (`TOOL_TYPE_STYLUS` / `TOOL_TYPE_ERASER` + Hover)
 * sang khung nhị phân `TOUCH_FRAME` chuẩn của WiredScreen cho chế độ `DIRECT_TOUCH` (Task 06A — `v0.6.1`):
 *
 * - Bảo toàn mẫu quỹ đạo lịch sử (`MotionEvent.historySize`) khi vuốt nhanh trên màn hình tần số quét cao (90–120 Hz):
 *   Android gom nhiều mẫu cảm ứng vào một `ACTION_MOVE` duy nhất theo VSync. Nếu chỉ lấy mẫu cuối cùng, một cú vuốt nhanh trên TikTok
 *   sẽ nhảy cóc qua ngưỡng khởi động pan của trình duyệt! `GestureProcessor` trích xuất thêm các điểm lịch sử khi độ dịch chuyển đủ lớn
 *   (`>= 180` đơn vị chuẩn hóa ~ `2–3 px`), đồng thời lọc nhiễu rung vi mô (`< 25` đơn vị chuẩn hóa ~ `< 0.3 px`).
 * - Duy trì nghiêm ngặt chu kỳ `acceptedPointers`: không bao giờ gửi `MOVE` trước `DOWN` hoặc sau `UP`, không bao giờ bỏ sót `UP`/`CANCEL`.
 */
class GestureProcessor(
    private val sender: TouchInputSender,
    private val onStylusObserved: () -> Unit,
    private val onActiveContactCountChanged: (Int) -> Unit
) {
    private val acceptedPointers = LinkedHashSet<Int>()
    private val lastEmittedNormPos = HashMap<Int, NormalizedTouchPoint>(10)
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
        lastEmittedNormPos.clear()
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

        val baseTsUs = System.nanoTime() / 1000L
        val minViewDim = min(viewWidth, viewHeight).coerceAtLeast(1f)

        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                if (event.actionMasked == MotionEvent.ACTION_DOWN) {
                    acceptedPointers.clear()
                    lastEmittedNormPos.clear()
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
                lastEmittedNormPos[pid] = norm
                onActiveContactCountChanged(acceptedPointers.size)

                val sample = buildContactSample(
                    event = event,
                    pointerIndex = idx,
                    pointerId = pid,
                    actionCode = TouchActionCode.DOWN,
                    norm = norm,
                    rawPressure = event.getPressure(idx),
                    touchMajorPx = event.getTouchMajor(idx),
                    minViewDim = minViewDim,
                    isPrimary = acceptedPointers.firstOrNull() == pid
                )

                sender.enqueueTouchFrame(
                    displayGeneration = gen,
                    clientTimestampUs = baseTsUs,
                    contacts = listOf(sample),
                    isPureMoveOrHover = false
                )
                return true
            }

            MotionEvent.ACTION_MOVE -> {
                if (acceptedPointers.isEmpty()) return true
                val primaryId = acceptedPointers.firstOrNull()
                val historyCount = event.historySize
                val currentEventTimeMs = event.eventTime

                // 1) Trích xuất các mẫu lịch sử (historical samples) khi có bước vuốt nhanh để bảo toàn quỹ đạo mượt cho Direct Manipulation / TikTok
                if (historyCount > 0) {
                    for (h in 0 until historyCount) {
                        var maxDeltaNorm = 0
                        val histContacts = ArrayList<WireProtocol.BinaryTouchContact>(acceptedPointers.size)

                        for (i in 0 until event.pointerCount) {
                            val pid = event.getPointerId(i)
                            if (!acceptedPointers.contains(pid)) continue

                            val norm = CoordinateMapper.normalizeSurfaceTouchPoint(
                                touchX = event.getHistoricalX(i, h),
                                touchY = event.getHistoricalY(i, h),
                                viewWidth = viewWidth,
                                viewHeight = viewHeight,
                                streamWidth = streamWidth,
                                streamHeight = streamHeight,
                                sourceWidth = sourceWidth,
                                sourceHeight = sourceHeight,
                                clampOutsideToEdge = true
                            ) ?: continue

                            val prev = lastEmittedNormPos[pid]
                            if (prev != null) {
                                val dx = abs(norm.normX100k - prev.normX100k)
                                val dy = abs(norm.normY100k - prev.normY100k)
                                val d = maxOf(dx, dy)
                                if (d > maxDeltaNorm) maxDeltaNorm = d
                            } else {
                                maxDeltaNorm = 1000
                            }

                            histContacts.add(
                                buildContactSample(
                                    event = event,
                                    pointerIndex = i,
                                    pointerId = pid,
                                    actionCode = TouchActionCode.MOVE,
                                    norm = norm,
                                    rawPressure = event.getHistoricalPressure(i, h),
                                    touchMajorPx = event.getHistoricalTouchMajor(i, h),
                                    minViewDim = minViewDim,
                                    isPrimary = (pid == primaryId)
                                )
                            )
                        }

                        // Phát mẫu lịch sử khi dịch chuyển >= 180/100_000 (~3.4px trên màn 1920)
                        if (histContacts.isNotEmpty() && maxDeltaNorm >= 180) {
                            for (c in histContacts) {
                                lastEmittedNormPos[c.pointerId] = NormalizedTouchPoint(c.normX100k, c.normY100k)
                            }
                            val histOffsetUs = ((event.getHistoricalEventTime(h) - currentEventTimeMs) * 1000L).coerceAtMost(0L)
                            sender.enqueueTouchFrame(
                                displayGeneration = gen,
                                clientTimestampUs = (baseTsUs + histOffsetUs).coerceAtLeast(1L),
                                contacts = histContacts,
                                isPureMoveOrHover = true
                            )
                        }
                    }
                }

                // 2) Phát mẫu hiện tại (bỏ qua nếu hoàn toàn đứng yên < 15/100_000 để tránh spam gói MOVE thừa khi giữ yên ngón tay)
                var currentMaxDelta = 0
                val moveContacts = ArrayList<WireProtocol.BinaryTouchContact>(acceptedPointers.size)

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

                    val prev = lastEmittedNormPos[pid]
                    if (prev != null) {
                        val d = maxOf(abs(norm.normX100k - prev.normX100k), abs(norm.normY100k - prev.normY100k))
                        if (d > currentMaxDelta) currentMaxDelta = d
                    } else {
                        currentMaxDelta = 1000
                    }

                    moveContacts.add(
                        buildContactSample(
                            event = event,
                            pointerIndex = i,
                            pointerId = pid,
                            actionCode = TouchActionCode.MOVE,
                            norm = norm,
                            rawPressure = event.getPressure(i),
                            touchMajorPx = event.getTouchMajor(i),
                            minViewDim = minViewDim,
                            isPrimary = (pid == primaryId)
                        )
                    )
                }

                if (moveContacts.isNotEmpty() && currentMaxDelta >= 15) {
                    for (c in moveContacts) {
                        lastEmittedNormPos[c.pointerId] = NormalizedTouchPoint(c.normX100k, c.normY100k)
                    }
                    sender.enqueueTouchFrame(
                        displayGeneration = gen,
                        clientTimestampUs = baseTsUs,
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
                    ) ?: lastEmittedNormPos[pid] ?: NormalizedTouchPoint(0, 0)

                    val upSample = buildContactSample(
                        event = event,
                        pointerIndex = idx,
                        pointerId = pid,
                        actionCode = TouchActionCode.UP,
                        norm = norm,
                        rawPressure = event.getPressure(idx),
                        touchMajorPx = event.getTouchMajor(idx),
                        minViewDim = minViewDim,
                        isPrimary = (pid == primaryIdBeforeRemove)
                    )

                    acceptedPointers.remove(pid)
                    lastEmittedNormPos.remove(pid)
                    if (event.actionMasked == MotionEvent.ACTION_UP) {
                        acceptedPointers.clear()
                        lastEmittedNormPos.clear()
                    }
                    onActiveContactCountChanged(acceptedPointers.size)

                    sender.enqueueTouchFrame(
                        displayGeneration = gen,
                        clientTimestampUs = baseTsUs,
                        contacts = listOf(upSample),
                        isPureMoveOrHover = false
                    )
                } else if (event.actionMasked == MotionEvent.ACTION_UP) {
                    acceptedPointers.clear()
                    lastEmittedNormPos.clear()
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
        rawPressure: Float,
        touchMajorPx: Float,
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

        val pressure1024 = if (rawPressure.isFinite() && rawPressure > 0f) {
            (rawPressure.coerceIn(0.05f, 1.0f) * 1024f).roundToInt().coerceIn(32, 1024)
        } else {
            512
        }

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
