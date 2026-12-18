package com.wiredscreen.client.decoder

import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.Process
import android.view.Surface
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.ceil
import kotlin.math.roundToLong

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
    val sourceName: String,
    val sourceWidth: Int = 0,
    val sourceHeight: Int = 0
)

data class DecoderMetricsSnapshot(
    val decoderName: String = "Chưa khởi tạo",
    val isHardwareDecoder: Boolean = true,
    val receivedFps: Double = 0.0,
    val decodedFps: Double = 0.0,
    val renderedFps: Double = 0.0,
    val averageDecodeMs: Double = 0.0,
    val frameIntervalP95Ms: Double = 0.0,
    val queueDepth: Int = 0,
    val droppedFrames: Long = 0L,
    val totalRenderedFrames: Long = 0L,
    val decodedCropWidth: Int = 0,
    val decodedCropHeight: Int = 0,
    val decodedBufferWidth: Int = 0,
    val decodedBufferHeight: Int = 0
)

/**
 * Bộ giải mã H.264 phần cứng độ trễ cực thấp gắn trực tiếp lên [Surface] của [android.view.SurfaceView].
 * - Không bao giờ chạy trên UI thread.
 * - Không chuyển khung hình thành Bitmap (SurfaceFlinger / Hardware Composer xuất thẳng).
 * - Không lấy timestamp monotonic của Windows làm playback timestamp để tránh SurfaceFlinger giữ frame;
 *   dùng synthetic monotonic PTS cục bộ + releaseOutputBuffer(outIndex, 0L) để trình chiếu ngay ở VSync kế tiếp.
 * - Đo tách biệt rạch ròi giữa Decoded FPS và Presented/Rendered FPS thực tế qua MediaCodec.OnFrameRenderedListener.
 * - Hàng đợi giới hạn chặt (tối đa 3 gói): triệt tiêu tích lũy độ trễ, phục hồi tức thì bằng IDR khi tràn.
 */
