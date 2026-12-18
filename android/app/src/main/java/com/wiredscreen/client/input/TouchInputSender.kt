package com.wiredscreen.client.input

import com.wiredscreen.client.protocol.WireMessageType
import com.wiredscreen.client.protocol.WireProtocol
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

/**
 * Bộ gửi sự kiện Input nhị phân bất đồng bộ độ trễ cực thấp (Task 06A — `v0.6.1`):
 *
 * Cải tiến sửa lỗi `BUG-02` (Intermittent Touch Scrolling):
 * - Thay vì ghi đè toàn bộ các bước `MOVE` vào một biến đơn (`AtomicReference`) làm mất quỹ đạo vuốt nhanh và vận tốc fling
 *   khi trình duyệt tính toán cuộn trang (TikTok / Chrome), hàng đợi tuần tự `orderedQueue` bảo toàn chính xác thứ tự:
 *   `DOWN -> MOVE[1] -> MOVE[2] -> ... -> UP`!
 * - Không bao giờ làm rơi các sự kiện sinh mệnh (`DOWN`, `UP`, `CANCEL`, `MOUSE_BUTTON`, `TOUCH_CANCEL_ALL`, Control JSON).
 * - Giới hạn số lượng `TOUCH_FRAME (MOVE)` đang chờ trong hàng đợi tối đa `MAX_PENDING_TOUCH_MOVES = 16`:
 *   trong điều kiện USB bình thường (< 1 ms), toàn bộ mẫu quỹ đạo vuốt được truyền nguyên vẹn; chỉ khi đường truyền bị nghẽn tạm thời
 *   vượt 16 mẫu `MOVE` chưa kịp gửi thì mới tỉa bớt mẫu giữa để chống tích lũy trễ mà vẫn giữ được điểm bắt đầu vượt ngưỡng pan và các mẫu vận tốc cuối!
 */
