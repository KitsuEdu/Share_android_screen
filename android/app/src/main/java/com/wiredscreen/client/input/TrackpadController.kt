package com.wiredscreen.client.input

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.view.MotionEvent
import android.view.ViewConfiguration
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sqrt

/**
 * Bộ xử lý cử chỉ chế độ Bàn di chuột tương đối (Trackpad Mode — tương tự touchpad laptop hiện đại):
 * - Sử dụng `ViewConfiguration` & mật độ hiển thị `displayMetrics.density` của thiết bị Android (tuyệt đối không hardcode ngưỡng pixel vật lý,
 *   tương thích tự nhiên trên cả Galaxy Tab S9 FE `280 dpi` lẫn Galaxy Tab A9 `180-213 dpi`).
 * - Hỗ trợ đầy đủ:
 *   1. Di chuyển 1 ngón: Di chuyển con trỏ tương đối mượt (kèm gia tốc con trỏ tự nhiên tùy chọn & độ chính xác sub-pixel 1/256).
 *   2. Chạm nhẹ 1 ngón (`Tap`): Click trái (trì hoãn ngắn `doubleTapWindow` hoặc gửi mượt; hỗ trợ Double-Tap -> Double Click).
 *   3. Chạm nhẹ 2 ngón (`Two-Finger Tap`): Click chuột phải.
 *   4. Vuốt 2 ngón dọc / ngang: Cuộn dọc / cuộn ngang mượt (hỗ trợ Đảo chiều cuộn tự nhiên `Natural Scrolling` & chỉnh độ nhạy cuộn).
 *   5. Chạm đúp rồi giữ & kéo (`Double-Tap & Hold Drag`): Nhấn giữ chuột trái (`LEFT_DOWN`), kéo thả cửa sổ/file, và tự động nhả (`LEFT_UP`) khi nhấc tay hoặc hủy!
 */