class H264SurfaceDecoder(
    private val onRequestKeyframe: (reason: String, lastDecodedFrameId: Long) -> Unit,
    private val onDecoderError: (code: String, message: String) -> Unit,
    private val onLog: (String) -> Unit,
    private val onFirstFrameRendered: ((elapsedMs: Long, decoderName: String) -> Unit)? = null
) {
    private data class QueuedAccessUnit(
        val frameId: Long,
        val isKeyframe: Boolean,
        val annexBData: ByteArray,
        val offset: Int,
        val length: Int
    )

    private val lifecycleLock = Any()
    private val packetQueue = ArrayBlockingQueue<QueuedAccessUnit>(4)
    private val inflightTimestampsNs = ConcurrentHashMap<Long, Long>()

    private var activeSurface: Surface? = null
    private var currentConfig: RemoteStreamConfig? = null
    private var cachedSpsPps: ByteArray? = null
    private var pendingInitialKeyframe: QueuedAccessUnit? = null
    private var firstFrameRenderedLogged: Boolean = false
    private var lastStreamStartWallMs: Long = 0L

    private var mediaCodec: MediaCodec? = null
    private var workerThread: Thread? = null
    private var renderCallbackThread: HandlerThread? = null
    private val workerRunning = AtomicBoolean(false)

    @Volatile
    private var activeDecoderName: String = "Chưa khởi tạo"

    @Volatile
    private var activeDecoderIsHw: Boolean = true

    @Volatile
    private var awaitingKeyframe: Boolean = true

    @Volatile
    private var frameRenderedCallbackActive: Boolean = false

    @Volatile
    private var actualDecodedCropW: Int = 0

    @Volatile
    private var actualDecodedCropH: Int = 0

    @Volatile
    private var actualDecodedBufW: Int = 0

    @Volatile
    private var actualDecodedBufH: Int = 0

    private val syntheticPtsSeq = AtomicLong(1L)
    private val droppedFrameCounter = AtomicLong(0L)
    private val totalRenderedCounter = AtomicLong(0L)
    private val lastDecodedFrameId = AtomicLong(0L)

    // Bộ đếm tách biệt từng công đoạn: Received -> Decoded -> Presented/Rendered thực tế
    private val windowReceived = AtomicLong(0L)
    private val windowDecoded = AtomicLong(0L)
    private val windowRendered = AtomicLong(0L)
    private val windowReleasedToSurface = AtomicLong(0L)
    private val windowDecodeTimeMicrosSum = AtomicLong(0L)

    private val intervalLock = Any()
    private val renderedIntervalsMs = ArrayList<Double>(96)
    private var lastFramePresentedSystemNs: Long = 0L

    private var lastMetricsSampleMs: Long = System.currentTimeMillis()
    private var latestSnapshot = DecoderMetricsSnapshot()

    fun updateStreamConfig(config: RemoteStreamConfig) {
        synchronized(lifecycleLock) {
            val generationChanged = currentConfig?.streamGeneration != config.streamGeneration
            val resolutionChanged = currentConfig?.let {
                it.codedWidth != config.codedWidth ||
                    it.codedHeight != config.codedHeight ||
                    it.width != config.width ||
                    it.height != config.height
            } ?: true

            currentConfig = config
            if (generationChanged) {
                droppedFrameCounter.set(0L)
                totalRenderedCounter.set(0L)
                firstFrameRenderedLogged = false
                lastStreamStartWallMs = System.currentTimeMillis()
                pendingInitialKeyframe = null
            }

            activeSurface?.let { applySurfaceFrameRateHint(it, config.fps) }

            if (resolutionChanged || generationChanged) {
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
            currentConfig?.let { applySurfaceFrameRateHint(surface, it.fps) }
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
            pendingInitialKeyframe = null
            firstFrameRenderedLogged = false
            actualDecodedCropW = 0
            actualDecodedCropH = 0
            actualDecodedBufW = 0
            actualDecodedBufH = 0
            droppedFrameCounter.set(0L)
            totalRenderedCounter.set(0L)
            packetQueue.clear()
            inflightTimestampsNs.clear()
            synchronized(intervalLock) {
                renderedIntervalsMs.clear()
                lastFramePresentedSystemNs = 0L
            }
        }
    }

    fun enqueueVideoFrame(
        frameId: Long,
        @Suppress("UNUSED_PARAMETER") ptsUs: Long,
        isKeyframe: Boolean,
        payloadBuffer: ByteArray,
        offset: Int,
        length: Int
    ) {
        if (length <= 0) return
        windowReceived.incrementAndGet()

        if (cachedSpsPps == null && isKeyframe) {
            val extracted = extractSpsPpsCombined(payloadBuffer, offset, length)
            if (extracted != null) {
                updateCodecConfig(extracted, 0, extracted.size)
            }
        }

        if (!workerRunning.get()) {
            synchronized(lifecycleLock) {
                if (isKeyframe) {
                    // QUAN TRỌNG (Task 06B — BUG-02):
                    // Không bao giờ vứt bỏ IDR đầu tiên khi SurfaceView chưa kịp gắn Surface!
                    // Lưu bản sao độc lập của IDR mới nhất để nạp ngay lập tức vào MediaCodec ngay khi Surface sẵn sàng.
                    val copyBytes = payloadBuffer.copyOfRange(offset, offset + length)
                    pendingInitialKeyframe = QueuedAccessUnit(frameId, true, copyBytes, 0, copyBytes.size)
                }
                if (activeSurface?.isValid == true && currentConfig != null && cachedSpsPps != null) {
                    tryStartCodecLocked()
                }
            }
            if (!workerRunning.get()) {
                return
            }
            // Nếu tryStartCodecLocked() vừa nạp pendingInitialKeyframe cho chính frameId này rồi thì không nạp trùng
            if (isKeyframe && lastDecodedFrameId.get() == frameId) {
                return
            }
        }

        val unit = QueuedAccessUnit(frameId, isKeyframe, payloadBuffer, offset, length)
        if (!packetQueue.offer(unit)) {
            // Hàng đợi 3 gói đầy -> xả khung cũ ngay để không tích lũy độ trễ, yêu cầu IDR đồng bộ lại
            val cleared = packetQueue.size
            packetQueue.clear()
            droppedFrameCounter.addAndGet((cleared + 1).toLong())
            awaitingKeyframe = true

            if (isKeyframe && packetQueue.offer(unit)) {
                awaitingKeyframe = false
            } else {
                onRequestKeyframe("Android low-latency decode queue full", lastDecodedFrameId.get())
            }
        }
    }

    fun sampleMetrics(): DecoderMetricsSnapshot {
        val now = System.currentTimeMillis()
        val elapsedSec = ((now - lastMetricsSampleMs).coerceAtLeast(100L)) / 1000.0
        lastMetricsSampleMs = now

        val rec = windowReceived.getAndSet(0L)
        val dec = windowDecoded.getAndSet(0L)
        val renCb = windowRendered.getAndSet(0L)
        val relSurf = windowReleasedToSurface.getAndSet(0L)
        val decTimeUs = windowDecodeTimeMicrosSum.getAndSet(0L)

        // Nếu OnFrameRenderedListener phần cứng có tín hiệu thực tế, dùng đúng số frame đã lên màn hình;
        // chỉ fallback sang số buffer đã xuất ra Surface trên các thiết bị API cũ không bắn callback.
        val effectiveRendered = if (frameRenderedCallbackActive || renCb > 0L) renCb else relSurf
        val avgMs = if (dec > 0L) (decTimeUs / 1000.0) / dec else 0.0

        val p95Ms = synchronized(intervalLock) {
            if (renderedIntervalsMs.isEmpty()) {
                0.0
            } else {
                renderedIntervalsMs.sort()
                val idx = (ceil(renderedIntervalsMs.size * 0.95).toInt() - 1).coerceIn(0, renderedIntervalsMs.size - 1)
                val v = renderedIntervalsMs[idx]
                renderedIntervalsMs.clear()
                v
            }
        }

        latestSnapshot = DecoderMetricsSnapshot(
            decoderName = activeDecoderName,
            isHardwareDecoder = activeDecoderIsHw,
            receivedFps = rec / elapsedSec,
            decodedFps = dec / elapsedSec,
            renderedFps = effectiveRendered / elapsedSec,
            averageDecodeMs = avgMs,
            frameIntervalP95Ms = p95Ms,
            queueDepth = packetQueue.size,
            droppedFrames = droppedFrameCounter.get(),
            totalRenderedFrames = totalRenderedCounter.get(),
            decodedCropWidth = actualDecodedCropW,
            decodedCropHeight = actualDecodedCropH,
            decodedBufferWidth = actualDecodedBufW,
            decodedBufferHeight = actualDecodedBufH
        )
        return latestSnapshot
    }

    private fun applySurfaceFrameRateHint(surface: Surface, targetFps: Int) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && surface.isValid && targetFps > 0) {
            runCatching {
                surface.setFrameRate(
                    targetFps.toFloat(),
                    Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE
                )
            }
        }
    }

    private fun recordFramePresentedTimestamp(systemNano: Long) {
        val tsNs = if (systemNano in 1L until Long.MAX_VALUE) systemNano else System.nanoTime()
        synchronized(intervalLock) {
            if (lastFramePresentedSystemNs > 0L && tsNs > lastFramePresentedSystemNs) {
                val dtMs = (tsNs - lastFramePresentedSystemNs) / 1_000_000.0
                if (dtMs in 2.0..250.0 && renderedIntervalsMs.size < 240) {
                    renderedIntervalsMs.add(dtMs)
                }
            }
            lastFramePresentedSystemNs = tsNs
        }
    }

    private fun tryStartCodecLocked(): Boolean {
        if (mediaCodec != null && workerRunning.get()) return true
        val surface = activeSurface ?: return false
        if (!surface.isValid) return false
        val cfg = currentConfig ?: return false
        val csd = cachedSpsPps ?: return false

        try {
            applySurfaceFrameRateHint(surface, cfg.fps)

            val (chosenName, isHw) = selectBestH264Decoder()
            val codec = if (chosenName != null) {
                MediaCodec.createByCodecName(chosenName)
            } else {
                MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
            }

            activeDecoderName = codec.name
            activeDecoderIsHw = isHw
            frameRenderedCallbackActive = false
            actualDecodedCropW = cfg.width
            actualDecodedCropH = cfg.height
            actualDecodedBufW = cfg.codedWidth
            actualDecodedBufH = cfg.codedHeight
            syntheticPtsSeq.set(1L)

            val format = MediaFormat.createVideoFormat(
                MediaFormat.MIMETYPE_VIDEO_AVC,
                cfg.codedWidth,
                cfg.codedHeight
            )

            if (cfg.codedWidth > cfg.width || cfg.codedHeight > cfg.height) {
                format.setInteger("crop-left", 0)
                format.setInteger("crop-top", 0)
                format.setInteger("crop-right", (cfg.width - 1).coerceAtLeast(1))
                format.setInteger("crop-bottom", (cfg.height - 1).coerceAtLeast(1))
            }

            val (sps, pps) = splitSpsAndPps(csd)
            if (sps != null && pps != null) {
                format.setByteBuffer("csd-0", ByteBuffer.wrap(sps))
                format.setByteBuffer("csd-1", ByteBuffer.wrap(pps))
            } else {
                format.setByteBuffer("csd-0", ByteBuffer.wrap(csd))
            }

            format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, cfg.codedWidth * cfg.codedHeight)
            format.setInteger(MediaFormat.KEY_PRIORITY, 0) // Real-time priority
            format.setInteger(MediaFormat.KEY_OPERATING_RATE, cfg.fps.coerceAtLeast(60))
            // Khớp ma trận màu BT.709 Studio/Limited Range (16..235) từ Windows Host để triệt tiêu xám chữ đen / cháy sáng nền trắng
            format.setInteger(MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT709)
            format.setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
            format.setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }

            val cbThread = HandlerThread("WiredScreen-FrameRenderedCb", Process.THREAD_PRIORITY_DISPLAY)
            cbThread.start()
            renderCallbackThread = cbThread

            codec.configure(format, surface, null, 0)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                codec.setOnFrameRenderedListener({ _, _, systemNano ->
                    frameRenderedCallbackActive = true
                    windowRendered.incrementAndGet()
                    totalRenderedCounter.incrementAndGet()
                    recordFramePresentedTimestamp(systemNano)
                }, Handler(cbThread.looper))
            }
            codec.start()

            mediaCodec = codec
            packetQueue.clear()
            inflightTimestampsNs.clear()
            synchronized(intervalLock) {
                renderedIntervalsMs.clear()
                lastFramePresentedSystemNs = 0L
            }
            awaitingKeyframe = true
            workerRunning.set(true)

            val cachedIdr = pendingInitialKeyframe
            pendingInitialKeyframe = null
            if (cachedIdr != null) {
                packetQueue.offer(cachedIdr)
                onLog("Đã nạp ngay khung IDR khởi động đã giữ sẵn (frameId=${cachedIdr.frameId}, ${cachedIdr.length} bytes) vào MediaCodec.")
            }

            val thread = Thread({ runDecodeLoop(codec, cfg.fps) }, "WiredScreen-H264Decoder")
            workerThread = thread
            thread.start()

            onLog("MediaCodec Low-Latency sẵn sàng: ${codec.name} (HW=$isHw) cho ${cfg.width}x${cfg.height} (Coded ${cfg.codedWidth}x${cfg.codedHeight}) @ ${cfg.fps}fps.")
            if (cachedIdr == null) {
                onRequestKeyframe("Decoder initialized ready for IDR", lastDecodedFrameId.get())
            }
            return true
        } catch (ex: Exception) {
            val errDetail = "${ex.javaClass.simpleName}: ${ex.message ?: "no detail"}"
            onLog("Lỗi khởi tạo MediaCodec ($errDetail)")
            onDecoderError("DECODER_INIT_ERROR", errDetail)
            stopWorkerAndReleaseCodecLocked()
            return false
        }
    }

    private fun runDecodeLoop(codec: MediaCodec, targetFps: Int) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_DISPLAY)
        val bufferInfo = MediaCodec.BufferInfo()
        val frameStepUs = (1_000_000.0 / targetFps.coerceAtLeast(1)).roundToLong()

        try {
            while (workerRunning.get()) {
                // Xả hết các khung đã giải mã xong trước và ngay sau khi nạp để giảm tối đa thời gian nằm chờ trong OMX/C2 output port
                drainAvailableOutputs(codec, bufferInfo)

                val unit = packetQueue.poll(2, TimeUnit.MILLISECONDS)
                if (unit != null) {
                    if (awaitingKeyframe && !unit.isKeyframe) {
                        droppedFrameCounter.incrementAndGet()
                    } else {
                        if (unit.isKeyframe) {
                            awaitingKeyframe = false
                        }
                        feedInputUnit(codec, unit, frameStepUs, bufferInfo)
                        drainAvailableOutputs(codec, bufferInfo)
                    }
                }
            }
        } catch (_: InterruptedException) {
        } catch (ex: Exception) {
            if (workerRunning.get()) {
                onLog("Lỗi luồng giải mã H.264: ${ex.message}")
                onDecoderError("DECODER_RUNTIME_ERROR", ex.message ?: "Runtime decode failure")
            }
        }
    }

    private fun feedInputUnit(
        codec: MediaCodec,
        unit: QueuedAccessUnit,
        frameStepUs: Long,
        bufferInfo: MediaCodec.BufferInfo
    ) {
        val inIndex = codec.dequeueInputBuffer(3_000L)
        if (inIndex < 0) {
            drainAvailableOutputs(codec, bufferInfo)
            val retryIdx = codec.dequeueInputBuffer(4_000L)
            if (retryIdx < 0) {
                droppedFrameCounter.incrementAndGet()
                awaitingKeyframe = true
                onRequestKeyframe("MediaCodec input buffer busy", lastDecodedFrameId.get())
                return
            }
            queueIntoBuffer(codec, retryIdx, unit, frameStepUs)
        } else {
            queueIntoBuffer(codec, inIndex, unit, frameStepUs)
        }
    }

    private fun queueIntoBuffer(codec: MediaCodec, bufferIndex: Int, unit: QueuedAccessUnit, frameStepUs: Long) {
        val inputBuf = codec.getInputBuffer(bufferIndex) ?: return
        inputBuf.clear()
        val copyLen = minOf(unit.length, inputBuf.remaining())
        inputBuf.put(unit.annexBData, unit.offset, copyLen)

        val flags = if (unit.isKeyframe) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
        // Dùng synthetic monotonic PTS cục bộ thay vì đồng hồ khác hệ thống của Windows
        val localPtsUs = syntheticPtsSeq.getAndIncrement() * frameStepUs
        inflightTimestampsNs[localPtsUs] = System.nanoTime()
        if (inflightTimestampsNs.size > 48) {
            inflightTimestampsNs.clear()
        }

        codec.queueInputBuffer(bufferIndex, 0, copyLen, localPtsUs, flags)
        lastDecodedFrameId.set(unit.frameId)
    }

    private fun drainAvailableOutputs(codec: MediaCodec, bufferInfo: MediaCodec.BufferInfo) {
        while (workerRunning.get()) {
            val outIndex = codec.dequeueOutputBuffer(bufferInfo, 0L)
            when {
                outIndex >= 0 -> {
                    val nowNs = System.nanoTime()
                    val startNs = inflightTimestampsNs.remove(bufferInfo.presentationTimeUs)
                    if (startNs != null) {
                        val decodeUs = (nowNs - startNs) / 1_000L
                        if (decodeUs in 0..500_000) {
                            windowDecodeTimeMicrosSum.addAndGet(decodeUs)
                        }
                    }

                    windowDecoded.incrementAndGet()
                    val shouldRender = bufferInfo.size > 0
                    if (shouldRender && Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                        // renderTimestampNs = 0L yêu cầu SurfaceFlinger hiển thị ngay ở VSync kế tiếp,
                        // tuyệt đối không giữ frame trong hàng đợi phát phim theo PTS!
                        codec.releaseOutputBuffer(outIndex, 0L)
                        windowReleasedToSurface.incrementAndGet()
                        if (!firstFrameRenderedLogged) {
                            firstFrameRenderedLogged = true
                            val elapsedMs = if (lastStreamStartWallMs > 0L) (System.currentTimeMillis() - lastStreamStartWallMs) else 0L
                            onLog("[FirstFrame] Khung hình đầu tiên đã giải mã & xuất ra Surface sau ${elapsedMs} ms (${activeDecoderName}).")
                            onFirstFrameRendered?.invoke(elapsedMs, activeDecoderName)
                        }
                        if (!frameRenderedCallbackActive) {
                            recordFramePresentedTimestamp(nowNs)
                        }
                    } else {
                        codec.releaseOutputBuffer(outIndex, shouldRender)
                        if (shouldRender) {
                            windowReleasedToSurface.incrementAndGet()
                        }
                    }
                }
                outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                    val outFmt = codec.outputFormat
                    val bufW = if (outFmt.containsKey(MediaFormat.KEY_WIDTH)) outFmt.getInteger(MediaFormat.KEY_WIDTH) else actualDecodedBufW
                    val bufH = if (outFmt.containsKey(MediaFormat.KEY_HEIGHT)) outFmt.getInteger(MediaFormat.KEY_HEIGHT) else actualDecodedBufH
                    val cropW = if (outFmt.containsKey("crop-left") && outFmt.containsKey("crop-right")) {
                        (outFmt.getInteger("crop-right") - outFmt.getInteger("crop-left") + 1).coerceAtLeast(1)
                    } else {
                        bufW
                    }
                    val cropH = if (outFmt.containsKey("crop-top") && outFmt.containsKey("crop-bottom")) {
                        (outFmt.getInteger("crop-bottom") - outFmt.getInteger("crop-top") + 1).coerceAtLeast(1)
                    } else {
                        bufH
                    }
                    actualDecodedBufW = bufW
                    actualDecodedBufH = bufH
                    actualDecodedCropW = cropW
                    actualDecodedCropH = cropH
                    onLog("MediaCodec output format: Visible=${cropW}x${cropH} (Buffer=${bufW}x${bufH}) | $outFmt")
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

        renderCallbackThread?.let { ht ->
            runCatching { ht.quitSafely() }
        }
        renderCallbackThread = null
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