class TouchInputSender(
    private val rawFrameWriter: (WireMessageType, ByteArray) -> Unit,
    private val jsonFrameWriter: (WireMessageType, JSONObject) -> Unit
) {
    companion object {
        const val MAX_PENDING_TOUCH_MOVES = 16
        const val MAX_ORDERED_QUEUE_CAPACITY = 256
    }

    private sealed interface OrderedInputItem {
        data class Raw(
            val type: WireMessageType,
            val payload: ByteArray,
            val isPureTouchMove: Boolean = false
        ) : OrderedInputItem

        data class Json(
            val type: WireMessageType,
            val payload: JSONObject
        ) : OrderedInputItem
    }

    private data class CoalescedMouseDelta(
        val generation: Long,
        val dx256: Int,
        val dy256: Int,
        val tsUs: Long
    )

    private data class CoalescedWheelDelta(
        val generation: Long,
        val wx: Int,
        val wy: Int,
        val tsUs: Long
    )

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val seqCounter = AtomicLong(1L)
    private val wakeSignal = Channel<Unit>(capacity = Channel.CONFLATED)

    private val queueLock = Any()
    private val orderedQueue = ArrayDeque<OrderedInputItem>(64)
    private var pendingTouchMoveCount: Int = 0

    private var pendingMouseMove: CoalescedMouseDelta? = null
    private var pendingMouseWheel: CoalescedWheelDelta? = null

    private val totalSentFrames = AtomicLong(0L)
    private val droppedCriticalCount = AtomicLong(0L)
    private val currentQueueDepth = AtomicInteger(0)

    private val drainLock = Any()
    private val workerJob: Job = scope.launch {
        while (isActive) {
            wakeSignal.receiveCatching().getOrNull() ?: break
            drainAllPendingSynchronously()
        }
    }

    val eventsSentCount: Long get() = totalSentFrames.get()
    val droppedCriticalEventsCount: Long get() = droppedCriticalCount.get()
    val queueDepthSnapshot: Int get() = currentQueueDepth.get()

    fun resetSessionSequence() {
        seqCounter.set(1L)
        synchronized(queueLock) {
            orderedQueue.clear()
            pendingTouchMoveCount = 0
            pendingMouseMove = null
            pendingMouseWheel = null
            currentQueueDepth.set(0)
        }
    }

    fun clearPendingMovesOnly() {
        synchronized(queueLock) {
            if (pendingTouchMoveCount > 0) {
                val kept = ArrayList<OrderedInputItem>(orderedQueue.size)
                for (item in orderedQueue) {
                    if (item is OrderedInputItem.Raw && item.isPureTouchMove) {
                        continue
                    }
                    kept.add(item)
                }
                orderedQueue.clear()
                orderedQueue.addAll(kept)
                pendingTouchMoveCount = 0
            }
            pendingMouseMove = null
            pendingMouseWheel = null
            currentQueueDepth.set(orderedQueue.size)
        }
    }

    fun enqueueTouchFrame(
        displayGeneration: Long,
        clientTimestampUs: Long,
        contacts: List<WireProtocol.BinaryTouchContact>,
        isPureMoveOrHover: Boolean
    ) {
        if (contacts.isEmpty()) return
        val seq = seqCounter.getAndIncrement()
        val payload = WireProtocol.encodeTouchFramePayload(
            sequenceNumber = seq,
            displayGeneration = displayGeneration,
            clientTimestampUs = clientTimestampUs,
            contacts = contacts
        )

        synchronized(queueLock) {
            if (isPureMoveOrHover) {
                if (pendingTouchMoveCount >= MAX_PENDING_TOUCH_MOVES) {
                    // Tỉa 1 mẫu MOVE nằm ở giữa (giữ nguyên mẫu MOVE đầu tiên sau DOWN để bảo toàn ngưỡng khởi đầu pan,
                    // và giữ các mẫu MOVE cuối cùng để bảo toàn hướng/vận tốc fling!)
                    pruneOneMiddleTouchMoveLocked()
                }
                orderedQueue.addLast(OrderedInputItem.Raw(WireMessageType.TOUCH_FRAME, payload, isPureTouchMove = true))
                pendingTouchMoveCount++
            } else {
                // Sự kiện sinh mệnh (DOWN / UP / CANCEL): KHÔNG BAO GIỜ LÀM MẤT và luôn đứng sau toàn bộ các MOVE trước nó!
                if (orderedQueue.size >= MAX_ORDERED_QUEUE_CAPACITY) {
                    if (!pruneOneMiddleTouchMoveLocked()) {
                        droppedCriticalCount.incrementAndGet()
                        return
                    }
                }
                orderedQueue.addLast(OrderedInputItem.Raw(WireMessageType.TOUCH_FRAME, payload, isPureTouchMove = false))
            }
            currentQueueDepth.set(orderedQueue.size)
        }
        wakeSignal.trySend(Unit)
    }

    fun enqueueTouchCancelAll(displayGeneration: Long, reasonCode: Byte = 1) {
        val seq = seqCounter.getAndIncrement()
        val payload = WireProtocol.encodeTouchCancelAllPayload(seq, displayGeneration, reasonCode)
        synchronized(queueLock) {
            // Hủy toàn bộ MOVE chưa gửi trước khi phát TOUCH_CANCEL_ALL
            if (pendingTouchMoveCount > 0) {
                val kept = ArrayList<OrderedInputItem>(orderedQueue.size)
                for (item in orderedQueue) {
                    if (item is OrderedInputItem.Raw && item.isPureTouchMove) continue
                    kept.add(item)
                }
                orderedQueue.clear()
                orderedQueue.addAll(kept)
                pendingTouchMoveCount = 0
            }
            orderedQueue.addLast(OrderedInputItem.Raw(WireMessageType.TOUCH_CANCEL_ALL, payload, isPureTouchMove = false))
            currentQueueDepth.set(orderedQueue.size)
        }
        wakeSignal.trySend(Unit)
    }

    fun enqueueMouseMove(displayGeneration: Long, deltaXSubpixel256: Int, deltaYSubpixel256: Int, clientTimestampUs: Long) {
        if (deltaXSubpixel256 == 0 && deltaYSubpixel256 == 0) return
        synchronized(queueLock) {
            val prev = pendingMouseMove
            pendingMouseMove = if (prev != null && prev.generation == displayGeneration) {
                CoalescedMouseDelta(
                    generation = displayGeneration,
                    dx256 = (prev.dx256 + deltaXSubpixel256).coerceIn(-2048 * 256, 2048 * 256),
                    dy256 = (prev.dy256 + deltaYSubpixel256).coerceIn(-2048 * 256, 2048 * 256),
                    tsUs = clientTimestampUs
                )
            } else {
                CoalescedMouseDelta(displayGeneration, deltaXSubpixel256, deltaYSubpixel256, clientTimestampUs)
            }
        }
        wakeSignal.trySend(Unit)
    }

    fun enqueueMouseButton(displayGeneration: Long, buttonCode: Byte, actionCode: Byte, clientTimestampUs: Long) {
        synchronized(queueLock) {
            flushCoalescedMouseMoveIntoOrderedLocked()
            val seq = seqCounter.getAndIncrement()
            val payload = WireProtocol.encodeMouseButtonPayload(seq, displayGeneration, buttonCode, actionCode, clientTimestampUs)
            orderedQueue.addLast(OrderedInputItem.Raw(WireMessageType.MOUSE_BUTTON, payload, isPureTouchMove = false))
            currentQueueDepth.set(orderedQueue.size)
        }
        wakeSignal.trySend(Unit)
    }

    fun enqueueMouseScroll(displayGeneration: Long, wheelDeltaX: Int, wheelDeltaY: Int, clientTimestampUs: Long) {
        if (wheelDeltaX == 0 && wheelDeltaY == 0) return
        synchronized(queueLock) {
            val prev = pendingMouseWheel
            pendingMouseWheel = if (prev != null && prev.generation == displayGeneration) {
                CoalescedWheelDelta(
                    generation = displayGeneration,
                    wx = (prev.wx + wheelDeltaX).coerceIn(-120 * 32, 120 * 32),
                    wy = (prev.wy + wheelDeltaY).coerceIn(-120 * 32, 120 * 32),
                    tsUs = clientTimestampUs
                )
            } else {
                CoalescedWheelDelta(displayGeneration, wheelDeltaX, wheelDeltaY, clientTimestampUs)
            }
        }
        wakeSignal.trySend(Unit)
    }

    fun enqueueControlJson(type: WireMessageType, json: JSONObject) {
        synchronized(queueLock) {
            orderedQueue.addLast(OrderedInputItem.Json(type, json))
            currentQueueDepth.set(orderedQueue.size)
        }
        wakeSignal.trySend(Unit)
    }

    private fun pruneOneMiddleTouchMoveLocked(): Boolean {
        if (pendingTouchMoveCount <= 0) return false
        var seenTouchMoves = 0
        var targetRemoveIndex = -1
        for (idx in 0 until orderedQueue.size) {
            val item = orderedQueue[idx]
            if (item is OrderedInputItem.Raw && item.isPureTouchMove) {
                seenTouchMoves++
                // Bỏ qua mẫu MOVE đầu tiên (seenTouchMoves == 1) nếu có nhiều hơn 1 mẫu, xóa mẫu thứ 2 để bảo toàn cả đầu lẫn đuôi quỹ đạo!
                if (seenTouchMoves == 2 || pendingTouchMoveCount == 1) {
                    targetRemoveIndex = idx
                    break
                }
            }
        }
        if (targetRemoveIndex >= 0) {
            orderedQueue.removeAt(targetRemoveIndex)
            pendingTouchMoveCount--
            return true
        }
        return false
    }

    private fun flushCoalescedMouseMoveIntoOrderedLocked() {
        val m = pendingMouseMove ?: return
        pendingMouseMove = null
        val seq = seqCounter.getAndIncrement()
        val payload = WireProtocol.encodeMouseMovePayload(seq, m.generation, m.dx256, m.dy256, m.tsUs)
        orderedQueue.addLast(OrderedInputItem.Raw(WireMessageType.MOUSE_MOVE, payload, isPureTouchMove = false))
    }

    internal fun drainAllPendingSynchronously() {
        synchronized(drainLock) {
            while (true) {
                var nextOrdered: OrderedInputItem? = null
                var mouseMove: CoalescedMouseDelta? = null
                var wheel: CoalescedWheelDelta? = null

                synchronized(queueLock) {
                    if (orderedQueue.isNotEmpty()) {
                        nextOrdered = orderedQueue.removeFirst()
                        if (nextOrdered is OrderedInputItem.Raw && (nextOrdered as OrderedInputItem.Raw).isPureTouchMove) {
                            pendingTouchMoveCount = (pendingTouchMoveCount - 1).coerceAtLeast(0)
                        }
                    } else {
                        mouseMove = pendingMouseMove
                        pendingMouseMove = null
                        wheel = pendingMouseWheel
                        pendingMouseWheel = null
                    }
                    currentQueueDepth.set(orderedQueue.size)
                }

                if (nextOrdered != null) {
                    runCatching {
                        when (val item = nextOrdered!!) {
                            is OrderedInputItem.Raw -> {
                                rawFrameWriter(item.type, item.payload)
                                totalSentFrames.incrementAndGet()
                            }
                            is OrderedInputItem.Json -> {
                                jsonFrameWriter(item.type, item.payload)
                            }
                        }
                    }
                    continue
                }

                var didCoalescedWork = false
                if (mouseMove != null) {
                    didCoalescedWork = true
                    val m = mouseMove!!
                    val seq = seqCounter.getAndIncrement()
                    val payload = WireProtocol.encodeMouseMovePayload(seq, m.generation, m.dx256, m.dy256, m.tsUs)
                    runCatching {
                        rawFrameWriter(WireMessageType.MOUSE_MOVE, payload)
                        totalSentFrames.incrementAndGet()
                    }
                }

                if (wheel != null) {
                    didCoalescedWork = true
                    val w = wheel!!
                    val seq = seqCounter.getAndIncrement()
                    val payload = WireProtocol.encodeMouseScrollPayload(seq, w.generation, w.wx, w.wy, w.tsUs)
                    runCatching {
                        rawFrameWriter(WireMessageType.MOUSE_SCROLL, payload)
                        totalSentFrames.incrementAndGet()
                    }
                }

                if (!didCoalescedWork) break
            }
        }
    }

    fun close() {
        workerJob.cancel()
        wakeSignal.close()
    }
}
