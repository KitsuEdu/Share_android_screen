package com.wiredscreen.client.transport

import android.content.Context
import android.os.Debug
import android.view.Surface
import com.wiredscreen.client.decoder.DecoderMetricsSnapshot
import com.wiredscreen.client.decoder.H264SurfaceDecoder
import com.wiredscreen.client.decoder.RemoteStreamConfig
import com.wiredscreen.client.diagnostics.DeviceDiagnosticsSnapshot
import com.wiredscreen.client.input.TouchInputController
import com.wiredscreen.client.protocol.CursorShapePacket
import com.wiredscreen.client.protocol.CursorStatePacket
import com.wiredscreen.client.protocol.VideoFrameFlags
import com.wiredscreen.client.protocol.WireFrame
import com.wiredscreen.client.protocol.WireMessageType
import com.wiredscreen.client.protocol.WireProtocol
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.IOException
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.min

enum class ClientConnectionState {
    IDLE,
    WAITING_FOR_USB_TUNNEL,
    HANDSHAKING,
    CONNECTED,
    DISCONNECTED,
    ERROR
}

data class ClientSessionTelemetry(
    val state: ClientConnectionState = ClientConnectionState.IDLE,
    val sessionId: String = "—",
    val hostDeviceName: String = "Chưa kết nối",
    val activeProfileId: String = "—",
    val isStreamingVideo: Boolean = false,
    val streamWidth: Int = 1340,
    val streamHeight: Int = 800,
    val sourceWidth: Int = 1920,
    val sourceHeight: Int = 1080,
    val streamFps: Int = 60,
    val hostEncoderName: String = "—",
    val streamSourceName: String = "—",
    val decoderMetrics: DecoderMetricsSnapshot = DecoderMetricsSnapshot(),
    val appMemoryMb: Double = 0.0,
    val lastPingRttMs: Double? = null,
    val packetsReceived: Long = 0L,
    val bytesVerified: Long = 0L,
    val crcErrors: Long = 0L,
    val reconnectAttempt: Int = 0,
    val statusMessage: String = "Sẵn sàng chờ kết nối cáp USB từ Windows Host"
)

