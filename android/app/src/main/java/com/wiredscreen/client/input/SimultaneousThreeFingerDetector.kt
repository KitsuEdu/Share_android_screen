package com.wiredscreen.client.input

import kotlin.math.hypot

/**
 * Bộ nhận diện thao tác chạm đồng thời 3 ngón tay để mở Menu điều khiển ẩn (Task 06A — `BUG-01`),
 * được tách độc lập khỏi `android.view.MotionEvent` để kiểm thử đơn vị (JUnit) 100% chính xác:
 *
 * Quy tắc chặt chẽ:
 * - Luồng 1 ngón và 2 ngón (pinch-zoom / scroll) đi qua tức thì với độ trễ = 0 ms (không giữ chậm sự kiện).
 * - Chỉ kích hoạt khi ngón thứ 3 chạm xuống trong cửa sổ đồng thời `<= simultaneousWindowMs` (mặc định 180 ms)
 *   kể từ thời điểm ngón đầu tiên chạm xuống, VÀ không có ngón nào trong 2 ngón đầu đã di chuyển vượt ngưỡng `maxPreMoveDistancePx`
 *   (nhờ đó vuốt nhanh 1 ngón hoặc đang pinch-zoom 2 ngón rồi vô tình chạm ngón thứ 3 sẽ KHÔNG kích hoạt nhầm menu!).
 * - Ngay khoảnh khắc nhận diện đúng 3 ngón đồng thời: trả về `TRIGGER_MENU_AND_CANCEL_CONTACTS` để hủy hợp lệ
 *   mọi điểm chạm đã kịp gửi trước đó (`TOUCH_CANCEL_ALL`) và chặn toàn bộ phần còn lại của cử chỉ 3 ngón cho tới khi nhấc hết tay lên.
 */
class SimultaneousThreeFingerDetector(
    private val maxPreMoveDistancePx: Float,
    private val simultaneousWindowMs: Long = 180L
) {
    enum class Decision {
        PASS_THROUGH,
        TRIGGER_MENU_AND_CANCEL_CONTACTS,
        CONSUME_SUPPRESSED_GESTURE
    }

    data class PointerCoord(val pointerId: Int, val x: Float, val y: Float)

    private var firstFingerDownTimeMs: Long = 0L
    private val initialPositions = HashMap<Int, Pair<Float, Float>>(4)
    private var preMoveExceeded: Boolean = false
    private var gestureSuppressedUntilAllUp: Boolean = false

    fun reset() {
        firstFingerDownTimeMs = 0L
        initialPositions.clear()
        preMoveExceeded = false
        gestureSuppressedUntilAllUp = false
    }

    fun onMotionSample(
        actionMasked: Int,
        actionPointerId: Int,
        pointerCount: Int,
        eventTimeMs: Long,
        pointers: List<PointerCoord>
    ): Decision {
        // MotionEvent constants: DOWN=0, UP=1, MOVE=2, CANCEL=3, POINTER_DOWN=5, POINTER_UP=6
        if (gestureSuppressedUntilAllUp) {
            if (actionMasked == 1 || actionMasked == 3) { // ACTION_UP or ACTION_CANCEL
                reset()
            }
            return Decision.CONSUME_SUPPRESSED_GESTURE
        }

        when (actionMasked) {
            0 -> { // ACTION_DOWN
                firstFingerDownTimeMs = eventTimeMs
                initialPositions.clear()
                preMoveExceeded = false
                pointers.firstOrNull()?.let { p ->
                    initialPositions[p.pointerId] = p.x to p.y
                }
                return Decision.PASS_THROUGH
            }

            5 -> { // ACTION_POINTER_DOWN
                pointers.firstOrNull { it.pointerId == actionPointerId }?.let { p ->
                    initialPositions[p.pointerId] = p.x to p.y
                }

                updatePreMoveExceeded(pointers)

                if (pointerCount == 3 && !preMoveExceeded) {
                    val elapsed = eventTimeMs - firstFingerDownTimeMs
                    if (elapsed in 0..simultaneousWindowMs) {
                        gestureSuppressedUntilAllUp = true
                        return Decision.TRIGGER_MENU_AND_CANCEL_CONTACTS
                    }
                }

                if (pointerCount > 3) {
                    preMoveExceeded = true
                }
                return Decision.PASS_THROUGH
            }

            2 -> { // ACTION_MOVE
                updatePreMoveExceeded(pointers)
                return Decision.PASS_THROUGH
            }

            6 -> { // ACTION_POINTER_UP
                // Một khi đã có ngón nhấc lên trước khi đủ 3 ngón thì không còn là chạm 3 ngón đồng thời
                preMoveExceeded = true
                initialPositions.remove(actionPointerId)
                return Decision.PASS_THROUGH
            }

            1, 3 -> { // ACTION_UP, ACTION_CANCEL
                reset()
                return Decision.PASS_THROUGH
            }
        }

        return Decision.PASS_THROUGH
    }

    private fun updatePreMoveExceeded(pointers: List<PointerCoord>) {
        if (preMoveExceeded) return
        for (p in pointers) {
            val start = initialPositions[p.pointerId] ?: continue
            val dist = hypot(p.x - start.first, p.y - start.second)
            if (dist > maxPreMoveDistancePx) {
                preMoveExceeded = true
                return
            }
        }
    }
}