class TrackpadController(
    context: Context,
    private val sender: TouchInputSender
) {
    private val density: Float = context.resources.displayMetrics.density.coerceAtLeast(1f)
    private val viewConfig = ViewConfiguration.get(context)
    private val touchSlopPx: Float = viewConfig.scaledTouchSlop.toFloat().coerceAtLeast(6f * density)
    private val doubleTapSlopPx: Float = viewConfig.scaledDoubleTapSlop.toFloat().coerceAtLeast(36f * density)
    private val tapTimeoutMs: Long = 210L
    private val doubleTapWindowMs: Long = 260L

    private val mainHandler = Handler(Looper.getMainLooper())
    private var pendingSingleClickRunnable: Runnable? = null

    private var settings = TrackpadSettings()
    private var displayGeneration: Long = 0L

    private var gestureActive = false
    private var maxPointerCountInGesture = 0
    private var gestureStartTimeMs = 0L
    private var startX0 = 0f
    private var startY0 = 0f
    private var prevX0 = 0f
    private var prevY0 = 0f
    private var prevCentroidX = 0f
    private var prevCentroidY = 0f
    private var prevEventTimeMs = 0L
    private var movedBeyondSlop = false
    private var isDraggingLeftButton = false

    private var awaitingSecondTap = false
    private var firstTapUpTimeMs = 0L
    private var firstTapX = 0f
    private var firstTapY = 0f

    fun updateSettings(newSettings: TrackpadSettings) {
        settings = newSettings
    }

    fun updateGeneration(generation: Long) {
        if (displayGeneration != generation) {
            cancelActiveGesture(sendButtonRelease = true)
            displayGeneration = generation
        }
    }

    fun cancelActiveGesture(sendButtonRelease: Boolean) {
        pendingSingleClickRunnable?.let { mainHandler.removeCallbacks(it) }
        pendingSingleClickRunnable = null
        awaitingSecondTap = false

        if (isDraggingLeftButton) {
            isDraggingLeftButton = false
            if (sendButtonRelease && displayGeneration > 0L) {
                sender.enqueueMouseButton(
                    displayGeneration = displayGeneration,
                    buttonCode = MouseButtonCode.LEFT,
                    actionCode = MouseButtonActionCode.UP,
                    clientTimestampUs = System.nanoTime() / 1000L
                )
            }
        }

        gestureActive = false
        maxPointerCountInGesture = 0
        movedBeyondSlop = false
    }

    fun onTouchEvent(event: MotionEvent): Boolean {
        val gen = displayGeneration
        if (gen <= 0L) return false

        val nowMs = event.eventTime
        val tsUs = System.nanoTime() / 1000L

        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                gestureActive = true
                maxPointerCountInGesture = 1
                gestureStartTimeMs = nowMs
                startX0 = event.x
                startY0 = event.y
                prevX0 = event.x
                prevY0 = event.y
                prevEventTimeMs = nowMs
                movedBeyondSlop = false

                // Kiểm tra xem đây có phải lần chạm thứ 2 trong cửa sổ Double-Tap không
                if (awaitingSecondTap &&
                    (nowMs - firstTapUpTimeMs) <= doubleTapWindowMs &&
                    hypot(event.x - firstTapX, event.y - firstTapY) <= doubleTapSlopPx
                ) {
                    // Hủy cú click đơn đang chờ để chuẩn bị cho Double-Click (nếu nhấc tay nhanh) hoặc Drag & Drop (nếu giữ & kéo!)
                    pendingSingleClickRunnable?.let { mainHandler.removeCallbacks(it) }
                    pendingSingleClickRunnable = null
                } else {
                    awaitingSecondTap = false
                }
                return true
            }

            MotionEvent.ACTION_POINTER_DOWN -> {
                if (!gestureActive) return false
                maxPointerCountInGesture = maxOf(maxPointerCountInGesture, event.pointerCount)
                awaitingSecondTap = false
                pendingSingleClickRunnable?.let { mainHandler.removeCallbacks(it) }
                pendingSingleClickRunnable = null

                if (isDraggingLeftButton) {
                    // Nếu đang kéo 1 ngón mà đặt thêm ngón thứ 2 -> kết thúc kéo an toàn
                    isDraggingLeftButton = false
                    sender.enqueueMouseButton(gen, MouseButtonCode.LEFT, MouseButtonActionCode.UP, tsUs)
                }

                val (cx, cy) = computeCentroid(event)
                prevCentroidX = cx
                prevCentroidY = cy
                prevEventTimeMs = nowMs
                return true
            }

            MotionEvent.ACTION_MOVE -> {
                if (!gestureActive) return false

                if (event.pointerCount == 1 && maxPointerCountInGesture == 1) {
                    val curX = event.x
                    val curY = event.y
                    val totalDist = hypot(curX - startX0, curY - startY0)

                    if (!movedBeyondSlop) {
                        if (totalDist < touchSlopPx) {
                            return true
                        }
                        movedBeyondSlop = true

                        // Nếu người dùng vừa chạm lần 2 và bắt đầu kéo đi -> kích hoạt ngay chế độ Drag & Drop (LEFT_DOWN)!
                        if (awaitingSecondTap && settings.tapToClick && !isDraggingLeftButton) {
                            awaitingSecondTap = false
                            isDraggingLeftButton = true
                            sender.enqueueMouseButton(gen, MouseButtonCode.LEFT, MouseButtonActionCode.DOWN, tsUs)
                        }

                        // Neo lại mốc prev để cú nhảy đầu tiên sau touchSlop không bị giật
                        prevX0 = curX
                        prevY0 = curY
                        prevEventTimeMs = nowMs
                        return true
                    }

                    val rawDxDp = (curX - prevX0) / density
                    val rawDyDp = (curY - prevY0) / density
                    val dtMs = (nowMs - prevEventTimeMs).coerceIn(2L, 50L).toFloat()

                    prevX0 = curX
                    prevY0 = curY
                    prevEventTimeMs = nowMs

                    // Quy đổi dp trên tablet sang logical pixel PC với đường cong gia tốc tự nhiên giống touchpad laptop
                    val speedDpPerMs = hypot(rawDxDp, rawDyDp) / dtMs
                    val accelGain = if (settings.pointerAcceleration) {
                        (0.95f + min(1.85f, sqrt(speedDpPerMs) * 1.15f))
                    } else {
                        1.35f
                    }

                    val baseScale = 1.45f * settings.mouseSensitivity * accelGain
                    val dx256 = (rawDxDp * baseScale * 256f).roundToInt()
                    val dy256 = (rawDyDp * baseScale * 256f).roundToInt()

                    sender.enqueueMouseMove(gen, dx256, dy256, tsUs)
                } else if (event.pointerCount >= 2) {
                    maxPointerCountInGesture = maxOf(maxPointerCountInGesture, event.pointerCount)
                    val (cx, cy) = computeCentroid(event)
                    val dxPx = cx - prevCentroidX
                    val dyPx = cy - prevCentroidY

                    if (!movedBeyondSlop) {
                        if (hypot(dxPx, dyPx) < touchSlopPx * 0.75f) {
                            return true
                        }
                        movedBeyondSlop = true
                        prevCentroidX = cx
                        prevCentroidY = cy
                        return true
                    }

                    prevCentroidX = cx
                    prevCentroidY = cy

                    // Trong Windows: WHEEL_DELTA > 0 là cuộn LÊN, HWHEEL > 0 là cuộn SANG PHẢI.
                    // Chế độ Natural Scrolling (giống vuốt trang trên tablet/trackpad hiện đại): kéo 2 ngón LÊN (dy < 0) -> trang cuộn XUỐNG (wheelY < 0).
                    // Chế độ Classic Wheel: kéo 2 ngón LÊN (dy < 0) -> con lăn cuộn LÊN (wheelY > 0).
                    val dirSign = if (settings.naturalScrolling) 1f else -1f
                    val dpX = dxPx / density
                    val dpY = dyPx / density
                    val wheelGain = 3.2f * settings.scrollSensitivity

                    val wheelY = (dpY * dirSign * wheelGain).roundToInt()
                    val wheelX = (-dpX * dirSign * wheelGain).roundToInt()

                    // Ưu tiên trục cuộn chính nếu chênh lệch rõ ràng để không lắc trang ngang ngoài ý muốn khi đọc web
                    if (abs(wheelY) >= abs(wheelX) * 1.4f) {
                        sender.enqueueMouseScroll(gen, 0, wheelY, tsUs)
                    } else if (abs(wheelX) >= abs(wheelY) * 1.4f) {
                        sender.enqueueMouseScroll(gen, wheelX, 0, tsUs)
                    } else {
                        sender.enqueueMouseScroll(gen, wheelX, wheelY, tsUs)
                    }
                }
                return true
            }

            MotionEvent.ACTION_POINTER_UP -> {
                if (event.pointerCount >= 3) {
                    val (cx, cy) = computeCentroidExcluding(event, event.actionIndex)
                    prevCentroidX = cx
                    prevCentroidY = cy
                }
                return true
            }

            MotionEvent.ACTION_UP -> {
                if (!gestureActive) return false
                val durationMs = nowMs - gestureStartTimeMs

                if (isDraggingLeftButton) {
                    isDraggingLeftButton = false
                    sender.enqueueMouseButton(gen, MouseButtonCode.LEFT, MouseButtonActionCode.UP, tsUs)
                } else if (settings.tapToClick && !movedBeyondSlop && durationMs <= tapTimeoutMs) {
                    if (maxPointerCountInGesture == 1) {
                        if (awaitingSecondTap) {
                            // Hoàn tất chạm đúp (Double-Tap -> Double Click)!
                            awaitingSecondTap = false
                            sender.enqueueMouseButton(gen, MouseButtonCode.LEFT, MouseButtonActionCode.DOUBLE_CLICK, tsUs)
                        } else {
                            // Lần chạm đơn đầu tiên: hẹn cửa sổ ngắn để phân biệt với chạm đúp hoặc Double-Tap-Drag
                            awaitingSecondTap = true
                            firstTapUpTimeMs = nowMs
                            firstTapX = event.x
                            firstTapY = event.y

                            val capturedGen = gen
                            val clickJob = Runnable {
                                if (awaitingSecondTap && displayGeneration == capturedGen) {
                                    awaitingSecondTap = false
                                    sender.enqueueMouseButton(
                                        displayGeneration = capturedGen,
                                        buttonCode = MouseButtonCode.LEFT,
                                        actionCode = MouseButtonActionCode.CLICK,
                                        clientTimestampUs = System.nanoTime() / 1000L
                                    )
                                }
                            }
                            pendingSingleClickRunnable = clickJob
                            mainHandler.postDelayed(clickJob, 155L)
                        }
                    } else if (maxPointerCountInGesture == 2) {
                        // Chạm 2 ngón -> Click chuột phải!
                        awaitingSecondTap = false
                        sender.enqueueMouseButton(gen, MouseButtonCode.RIGHT, MouseButtonActionCode.CLICK, tsUs)
                    }
                } else {
                    awaitingSecondTap = false
                }

                gestureActive = false
                maxPointerCountInGesture = 0
                movedBeyondSlop = false
                return true
            }

            MotionEvent.ACTION_CANCEL -> {
                cancelActiveGesture(sendButtonRelease = true)
                return true
            }
        }

        return false
    }

    private fun computeCentroid(event: MotionEvent): Pair<Float, Float> {
        val count = event.pointerCount.coerceAtLeast(1)
        var sx = 0f
        var sy = 0f
        for (i in 0 until count) {
            sx += event.getX(i)
            sy += event.getY(i)
        }
        return Pair(sx / count, sy / count)
    }

    private fun computeCentroidExcluding(event: MotionEvent, excludedIndex: Int): Pair<Float, Float> {
        var sx = 0f
        var sy = 0f
        var used = 0
        for (i in 0 until event.pointerCount) {
            if (i == excludedIndex) continue
            sx += event.getX(i)
            sy += event.getY(i)
            used++
        }
        val denom = used.coerceAtLeast(1)
        return Pair(sx / denom, sy / denom)
    }
}