class UsbLoopbackClient(
    context: Context,
    private val port: Int = WireProtocol.DEFAULT_LOOPBACK_PORT
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val msgIdCounter = AtomicLong(1L)
    private val writeLock = Any()
    private var lastKeyframeReqMs: Long = 0L

    val touchInputController = TouchInputController(
        context = context.applicationContext,
        rawFrameWriter = { msgType, payload -> sendRawFrameThreadSafe(msgType, payload) },
        jsonFrameWriter = { msgType, json -> sendJsonFrameThreadSafe(msgType, json) }
    )

    private val _telemetry = MutableStateFlow(ClientSessionTelemetry())
    val telemetry: StateFlow<ClientSessionTelemetry> = _telemetry.asStateFlow()

    private val _logs = MutableStateFlow<List<String>>(emptyList())
    val logs: StateFlow<List<String>> = _logs.asStateFlow()

    @Volatile
    private var activeSocket: Socket? = null
    private val lifecycleMutex = Mutex()
    private val connectWakeSignal = Channel<Unit>(Channel.CONFLATED)
    @Volatile
    private var userManuallyPausedPolling = false
    private var connectionJob: Job? = null
    private var statsReporterJob: Job? = null
    private var latestDeviceSnapshotProvider: (() -> DeviceDiagnosticsSnapshot)? = null

    private val cachedCursorShapes = ConcurrentHashMap<Long, CursorShapePacket>()

    @Volatile
    private var latestCursorState: CursorStatePacket? = null

    @Volatile
    private var cursorOverlaySink: CursorOverlaySink? = null

    @Volatile
    private var surfaceLayoutWidthPx: Int = 0

    @Volatile
    private var surfaceLayoutHeightPx: Int = 0

    fun updateSurfaceLayoutSize(widthPx: Int, heightPx: Int) {
        surfaceLayoutWidthPx = widthPx
        surfaceLayoutHeightPx = heightPx
    }

    interface CursorOverlaySink {
        fun onCursorShape(packet: CursorShapePacket)
        fun onCursorState(packet: CursorStatePacket)
        fun onCursorReset()
    }

    fun attachCursorOverlaySink(sink: CursorOverlaySink?) {
        cursorOverlaySink = sink
        if (sink != null) {
            cachedCursorShapes.values.forEach { sink.onCursorShape(it) }
            latestCursorState?.let { sink.onCursorState(it) }
        }
    }

    private val videoDecoder = H264SurfaceDecoder(
        onRequestKeyframe = { reason, lastFrameId ->
            requestKeyframeFromHost(reason, lastFrameId)
        },
        onDecoderError = { code, message ->
            sendStreamErrorToHost(code, message)
        },
        onLog = { msg ->
            appendLog(msg)
        },
        onFirstFrameRendered = { _, _ ->
            sendImmediateStatsSnapshot()
        }
    )

    fun attachVideoSurface(surface: Surface) {
        videoDecoder.attachSurface(surface)
    }

    fun detachVideoSurface(surface: Surface?) {
        videoDecoder.detachSurface(surface)
    }

    fun manualRequestKeyframe() {
        requestKeyframeFromHost("User requested resync", 0L, throttle = false)
    }

    fun startAutoConnect(userRequested: Boolean = false, snapshotProvider: () -> DeviceDiagnosticsSnapshot) {
        latestDeviceSnapshotProvider = snapshotProvider
        if (userRequested) {
            userManuallyPausedPolling = false
        }
        connectWakeSignal.trySend(Unit)
        scope.launch {
            lifecycleMutex.withLock {
                if (userManuallyPausedPolling) return@withLock
                if (connectionJob?.isActive == true) {
                    connectWakeSignal.trySend(Unit)
                    return@withLock
                }
                connectionJob = launchAutoConnectWorker(snapshotProvider)
            }
        }
    }

    /**
     * Đánh thức tức thì vòng lặp kết nối (0 ms delay) khi Windows Host vừa mở tunnel USB và gửi singleTop poke
     * hoặc khi người dùng bấm "Kiểm tra lại kết nối". Không tạo coroutine trùng lặp.
     */
    fun triggerImmediateConnectAttempt(snapshotProvider: () -> DeviceDiagnosticsSnapshot) {
        userManuallyPausedPolling = false
        latestDeviceSnapshotProvider = snapshotProvider
        connectWakeSignal.trySend(Unit)
        scope.launch {
            lifecycleMutex.withLock {
                if (connectionJob?.isActive != true) {
                    connectionJob = launchAutoConnectWorker(snapshotProvider)
                } else {
                    connectWakeSignal.trySend(Unit)
                }
            }
        }
    }

    /**
     * Được gọi trong `Activity.onResume()` để đảm bảo sau mọi thao tác Home / Recent Apps / khóa màn hình / kéo bảng thông báo:
     * - Nếu phiên kết nối đã dừng ở `onStop()`, khởi chạy lại vòng lặp kết nối ngay lập tức (sau khi `stopSession` hoàn tất).
     * - Nếu socket vẫn đang giữ kết nối qua `onPause -> onResume`, yêu cầu `TouchInputController` đồng bộ lại quyền điều khiển và thế hệ màn hình từ Windows Host.
     */
    fun ensureConnectedAndResyncOnResume(snapshotProvider: () -> DeviceDiagnosticsSnapshot) {
        latestDeviceSnapshotProvider = snapshotProvider
        connectWakeSignal.trySend(Unit)
        scope.launch {
            lifecycleMutex.withLock {
                if (userManuallyPausedPolling) return@withLock
                val activeConn = connectionJob?.isActive == true
                if (!activeConn) {
                    connectionJob = launchAutoConnectWorker(snapshotProvider)
                } else if (_telemetry.value.state == ClientConnectionState.CONNECTED) {
                    touchInputController.onForegroundResumed()
                } else {
                    connectWakeSignal.trySend(Unit)
                }
            }
        }
    }

    private fun launchAutoConnectWorker(snapshotProvider: () -> DeviceDiagnosticsSnapshot): Job {
        return scope.launch {
            val backoffScheduleMs = longArrayOf(250L, 500L, 1000L, 2000L, 4000L)
            var attempt = 0

            // Task 06C (BUG-03): Duy trì tự động dò có backoff mượt (tối đa 4s/lần, 0% busy-wait, 0% spam log)
            // suốt thời gian ứng dụng đang ở foreground để bất cứ lúc nào người dùng bấm "Kết nối USB" trên Windows
            // (dù mở Android trước hay sau), hai thiết bị đều tự kết nối hoàn tất mà KHÔNG cần chạm nút trên tablet!
            while (isActive && !userManuallyPausedPolling) {
                // Xả tín hiệu wake tồn đọng trước khi bắt đầu lượt kết nối mới
                while (connectWakeSignal.tryReceive().isSuccess) { /* drain */ }

                attempt++
                updateTelemetry {
                    it.copy(
                        state = ClientConnectionState.WAITING_FOR_USB_TUNNEL,
                        isStreamingVideo = false,
                        reconnectAttempt = attempt,
                        statusMessage = "Đang tự động chờ kết nối USB từ Windows Host (127.0.0.1:$port)..."
                    )
                }

                val connectedOnce = runSingleSession(snapshotProvider())
                if (!isActive || userManuallyPausedPolling) break

                // Đảm bảo xóa sạch decoder & ẩn frame cũ ngay khi phiên vừa rớt
                videoDecoder.stopAll()
                resetIndependentCursorState()

                if (connectedOnce) {
                    attempt = 0
                    updateTelemetry {
                        it.copy(
                            state = ClientConnectionState.WAITING_FOR_USB_TUNNEL,
                            isStreamingVideo = false,
                            statusMessage = "Phiên USB vừa kết thúc — Đang tự động chờ kết nối lại..."
                        )
                    }
                }

                val backoffIdx = (attempt - 1).coerceIn(0, backoffScheduleMs.lastIndex)
                val backoffMs = backoffScheduleMs[backoffIdx]
                // Chờ theo backoff nhưng thức dậy TỨC THÌ (0 ms) nếu nhận tín hiệu poke từ Windows Host hoặc onResume!
                withTimeoutOrNull(backoffMs) {
                    connectWakeSignal.receive()
                }
                if (connectWakeSignal.isEmpty) {
                    // Nếu vừa được đánh thức bởi poke, reset nhịp backoff về nhanh (250ms) cho vài lượt kế tiếp
                } else {
                    attempt = 0
                }
            }

            if (isActive && userManuallyPausedPolling) {
                videoDecoder.stopAll()
                resetIndependentCursorState()
                updateTelemetry {
                    it.copy(
                        state = ClientConnectionState.DISCONNECTED,
                        isStreamingVideo = false,
                        statusMessage = "Đã ngắt kết nối theo yêu cầu. Bấm 'Kết nối USB' trên PC hoặc 'Kiểm tra lại kết nối' để nối lại."
                    )
                }
            }
        }
    }

    fun stopSession(userInitiated: Boolean = true) {
        if (userInitiated) {
            userManuallyPausedPolling = true
        } else {
            // Khi Activity.onStop() (tắt màn hình / sang background), dừng socket tiết kiệm pin nhưng giữ cờ để onStart/onResume tự nối lại ngay!
            userManuallyPausedPolling = false
        }
        scope.launch {
            lifecycleMutex.withLock {
                statsReporterJob?.cancel()
                statsReporterJob = null
                touchInputController.onSessionDisconnected()
                videoDecoder.stopAll()
                resetIndependentCursorState()

                val sock = activeSocket
                if (userInitiated && sock != null && sock.isConnected && !sock.isClosed) {
                    try {
                        val discJson = JSONObject().put("reason", "Người dùng ngắt kết nối trên Android")
                        synchronized(writeLock) {
                            WireProtocol.writeJsonFrame(
                                sock.getOutputStream(),
                                WireMessageType.DISCONNECT,
                                nextId(),
                                discJson
                            )
                        }
                    } catch (_: Exception) {
                    }
                }
                closeSocketQuietly()
                connectionJob?.cancelAndJoin()
                connectionJob = null

                updateTelemetry {
                    it.copy(
                        state = ClientConnectionState.DISCONNECTED,
                        isStreamingVideo = false,
                        sessionId = "—",
                        statusMessage = "Đã ngắt kết nối và giải phóng MediaCodec & Socket."
                    )
                }
                appendLog("Đã dừng phiên kết nối USB Loopback.")
            }
        }
    }

    fun sendManualPing() {
        scope.launch {
            val sock = activeSocket ?: return@launch
            if (sock.isClosed || _telemetry.value.state != ClientConnectionState.CONNECTED) return@launch
            try {
                val tsBytes = ByteArray(8)
                val nowNano = System.nanoTime()
                for (i in 0..7) {
                    tsBytes[i] = ((nowNano ushr ((7 - i) * 8)) and 0xFF).toByte()
                }
                synchronized(writeLock) {
                    WireProtocol.writeFrame(sock.getOutputStream(), WireMessageType.PING, nextId(), tsBytes)
                }
            } catch (ex: Exception) {
                appendLog("Lỗi gửi Ping: ${ex.message}")
            }
        }
    }

    private fun sendRawFrameThreadSafe(type: WireMessageType, payload: ByteArray) {
        val sock = activeSocket ?: return
        if (sock.isClosed || !sock.isConnected || _telemetry.value.state != ClientConnectionState.CONNECTED) return
        try {
            synchronized(writeLock) {
                WireProtocol.writeFrame(sock.getOutputStream(), type, nextId(), payload)
            }
        } catch (_: Exception) {
        }
    }

    private fun sendJsonFrameThreadSafe(type: WireMessageType, json: JSONObject) {
        val sock = activeSocket ?: return
        if (sock.isClosed || !sock.isConnected || _telemetry.value.state != ClientConnectionState.CONNECTED) return
        try {
            synchronized(writeLock) {
                WireProtocol.writeJsonFrame(sock.getOutputStream(), type, nextId(), json)
            }
        } catch (_: Exception) {
        }
    }

    private fun requestKeyframeFromHost(reason: String, lastFrameId: Long, throttle: Boolean = true) {
        val now = System.currentTimeMillis()
        if (throttle && now - lastKeyframeReqMs < 350L) return
        lastKeyframeReqMs = now

        scope.launch {
            val sock = activeSocket ?: return@launch
            if (sock.isClosed || _telemetry.value.state != ClientConnectionState.CONNECTED) return@launch
            try {
                val json = JSONObject()
                    .put("sessionId", _telemetry.value.sessionId)
                    .put("reason", reason)
                    .put("lastDecodedFrameId", lastFrameId)
                synchronized(writeLock) {
                    WireProtocol.writeJsonFrame(sock.getOutputStream(), WireMessageType.REQUEST_KEYFRAME, nextId(), json)
                }
            } catch (_: Exception) {
            }
        }
    }

    private fun sendStreamErrorToHost(code: String, message: String) {
        scope.launch {
            val sock = activeSocket ?: return@launch
            if (sock.isClosed || _telemetry.value.state != ClientConnectionState.CONNECTED) return@launch
            try {
                val json = JSONObject()
                    .put("sessionId", _telemetry.value.sessionId)
                    .put("code", code)
                    .put("message", message)
                    .put("fatal", false)
                synchronized(writeLock) {
                    WireProtocol.writeJsonFrame(sock.getOutputStream(), WireMessageType.STREAM_ERROR, nextId(), json)
                }
            } catch (_: Exception) {
            }
        }
    }

    private fun sendImmediateStatsSnapshot() {
        scope.launch {
            val sock = activeSocket ?: return@launch
            if (sock.isClosed || _telemetry.value.state != ClientConnectionState.CONNECTED || !_telemetry.value.isStreamingVideo) return@launch
            val sessionId = _telemetry.value.sessionId
            val metrics = videoDecoder.sampleMetrics()
            val pssMb = (Debug.getPss() / 1024.0)
            val devSnap = latestDeviceSnapshotProvider?.invoke()
            try {
                val statsJson = JSONObject()
                    .put("sessionId", sessionId)
                    .put("receivedFps", metrics.receivedFps.coerceAtLeast(1.0))
                    .put("decodedFps", metrics.decodedFps.coerceAtLeast(1.0))
                    .put("renderedFps", metrics.renderedFps.coerceAtLeast(1.0))
                    .put("decoderName", metrics.decoderName)
                    .put("isHardwareDecoder", metrics.isHardwareDecoder)
                    .put("averageDecodeMs", metrics.averageDecodeMs)
                    .put("queueDepth", metrics.queueDepth)
                    .put("droppedFrames", metrics.droppedFrames)
                    .put("appMemoryMb", pssMb)
                    .put("batteryPercent", devSnap?.batteryPercent ?: -1)
                    .put("batteryTempCelsius", devSnap?.batteryTempCelsius?.toDouble() ?: 0.0)
                    .put("frameIntervalP95Ms", metrics.frameIntervalP95Ms)
                    .put("displayRefreshHz", devSnap?.refreshRateHz?.toDouble() ?: 60.0)
                    .put("decodedCropWidth", metrics.decodedCropWidth)
                    .put("decodedCropHeight", metrics.decodedCropHeight)
                    .put("decodedBufferWidth", metrics.decodedBufferWidth)
                    .put("decodedBufferHeight", metrics.decodedBufferHeight)
                    .put("surfaceLayoutWidthPx", surfaceLayoutWidthPx)
                    .put("surfaceLayoutHeightPx", surfaceLayoutHeightPx)
                synchronized(writeLock) {
                    WireProtocol.writeJsonFrame(sock.getOutputStream(), WireMessageType.STREAM_STATS, nextId(), statsJson)
                }
            } catch (_: Exception) {
            }
        }
    }

    private fun startPeriodicStatsReporter(sessionId: String) {
        statsReporterJob?.cancel()
        statsReporterJob = scope.launch {
            while (isActive && _telemetry.value.state == ClientConnectionState.CONNECTED) {
                delay(1000L)
                if (!_telemetry.value.isStreamingVideo) continue

                val metrics = videoDecoder.sampleMetrics()
                val pssMb = (Debug.getPss() / 1024.0)
                val devSnap = latestDeviceSnapshotProvider?.invoke()
                val batPct = devSnap?.batteryPercent ?: -1
                val batTemp = devSnap?.batteryTempCelsius?.toDouble() ?: 0.0
                val refreshHz = devSnap?.refreshRateHz?.toDouble() ?: 60.0

                updateTelemetry {
                    it.copy(
                        decoderMetrics = metrics,
                        appMemoryMb = pssMb
                    )
                }

                val sock = activeSocket
                if (sock != null && !sock.isClosed) {
                    try {
                        val statsJson = JSONObject()
                            .put("sessionId", sessionId)
                            .put("receivedFps", metrics.receivedFps)
                            .put("decodedFps", metrics.decodedFps)
                            .put("renderedFps", metrics.renderedFps)
                            .put("decoderName", metrics.decoderName)
                            .put("isHardwareDecoder", metrics.isHardwareDecoder)
                            .put("averageDecodeMs", metrics.averageDecodeMs)
                            .put("queueDepth", metrics.queueDepth)
                            .put("droppedFrames", metrics.droppedFrames)
                            .put("appMemoryMb", pssMb)
                            .put("batteryPercent", batPct)
                            .put("batteryTempCelsius", batTemp)
                            .put("frameIntervalP95Ms", metrics.frameIntervalP95Ms)
                            .put("displayRefreshHz", refreshHz)
                            .put("decodedCropWidth", metrics.decodedCropWidth)
                            .put("decodedCropHeight", metrics.decodedCropHeight)
                            .put("decodedBufferWidth", metrics.decodedBufferWidth)
                            .put("decodedBufferHeight", metrics.decodedBufferHeight)
                            .put("surfaceLayoutWidthPx", surfaceLayoutWidthPx)
                            .put("surfaceLayoutHeightPx", surfaceLayoutHeightPx)

                        synchronized(writeLock) {
                            WireProtocol.writeJsonFrame(sock.getOutputStream(), WireMessageType.STREAM_STATS, nextId(), statsJson)
                        }
                    } catch (_: Exception) {
                    }
                }
            }
        }
    }

    private fun runSingleSession(snapshot: DeviceDiagnosticsSnapshot): Boolean {
        var handshakeCompleted = false
        val socket = Socket()
        try {
            socket.tcpNoDelay = true
            socket.receiveBufferSize = 256 * 1024
            socket.sendBufferSize = 128 * 1024
            socket.connect(InetSocketAddress(WireProtocol.LOOPBACK_HOST, port), 2000)
            socket.soTimeout = 0
            activeSocket = socket

            updateTelemetry {
                it.copy(
                    state = ClientConnectionState.HANDSHAKING,
                    statusMessage = "Đã mở socket 127.0.0.1:$port, đang xác thực HELLO..."
                )
            }

            val input = BufferedInputStream(socket.getInputStream(), 128 * 1024)
            val output = BufferedOutputStream(socket.getOutputStream(), 32 * 1024)

            val nonceHex = WireProtocol.generateNonceHex()
            val authTag = WireProtocol.computeSessionProofHex(nonceHex, "AndroidClient", "CLIENT_HELLO")
            val helloJson = JSONObject()
                .put("appName", "WiredScreen Android Client")
                .put("appVersion", "0.7.0")
                .put("role", "AndroidClient")
                .put("protocolId", WireProtocol.PROTOCOL_IDENTIFIER)
                .put("nonceHex", nonceHex)
                .put("authTagHex", authTag)

            synchronized(writeLock) {
                WireProtocol.writeJsonFrame(output, WireMessageType.HELLO, nextId(), helloJson)
            }

            socket.soTimeout = 6000
            val ackFrame = WireProtocol.readFrame(input)
                ?: throw IOException("Windows Host đóng kết nối khi đang chờ HELLO_ACK")

            if (ackFrame.type != WireMessageType.HELLO_ACK) {
                throw IOException("Phản hồi không phải HELLO_ACK: ${ackFrame.type}")
            }

            val ackJson = JSONObject(ackFrame.payloadUtf8())
            val accepted = ackJson.optBoolean("accepted", false)
            val sessionId = ackJson.optString("sessionId", "")
            val echoedNonce = ackJson.optString("clientNonceEchoHex", "")
            val hostProof = ackJson.optString("authProofHex", "")
            val selectedProfile = ackJson.optString("selectedProfileId", "TAB_A9_TARGET")

            val expectedHostProof = WireProtocol.computeSessionProofHex(nonceHex, sessionId, "HOST_ACK")
            if (!accepted || !echoedNonce.equals(nonceHex, ignoreCase = true) || !hostProof.equals(expectedHostProof, ignoreCase = true)) {
                throw IOException("Xác thực chữ ký phiên từ Host không hợp lệ.")
            }

            socket.soTimeout = 0
            handshakeCompleted = true
            appendLog("Handshake thành công! Session=$sessionId | Profile=$selectedProfile")

            updateTelemetry {
                it.copy(
                    state = ClientConnectionState.CONNECTED,
                    sessionId = sessionId,
                    activeProfileId = selectedProfile,
                    isStreamingVideo = false,
                    reconnectAttempt = 0,
                    statusMessage = "Đã kết nối với Windows Host — Sẵn sàng nhận hình ảnh qua USB"
                )
            }

            val devInfoJson = JSONObject()
                .put("role", "AndroidClient")
                .put("deviceName", snapshot.model)
                .put("manufacturer", snapshot.manufacturer)
                .put("osVersion", snapshot.androidVersion)
                .put("apiOrBuild", snapshot.apiLevel)
                .put("architecture", snapshot.primaryAbi)
                .put("screenWidth", snapshot.landscapeWidthPx)
                .put("screenHeight", snapshot.landscapeHeightPx)
                .put("densityDpi", snapshot.densityDpi)
                .put("refreshRateHz", snapshot.refreshRateHz.toDouble())
                .put("nativeWidth", snapshot.nativeWidth)
                .put("nativeHeight", snapshot.nativeHeight)
                .put("supportedRefreshRates", org.json.JSONArray(snapshot.supportedRefreshRates))

            val caps = snapshot.codecSummary
            val capsJson = JSONObject()
                .put("role", "AndroidClient")
                .put("h264Codecs", WireProtocol.listToJsonArray(caps.hardwareDecoders.ifEmpty { caps.decoderNames }))
                .put("supportsHardwareH264", caps.supportsHardwareH264)
                .put("supportsLowLatency", caps.supportsLowLatencyFeature)
                .put("maxSupportedWidth", caps.maxSupportedWidth)
                .put("maxSupportedHeight", caps.maxSupportedHeight)
                .put("maxSupportedFps", caps.maxSupportedFps)
                .put("h264HardwareModes", org.json.JSONArray(caps.hardwareModes.map {
                    JSONObject().put("width", it.width).put("height", it.height).put("fps", it.fps)
                }))

            synchronized(writeLock) {
                WireProtocol.writeJsonFrame(output, WireMessageType.DEVICE_INFO, nextId(), devInfoJson)
                WireProtocol.writeJsonFrame(output, WireMessageType.CAPABILITIES, nextId(), capsJson)
            }

            touchInputController.onSessionAuthenticated(sessionId)
            startPeriodicStatsReporter(sessionId)

            while (true) {
                val frame = WireProtocol.readFrame(input) ?: break
                handleIncomingFrame(frame, output)
            }
        } catch (ex: Exception) {
            if (handshakeCompleted) {
                appendLog("Mất kết nối USB với Windows Host: ${ex.message}")
            }
        } finally {
            statsReporterJob?.cancel()
            statsReporterJob = null
            touchInputController.onSessionDisconnected()
            videoDecoder.stopAll()
            resetIndependentCursorState()
            closeSocketQuietly()
        }

        return handshakeCompleted
    }

    private fun handleIncomingFrame(frame: WireFrame, output: OutputStream) {
        when (frame.type) {
            WireMessageType.DEVICE_INFO -> {
                val json = JSONObject(frame.payloadUtf8())
                val hostName = json.optString("deviceName", "Windows PC")
                val hostOs = json.optString("osVersion", "Windows")
                updateTelemetry { it.copy(hostDeviceName = "$hostName ($hostOs)") }
            }

            WireMessageType.CAPABILITIES -> Unit

            WireMessageType.PING -> {
                synchronized(writeLock) {
                    WireProtocol.writeFrame(output, WireMessageType.PONG, frame.messageId, frame.payload)
                }
            }

            WireMessageType.PONG -> {
                if (frame.payload.size >= 8) {
                    var sentNano = 0L
                    for (i in 0..7) {
                        sentNano = (sentNano shl 8) or (frame.payload[i].toLong() and 0xFFL)
                    }
                    val rttMs = (System.nanoTime() - sentNano) / 1_000_000.0
                    updateTelemetry { it.copy(lastPingRttMs = rttMs) }
                }
            }

            WireMessageType.STREAM_CONFIG -> {
                val j = JSONObject(frame.payloadUtf8())
                val w = j.optInt("width", 1340)
                val h = j.optInt("height", 800)
                val cfg = RemoteStreamConfig(
                    sessionId = j.optString("sessionId", ""),
                    streamGeneration = j.optLong("streamGeneration", 1L),
                    width = w,
                    height = h,
                    codedWidth = j.optInt("codedWidth", w),
                    codedHeight = j.optInt("codedHeight", h),
                    fps = j.optInt("fps", 60),
                    bitrateBps = j.optInt("bitrateBps", 15_000_000),
                    hostEncoderName = j.optString("encoderName", "H.264"),
                    hostIsHardwareEncoder = j.optBoolean("isHardwareEncoder", true),
                    sourceKind = j.optString("sourceKind", ""),
                    sourceName = j.optString("sourceName", "Windows Display"),
                    sourceWidth = j.optInt("sourceWidth", w),
                    sourceHeight = j.optInt("sourceHeight", h)
                )
                videoDecoder.updateStreamConfig(cfg)
                touchInputController.onDisplayGeometryUpdated(
                    displayGeneration = cfg.streamGeneration,
                    streamW = cfg.width,
                    streamH = cfg.height,
                    srcW = cfg.sourceWidth,
                    srcH = cfg.sourceHeight
                )
                appendLog("Nhận cấu hình Video: ${cfg.width}x${cfg.height} (Nguồn ${cfg.sourceWidth}x${cfg.sourceHeight}) @ ${cfg.fps}fps (${cfg.hostEncoderName}) từ '${cfg.sourceName}'.")
                updateTelemetry {
                    it.copy(
                        streamWidth = cfg.width,
                        streamHeight = cfg.height,
                        sourceWidth = cfg.sourceWidth,
                        sourceHeight = cfg.sourceHeight,
                        streamFps = cfg.fps,
                        hostEncoderName = "${cfg.hostEncoderName} (${if (cfg.hostIsHardwareEncoder) "HW" else "SW"})",
                        streamSourceName = cfg.sourceName
                    )
                }
            }

            WireMessageType.STREAM_START -> {
                appendLog("Bắt đầu phiên hiển thị Video trực tiếp.")
                updateTelemetry {
                    it.copy(
                        isStreamingVideo = true,
                        statusMessage = "Đang hiển thị luồng hình ảnh trực tiếp từ Windows"
                    )
                }
            }

            WireMessageType.STREAM_STOP -> {
                val reason = runCatching { JSONObject(frame.payloadUtf8()).optString("reason") }.getOrDefault("")
                appendLog("Windows dừng phát hình: $reason")
                touchInputController.onHostInputResetReceived("Stream stopped: $reason")
                videoDecoder.stopAll()
                resetIndependentCursorState()
                updateTelemetry {
                    it.copy(
                        isStreamingVideo = false,
                        statusMessage = "Đã dừng phát hình — Sẵn sàng chờ luồng video tiếp theo"
                    )
                }
            }

            WireMessageType.INPUT_CAPABILITIES -> Unit

            WireMessageType.DISPLAY_GEOMETRY -> {
                val j = JSONObject(frame.payloadUtf8())
                val gen = j.optLong("displayGeneration", 1L)
                val stW = j.optInt("streamWidth", _telemetry.value.streamWidth)
                val stH = j.optInt("streamHeight", _telemetry.value.streamHeight)
                val srW = j.optInt("sourceWidth", _telemetry.value.sourceWidth)
                val srH = j.optInt("sourceHeight", _telemetry.value.sourceHeight)
                touchInputController.onDisplayGeometryUpdated(gen, stW, stH, srW, srH)
            }

            WireMessageType.INPUT_ENABLE -> {
                val j = JSONObject(frame.payloadUtf8())
                val mode = j.optString("activeMode", "DirectTouch")
                val reason = j.optString("reason", "")
                touchInputController.onHostInputPermissionReceived(true, mode, reason)
                appendLog("[Input] Windows Host đã CHO PHÉP điều khiển từ tablet ($mode).")
            }

            WireMessageType.INPUT_DISABLE -> {
                val j = JSONObject(frame.payloadUtf8())
                val mode = j.optString("activeMode", "ViewOnly")
                val reason = j.optString("reason", "")
                touchInputController.onHostInputPermissionReceived(false, mode, reason)
                appendLog("[Input] Windows Host đang KHÓA điều khiển từ tablet ($reason).")
            }

            WireMessageType.INPUT_MODE_CHANGED -> {
                val j = JSONObject(frame.payloadUtf8())
                val mode = j.optString("mode", "ViewOnly")
                val allowed = j.optBoolean("hostInputAllowed", false)
                touchInputController.onHostModeChangedReceived(mode, allowed)
                appendLog("[Input] Đồng bộ chế độ điều khiển: $mode (Allowed=$allowed).")
            }

            WireMessageType.INPUT_STATE_RESET -> {
                val reason = runCatching { JSONObject(frame.payloadUtf8()).optString("reason") }.getOrDefault("")
                touchInputController.onHostInputResetReceived(reason)
            }

            WireMessageType.INPUT_ERROR -> {
                val msg = runCatching { JSONObject(frame.payloadUtf8()).optString("message") }.getOrDefault("")
                appendLog("[Input Error] $msg")
            }

            WireMessageType.CURSOR_SHAPE -> {
                if (frame.payload.size >= WireProtocol.CURSOR_SHAPE_HEADER_SIZE) {
                    val shape = WireProtocol.readCursorShapePacket(frame.payload)
                    if (cachedCursorShapes.size > 24) {
                        cachedCursorShapes.clear()
                    }
                    cachedCursorShapes[shape.shapeId] = shape
                    cursorOverlaySink?.onCursorShape(shape)
                }
            }

            WireMessageType.CURSOR_STATE -> {
                if (frame.payload.size >= WireProtocol.CURSOR_STATE_SIZE) {
                    val state = WireProtocol.readCursorStatePacket(frame.payload)
                    latestCursorState = state
                    cursorOverlaySink?.onCursorState(state)
                }
            }

            WireMessageType.VIDEO_CONFIG -> {
                if (frame.payload.size > WireProtocol.VIDEO_SUBHEADER_SIZE) {
                    val csdLen = frame.payload.size - WireProtocol.VIDEO_SUBHEADER_SIZE
                    videoDecoder.updateCodecConfig(frame.payload, WireProtocol.VIDEO_SUBHEADER_SIZE, csdLen)
                }
            }

            WireMessageType.VIDEO_FRAME -> {
                if (frame.payload.size > WireProtocol.VIDEO_SUBHEADER_SIZE) {
                    val vh = WireProtocol.readVideoBinaryHeader(frame.payload)
                    val isKey = (frame.flags and VideoFrameFlags.KEYFRAME) != 0
                    val dataLen = frame.payload.size - WireProtocol.VIDEO_SUBHEADER_SIZE
                    videoDecoder.enqueueVideoFrame(
                        frameId = vh.frameId,
                        ptsUs = vh.presentationTimestampUs,
                        isKeyframe = isKey,
                        payloadBuffer = frame.payload,
                        offset = WireProtocol.VIDEO_SUBHEADER_SIZE,
                        length = dataLen
                    )
                }
            }

            WireMessageType.TEST_DATA -> {
                val startNs = System.nanoTime()
                val verify = WireProtocol.verifySyntheticTestPayload(frame.payload)
                val procUs = (System.nanoTime() - startNs) / 1000L

                val resultJson = JSONObject()
                    .put("correlatedMessageId", frame.messageId)
                    .put("receivedBytes", frame.payload.size)
                    .put("computedCrc32", verify.actualCrc32)
                    .put("integrityValid", verify.isValid)
                    .put("processingTimeUs", procUs)
                    .put("requestEchoBack", false)

                synchronized(writeLock) {
                    WireProtocol.writeJsonFrame(output, WireMessageType.TEST_RESULT, frame.messageId, resultJson)
                    if (verify.echoRequested) {
                        val reverseData = WireProtocol.buildSyntheticTestPayload(
                            totalBytes = frame.payload.size,
                            seed = frame.messageId xor 0x5A5AA5A5L,
                            requestEchoBack = false
                        )
                        WireProtocol.writeFrame(output, WireMessageType.TEST_DATA, nextId(), reverseData)
                    }
                }

                updateTelemetry {
                    it.copy(
                        packetsReceived = it.packetsReceived + 1,
                        bytesVerified = it.bytesVerified + frame.payload.size,
                        crcErrors = it.crcErrors + if (verify.isValid) 0 else 1
                    )
                }
            }

            WireMessageType.TEST_RESULT -> Unit

            WireMessageType.DISCONNECT -> {
                val reason = runCatching { JSONObject(frame.payloadUtf8()).optString("reason") }.getOrDefault("")
                appendLog("Windows Host đóng phiên kết nối: $reason")
                videoDecoder.stopAll()
                resetIndependentCursorState()
                closeSocketQuietly()
            }

            WireMessageType.ERROR -> {
                val msg = runCatching { JSONObject(frame.payloadUtf8()).optString("message") }.getOrDefault("")
                appendLog("Lỗi từ Windows Host: $msg")
            }

            else -> Unit
        }
    }

    private fun closeSocketQuietly() {
        try {
            activeSocket?.close()
        } catch (_: Exception) {
        }
        activeSocket = null
    }

    private fun resetIndependentCursorState() {
        latestCursorState = null
        cursorOverlaySink?.onCursorReset()
    }

    private fun nextId(): Long = msgIdCounter.getAndIncrement()

    private fun updateTelemetry(reducer: (ClientSessionTelemetry) -> ClientSessionTelemetry) {
        _telemetry.value = reducer(_telemetry.value)
    }

    private fun appendLog(message: String) {
        val ts = java.text.SimpleDateFormat("HH:mm:ss.SSS", java.util.Locale.US).format(java.util.Date())
        val current = _logs.value
        val next = (current + "[$ts] $message").takeLast(150)
        _logs.value = next
    }
}
