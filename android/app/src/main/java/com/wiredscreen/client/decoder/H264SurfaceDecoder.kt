package com.wiredscreen.client.decoder

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Process
import android.view.Surface
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

data class RemoteStreamConfig(
    val sessionId: String,
    val streamGeneration: Long,
    val width: Int,
    val height: Int,
    val codedWidth: Int,
    val codedHeight: Int,
    val fps: Int,
    val bitrateBps: Int,
    val hostEncoderName: String,
    val hostIsHardwareEncoder: Boolean,
    val sourceKind: String,
    val sourceName: String
)

data class DecoderMetricsSnapshot(
    val decoderName: String = "Chưa khởi tạo",
    val isHardwareDecoder: Boolean = true,
    val receivedFps: Double = 0.0,
    val decodedFps: Double = 0.0,
    val renderedFps: Double = 0.0,
    val averageDecodeMs: Double = 0.0,
    val queueDepth: Int = 0,
    val droppedFrames: Long = 0L,
    val totalRenderedFrames: Long = 0L
)

/**
 * Bộ giải mã H.264 phần cứng độ trễ thấp gắn trực tiếp lên [Surface] của [android.view.SurfaceView].
 * - Không bao giờ chạy trên UI thread.
 * - Không chuyển khung hình thành Bitmap (Hardware Composer xuất thẳng).
 * - Có hàng đợi giới hạn (tối đa 6 gói): khi tràn sẽ hủy tới IDR tiếp theo và gửi REQUEST_KEYFRAME về Windows.
 * - Hỗ trợ thay đổi độ phân giải, Surface bị hủy/tạo lại khi Pause/Resume và giải phóng MediaCodec sạch sẽ.
 */
