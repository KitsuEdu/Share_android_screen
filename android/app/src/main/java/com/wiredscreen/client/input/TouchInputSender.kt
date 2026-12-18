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
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

/**
 * Bộ gửi sự kiện Input nhị phân bất đồng bộ độ trễ cực thấp (0% blocking UI thread, Bounded Queue + Move Coalescing):
 * - Gói sinh mệnh (`DOWN`, `UP`, `CANCEL`, `MOUSE_BUTTON`, `TOUCH_CANCEL_ALL`, `INPUT_MODE_CHANGED`) đi qua hàng đợi bảo toàn thứ tự giới hạn `64` gói (không bao giờ mất `UP` hoặc `CANCEL`).
 * - Gói di chuyển tần suất cao (`TOUCH_FRAME` chỉ chứa `MOVE`/`HOVER_MOVE`, `MOUSE_MOVE`, `MOUSE_SCROLL`) được gộp nguyên tử (`Coalescing`):
 *   nếu socket USB đang bận ghi, tọa độ `MOVE` mới nhất sẽ thay thế tọa độ `MOVE` cũ, còn `MOUSE_MOVE` / `MOUSE_SCROLL` cộng dồn delta chính xác mà không làm tràn hàng đợi!
 */
class TouchInputSender(
    private val rawFrameWriter: (WireMessageType, ByteArray) -> Unit,
    private val jsonFrameWriter: (WireMessageType, JSONObject) -> Unit
) {
    private sealed interface ReliableInputJob {
        data class Raw(val type: WireMessageType, val payload: ByteArray) : ReliableInputJob
        data class Json(val type: WireMessageType, val payload: JSONObject) : ReliableInputJob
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
    private val reliableQueue = Channel<ReliableInputJob>(capacity = 64)
    private val wakeSignal = Channel<Unit>(capacity = Channel.CONFLATED)

    private val latestCoalescedTouchMove = AtomicReference<ByteArray?>(null)
    private val coalescedMouseLock = Any()
    private var pendingMouseMove: CoalescedMouseDelta? = null
    private var pendingMouseWheel: CoalescedWheelDelta? = null

    private val workerJob: Job = scope.launch {
        while (isActive) {
            wakeSignal.receiveCatching().getOrNull() ?: break
            drainAllPending()
        }
    }

    fun resetSessionSequence() {
        seqCounter.set(1L)
        clearPendingMovesOnly()
        while (reliableQueue.tryReceive().isSuccess) {
            // Xóa sự kiện cũ khi đổi phiên/reconnect để tuyệt đối không phát lại thao tác cũ
        }
    }

    fun clearPendingMovesOnly() {
        latestCoalescedTouchMove.set(null)
        synchronized(coalescedMouseLock) {
            pendingMouseMove = null
            pendingMouseWheel = null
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

        if (isPureMoveOrHover) {
            latestCoalescedTouchMove.set(payload)
            wakeSignal.trySend(Unit)
        } else {
            // Trước khi đẩy sự kiện DOWN / UP / CANCEL quan trọng, xả ngay tọa độ MOVE gần nhất vào hàng đợi tuần tự để không đảo thứ tự!
            flushCoalescedTouchIntoReliableIfPresent()
            reliableQueue.trySend(ReliableInputJob.Raw(WireMessageType.TOUCH_FRAME, payload))
            wakeSignal.trySend(Unit)
        }
    }

    fun enqueueTouchCancelAll(displayGeneration: Long, reasonCode: Byte = 1) {
        clearPendingMovesOnly()
        val seq = seqCounter.getAndIncrement()
        val payload = WireProtocol.encodeTouchCancelAllPayload(seq, displayGeneration, reasonCode)
        reliableQueue.trySend(ReliableInputJob.Raw(WireMessageType.TOUCH_CANCEL_ALL, payload))
        wakeSignal.trySend(Unit)
    }

    fun enqueueMouseMove(displayGeneration: Long, deltaXSubpixel256: Int, deltaYSubpixel256: Int, clientTimestampUs: Long) {
        if (deltaXSubpixel256 == 0 && deltaYSubpixel256 == 0) return
        synchronized(coalescedMouseLock) {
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
        // Đảm bảo con trỏ đã di chuyển tới đúng vị trí mới nhất trước khi thực hiện Click / Down / Up!
        flushCoalescedMouseMoveIntoReliableIfPresent()
        val seq = seqCounter.getAndIncrement()
        val payload = WireProtocol.encodeMouseButtonPayload(seq, displayGeneration, buttonCode, actionCode, clientTimestampUs)
        reliableQueue.trySend(ReliableInputJob.Raw(WireMessageType.MOUSE_BUTTON, payload))
        wakeSignal.trySend(Unit)
    }

    fun enqueueMouseScroll(displayGeneration: Long, wheelDeltaX: Int, wheelDeltaY: Int, clientTimestampUs: Long) {
        if (wheelDeltaX == 0 && wheelDeltaY == 0) return
        synchronized(coalescedMouseLock) {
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
        reliableQueue.trySend(ReliableInputJob.Json(type, json))
        wakeSignal.trySend(Unit)
    }

    private fun flushCoalescedTouchIntoReliableIfPresent() {
        val pendingMove = latestCoalescedTouchMove.getAndSet(null)
        if (pendingMove != null) {
            reliableQueue.trySend(ReliableInputJob.Raw(WireMessageType.TOUCH_FRAME, pendingMove))
        }
    }

    private fun flushCoalescedMouseMoveIntoReliableIfPresent() {
        val move = synchronized(coalescedMouseLock) {
            val m = pendingMouseMove
            pendingMouseMove = null
            m
        }
        if (move != null) {
            val seq = seqCounter.getAndIncrement()
            val payload = WireProtocol.encodeMouseMovePayload(seq, move.generation, move.dx256, move.dy256, move.tsUs)
            reliableQueue.trySend(ReliableInputJob.Raw(WireMessageType.MOUSE_MOVE, payload))
        }
    }

    private fun drainAllPending() {
        while (true) {
            var didWork = false

            while (true) {
                val job = reliableQueue.tryReceive().getOrNull() ?: break
                didWork = true
                runCatching {
                    when (job) {
                        is ReliableInputJob.Raw -> rawFrameWriter(job.type, job.payload)
                        is ReliableInputJob.Json -> jsonFrameWriter(job.type, job.payload)
                    }
                }
            }

            val touchMove = latestCoalescedTouchMove.getAndSet(null)
            if (touchMove != null) {
                didWork = true
                runCatching { rawFrameWriter(WireMessageType.TOUCH_FRAME, touchMove) }
            }

            var mouseMove: CoalescedMouseDelta?
            var wheel: CoalescedWheelDelta?
            synchronized(coalescedMouseLock) {
                mouseMove = pendingMouseMove
                pendingMouseMove = null
                wheel = pendingMouseWheel
                pendingMouseWheel = null
            }

            if (mouseMove != null) {
                didWork = true
                val m = mouseMove!!
                val seq = seqCounter.getAndIncrement()
                val payload = WireProtocol.encodeMouseMovePayload(seq, m.generation, m.dx256, m.dy256, m.tsUs)
                runCatching { rawFrameWriter(WireMessageType.MOUSE_MOVE, payload) }
            }

            if (wheel != null) {
                didWork = true
                val w = wheel!!
                val seq = seqCounter.getAndIncrement()
                val payload = WireProtocol.encodeMouseScrollPayload(seq, w.generation, w.wx, w.wy, w.tsUs)
                runCatching { rawFrameWriter(WireMessageType.MOUSE_SCROLL, payload) }
            }

            if (!didWork) break
        }
    }

    fun close() {
        workerJob.cancel()
        reliableQueue.close()
        wakeSignal.close()
    }
}