class H264SurfaceDecoder(
    private val onRequestKeyframe: (reason: String, lastDecodedFrameId: Long) -> Unit,
    private val onDecoderError: (code: String, message: String) -> Unit,
    private val onLog: (String) -> Unit
) {
    private data class QueuedAccessUnit(
        val frameId: Long,
        val ptsUs: Long,
        val isKeyframe: Boolean,
        val annexBData: ByteArray,
        val offset: Int,
        val length: Int
    )

    private val lifecycleLock = Any()
    private val packetQueue = ArrayBlockingQueue<QueuedAccessUnit>(6)
    private val inflightTimestampsNs = ConcurrentHashMap<Long, Long>()

    private var activeSurface: Surface? = null
    private var currentConfig: RemoteStreamConfig? = null
    private var cachedSpsPps: ByteArray? = null

    private var mediaCodec: MediaCodec? = null
    private var workerThread: Thread? = null
    private val workerRunning = AtomicBoolean(false)

    @Volatile
    private var activeDecoderName: String = "Chưa khởi tạo"

    @Volatile
    private var activeDecoderIsHw: Boolean = true

    @Volatile
    private var awaitingKeyframe: Boolean = true

    private val droppedFrameCounter = AtomicLong(0L)
    private val totalRenderedCounter = AtomicLong(0L)
    private val lastDecodedFrameId = AtomicLong(0L)

    // Bộ đếm trong cửa sổ 1 giây để tính FPS thực tế
    private val windowReceived = AtomicLong(0L)
    private val windowDecoded = AtomicLong(0L)
    private val windowRendered = AtomicLong(0L)
    private val windowDecodeTimeMicrosSum = AtomicLong(0L)
    private var lastMetricsSampleMs: Long = System.currentTimeMillis()
    private var latestSnapshot = DecoderMetricsSnapshot()

    fun updateStreamConfig(config: RemoteStreamConfig) {
        synchronized(lifecycleLock) {
            val resolutionChanged = currentConfig?.let {
                it.codedWidth != config.codedWidth || it.codedHeight != config.codedHeight || it.width != config.width || it.height != config.height
            } ?: true

            currentConfig = config
            if (resolutionChanged) {
                stopWorkerAndReleaseCodecLocked()
                tryStartCodecLocked()
            }
        }
    }

    fun updateCodecConfig(annexBSpsPps: ByteArray, offset: Int, length: Int) {
        if (length <= 0) return
        val copy = annexBSpsPps.copyOfRange(offset, offset + length)
        synchronized(lifecycleLock) {
            val changed = cachedSpsPps == null || !cachedSpsPps!!.contentEquals(copy)
            cachedSpsPps = copy
            if (changed || mediaCodec == null) {
                stopWorkerAndReleaseCodecLocked()
                tryStartCodecLocked()
            }
        }
    }

    fun attachSurface(surface: Surface) {
        synchronized(lifecycleLock) {
            if (activeSurface == surface && mediaCodec != null && workerRunning.get()) {
                return
            }
            activeSurface = surface
            if (mediaCodec == null) {
                val started = tryStartCodecLocked()
                if (!started && currentConfig != null) {
                    onRequestKeyframe("Surface attached awaiting SPS/PPS & IDR", lastDecodedFrameId.get())
                }
            }
        }
    }

    fun detachSurface(surface: Surface?) {
        synchronized(lifecycleLock) {
            if (surface == null || activeSurface === surface) {
                activeSurface = null
                stopWorkerAndReleaseCodecLocked()
            }
        }
    }

    fun stopAll() {
        synchronized(lifecycleLock) {
            stopWorkerAndReleaseCodecLocked()
            currentConfig = null
            cachedSpsPps = null
            packetQueue.clear()
            inflightTimestampsNs.clear()
        }
    }

    fun enqueueVideoFrame(
        frameId: Long,
        ptsUs: Long,
        isKeyframe: Boolean,
        payloadBuffer: ByteArray,
        offset: Int,
        length: Int
    ) {
        if (length <= 0) return
        windowReceived.incrementAndGet()

        // Nếu chưa có SPS/PPS cached nhưng gói IDR này có nhúng SPS/PPS in-band, trích xuất tự động ngay
        if (cachedSpsPps == null && isKeyframe) {
            val extracted = extractSpsPpsCombined(payloadBuffer, offset, length)
            if (extracted != null) {
                updateCodecConfig(extracted, 0, extracted.size)
            }
        }

        if (!workerRunning.get()) {
            if (activeSurface?.isValid == true && currentConfig != null && cachedSpsPps != null) {
                synchronized(lifecycleLock) {
                    tryStartCodecLocked()
                }
            }
            if (!workerRunning.get()) {
                return
            }
        }

        val unit = QueuedAccessUnit(frameId, ptsUs, isKeyframe, payloadBuffer, offset, length)
        if (!packetQueue.offer(unit)) {
            // Hàng đợi 6 khung đã đầy -> xả sạch các khung cũ để triệt tiêu trễ tích lũy, chờ IDR mới
            val cleared = packetQueue.size
            packetQueue.clear()
            droppedFrameCounter.addAndGet((cleared + 1).toLong())
            awaitingKeyframe = true

            if (isKeyframe && packetQueue.offer(unit)) {
                awaitingKeyframe = false
            } else {
                onRequestKeyframe("Android decode queue overflow backpressure", lastDecodedFrameId.get())
            }
        }
    }

    fun sampleMetrics(): DecoderMetricsSnapshot {
        val now = System.currentTimeMillis()
        val elapsedSec = ((now - lastMetricsSampleMs).coerceAtLeast(100L)) / 1000.0
        lastMetricsSampleMs = now

        val rec = windowReceived.getAndSet(0L)
        val dec = windowDecoded.getAndSet(0L)
        val ren = windowRendered.getAndSet(0L)
        val decTimeUs = windowDecodeTimeMicrosSum.getAndSet(0L)

        val avgMs = if (dec > 0L) (decTimeUs / 1000.0) / dec else 0.0

        latestSnapshot = DecoderMetricsSnapshot(
            decoderName = activeDecoderName,
            isHardwareDecoder = activeDecoderIsHw,
            receivedFps = rec / elapsedSec,
            decodedFps = dec / elapsedSec,
            renderedFps = ren / elapsedSec,
            averageDecodeMs = avgMs,
            queueDepth = packetQueue.size,
            droppedFrames = droppedFrameCounter.get(),
            totalRenderedFrames = totalRenderedCounter.get()
        )
        return latestSnapshot
    }

    private fun tryStartCodecLocked(): Boolean {
        if (mediaCodec != null && workerRunning.get()) return true
        val surface = activeSurface ?: return false
        if (!surface.isValid) return false
        val cfg = currentConfig ?: return false
        val csd = cachedSpsPps ?: return false

        try {
            val (chosenName, isHw) = selectBestH264Decoder()
            val codec = if (chosenName != null) {
                MediaCodec.createByCodecName(chosenName)
            } else {
                MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
            }

            activeDecoderName = codec.name
            activeDecoderIsHw = isHw

            val format = MediaFormat.createVideoFormat(
                MediaFormat.MIMETYPE_VIDEO_AVC,
                cfg.codedWidth,
                cfg.codedHeight
            )

            val (sps, pps) = splitSpsAndPps(csd)
            if (sps != null && pps != null) {
                format.setByteBuffer("csd-0", ByteBuffer.wrap(sps))
                format.setByteBuffer("csd-1", ByteBuffer.wrap(pps))
            } else {
                format.setByteBuffer("csd-0", ByteBuffer.wrap(csd))
            }

            format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, cfg.codedWidth * cfg.codedHeight)
            format.setInteger(MediaFormat.KEY_PRIORITY, 0)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }

            codec.configure(format, surface, null, 0)
            codec.start()

            mediaCodec = codec
            packetQueue.clear()
            inflightTimestampsNs.clear()
            awaitingKeyframe = true
            workerRunning.set(true)

            val thread = Thread({ runDecodeLoop(codec) }, "WiredScreen-H264Decoder")
            workerThread = thread
            thread.start()

            onLog("Đã khởi tạo MediaCodec: ${codec.name} (HW=$isHw) cho ${cfg.width}x${cfg.height} @ ${cfg.fps}fps.")
            onRequestKeyframe("Decoder initialized ready for IDR", lastDecodedFrameId.get())
            return true
        } catch (ex: Exception) {
            val errDetail = "${ex.javaClass.simpleName}: ${ex.message ?: "no detail"}"
            onLog("Lỗi khởi tạo MediaCodec ($errDetail)")
            onDecoderError("DECODER_INIT_ERROR", errDetail)
            stopWorkerAndReleaseCodecLocked()
            return false
        }
    }

    private fun runDecodeLoop(codec: MediaCodec) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_DISPLAY)
        val bufferInfo = MediaCodec.BufferInfo()

        try {
            while (workerRunning.get()) {
                val unit = packetQueue.poll(4, TimeUnit.MILLISECONDS)
                if (unit != null) {
                    if (awaitingKeyframe && !unit.isKeyframe) {
                        droppedFrameCounter.incrementAndGet()
                    } else {
                        if (unit.isKeyframe) {
                            awaitingKeyframe = false
                        }
                        feedInputUnit(codec, unit)
                    }
                }

                drainAvailableOutputs(codec, bufferInfo)
            }
        } catch (_: InterruptedException) {
        } catch (ex: Exception) {
            if (workerRunning.get()) {
                onLog("Lỗi luồng giải mã H.264: ${ex.message}")
                onDecoderError("DECODER_RUNTIME_ERROR", ex.message ?: "Runtime decode failure")
            }
        }
    }

    private fun feedInputUnit(codec: MediaCodec, unit: QueuedAccessUnit) {
        val inIndex = codec.dequeueInputBuffer(8_000L)
        if (inIndex < 0) {
            // Bộ đệm phần cứng đang bận -> rút output ngay rồi thử lại 1 lần
            val tempInfo = MediaCodec.BufferInfo()
            drainAvailableOutputs(codec, tempInfo)
            val retryIdx = codec.dequeueInputBuffer(6_000L)
            if (retryIdx < 0) {
                droppedFrameCounter.incrementAndGet()
                awaitingKeyframe = true
                onRequestKeyframe("MediaCodec input buffer busy", lastDecodedFrameId.get())
                return
            }
            queueIntoBuffer(codec, retryIdx, unit)
        } else {
            queueIntoBuffer(codec, inIndex, unit)
        }
    }

    private fun queueIntoBuffer(codec: MediaCodec, bufferIndex: Int, unit: QueuedAccessUnit) {
        val inputBuf = codec.getInputBuffer(bufferIndex) ?: return
        inputBuf.clear()
        val copyLen = minOf(unit.length, inputBuf.remaining())
        inputBuf.put(unit.annexBData, unit.offset, copyLen)

        val flags = if (unit.isKeyframe) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
        inflightTimestampsNs[unit.ptsUs] = System.nanoTime()
        if (inflightTimestampsNs.size > 64) {
            inflightTimestampsNs.clear()
        }

        codec.queueInputBuffer(bufferIndex, 0, copyLen, unit.ptsUs, flags)
        lastDecodedFrameId.set(unit.frameId)
    }

    private fun drainAvailableOutputs(codec: MediaCodec, bufferInfo: MediaCodec.BufferInfo) {
        while (workerRunning.get()) {
            val outIndex = codec.dequeueOutputBuffer(bufferInfo, 0L)
            when {
                outIndex >= 0 -> {
                    val startNs = inflightTimestampsNs.remove(bufferInfo.presentationTimeUs)
                    if (startNs != null) {
                        val decodeUs = (System.nanoTime() - startNs) / 1_000L
                        if (decodeUs in 0..500_000) {
                            windowDecodeTimeMicrosSum.addAndGet(decodeUs)
                        }
                    }

                    windowDecoded.incrementAndGet()
                    val shouldRender = bufferInfo.size > 0
                    codec.releaseOutputBuffer(outIndex, shouldRender)
                    if (shouldRender) {
                        windowRendered.incrementAndGet()
                        totalRenderedCounter.incrementAndGet()
                    }
                }
                outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                    onLog("MediaCodec output format: ${codec.outputFormat}")
                }
                else -> break
            }
        }
    }

    private fun stopWorkerAndReleaseCodecLocked() {
        workerRunning.set(false)
        workerThread?.let { t ->
            t.interrupt()
            runCatching { t.join(400) }
        }
        workerThread = null

        mediaCodec?.let { c ->
            runCatching { c.stop() }
            runCatching { c.release() }
        }
        mediaCodec = null
        packetQueue.clear()
        inflightTimestampsNs.clear()
    }

    private fun selectBestH264Decoder(): Pair<String?, Boolean> {
        val list = MediaCodecList(MediaCodecList.ALL_CODECS)
        var softwareFallback: String? = null

        for (info in list.codecInfos) {
            if (info.isEncoder) continue
            val isAvc = info.supportedTypes.any { it.equals(MediaFormat.MIMETYPE_VIDEO_AVC, ignoreCase = true) }
            if (!isAvc) continue

            val isHw = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                info.isHardwareAccelerated && !info.isSoftwareOnly
            } else {
                val n = info.name.lowercase()
                !n.startsWith("omx.google.") && !n.startsWith("c2.android.") && !n.contains("sw")
            }

            // Bỏ qua biến thể .secure (DRM) cho luồng màn hình thường
            if (info.name.endsWith(".secure", ignoreCase = true)) {
                continue
            }

            if (isHw) {
                return info.name to true
            } else if (softwareFallback == null) {
                softwareFallback = info.name
            }
        }

        return softwareFallback to false
    }

    companion object {
        fun splitSpsAndPps(annexB: ByteArray): Pair<ByteArray?, ByteArray?> {
            var sps: ByteArray? = null
            var pps: ByteArray? = null
            val nals = parseAnnexBNals(annexB, 0, annexB.size)
            for ((nalType, bytes) in nals) {
                if (nalType == 7 && sps == null) sps = bytes
                if (nalType == 8 && pps == null) pps = bytes
            }
            return sps to pps
        }

        fun extractSpsPpsCombined(annexB: ByteArray, offset: Int, length: Int): ByteArray? {
            val nals = parseAnnexBNals(annexB, offset, length)
            val out = ByteArrayOutputStream()
            for ((nalType, bytes) in nals) {
                if (nalType == 7 || nalType == 8) {
                    out.write(bytes)
                }
            }
            return if (out.size() > 0) out.toByteArray() else null
        }

        private fun parseAnnexBNals(buf: ByteArray, offset: Int, length: Int): List<Pair<Int, ByteArray>> {
            val end = offset + length
            val result = mutableListOf<Pair<Int, ByteArray>>()
            var i = offset

            while (i < end - 3) {
                val scLen = startCodeLen(buf, i, end)
                if (scLen == 0) {
                    i++
                    continue
                }
                val nalStart = i + scLen
                if (nalStart >= end) break
                val nalType = buf[nalStart].toInt() and 0x1F

                var next = nalStart + 1
                while (next < end - 3 && startCodeLen(buf, next, end) == 0) {
                    next++
                }
                if (next >= end - 3 && startCodeLen(buf, next, end) == 0) {
                    next = end
                }

                val outNal = ByteArray(4 + (next - nalStart))
                outNal[0] = 0; outNal[1] = 0; outNal[2] = 0; outNal[3] = 1
                System.arraycopy(buf, nalStart, outNal, 4, next - nalStart)
                result.add(nalType to outNal)
                i = next
            }
            return result
        }

        private fun startCodeLen(buf: ByteArray, idx: Int, end: Int): Int {
            if (idx + 3 < end && buf[idx].toInt() == 0 && buf[idx + 1].toInt() == 0 && buf[idx + 2].toInt() == 0 && buf[idx + 3].toInt() == 1) {
                return 4
            }
            if (idx + 2 < end && buf[idx].toInt() == 0 && buf[idx + 1].toInt() == 0 && buf[idx + 2].toInt() == 1) {
                return 3
            }
            return 0
        }
    }
}
