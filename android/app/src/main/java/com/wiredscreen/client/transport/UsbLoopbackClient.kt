package com.wiredscreen.client.transport

import com.wiredscreen.client.diagnostics.DeviceDiagnosticsSnapshot
import com.wiredscreen.client.protocol.WireFrame
import com.wiredscreen.client.protocol.WireMessageType
import com.wiredscreen.client.protocol.WireProtocol
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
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
    val lastPingRttMs: Double? = null,
    val packetsReceived: Long = 0L,
    val bytesVerified: Long = 0L,
    val crcErrors: Long = 0L,
    val reconnectAttempt: Int = 0,
    val statusMessage: String = "Sẵn sàng chờ kết nối cáp USB từ Windows Host"
)

class UsbLoopbackClient(
    private val port: Int = WireProtocol.DEFAULT_LOOPBACK_PORT
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val msgIdCounter = AtomicLong(1L)
    private val writeLock = Any()

    private val _telemetry = MutableStateFlow(ClientSessionTelemetry())
    val telemetry: StateFlow<ClientSessionTelemetry> = _telemetry.asStateFlow()

    private val _logs = MutableStateFlow<List<String>>(emptyList())
    val logs: StateFlow<List<String>> = _logs.asStateFlow()

    @Volatile
    private var activeSocket: Socket? = null
    private var connectionJob: Job? = null

    fun startAutoConnect(snapshotProvider: () -> DeviceDiagnosticsSnapshot) {
        if (connectionJob?.isActive == true) return

        connectionJob = scope.launch {
            val maxReconnectAttempts = 12
            var attempt = 0

            while (isActive && attempt < maxReconnectAttempts) {
                attempt++
                updateTelemetry {
                    it.copy(
                        state = ClientConnectionState.WAITING_FOR_USB_TUNNEL,
                        reconnectAttempt = attempt,
                        statusMessage = "Đang dò ADB Reverse Tunnel tại 127.0.0.1:$port (Lần thử $attempt/$maxReconnectAttempts)..."
                    )
                }

                val connectedOnce = runSingleSession(snapshotProvider())
                if (!isActive) break

                if (connectedOnce) {
                    // Nếu vừa có phiên hợp lệ rồi bị ngắt, reset bộ đếm backoff
                    attempt = 0
                }

                val backoffMs = min(5000L, 1000L * (1L shl min(attempt, 3)))
                appendLog("Tạm chờ ${backoffMs}ms trước khi thử kết nối lại qua loopback USB...")
                delay(backoffMs)
            }

            if (isActive) {
                updateTelemetry {
                    it.copy(
                        state = ClientConnectionState.DISCONNECTED,
                        statusMessage = "Đã tạm dừng tự động dò sau $maxReconnectAttempts lần. Bấm 'Kiểm tra lại kết nối' sau khi mở Host trên PC."
                    )
                }
            }
        }
    }

    fun stopSession(userInitiated: Boolean = true) {
        scope.launch {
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
                    sessionId = "—",
                    statusMessage = "Đã ngắt kết nối và giải phóng tài nguyên socket."
                )
            }
            appendLog("Đã dừng phiên kết nối USB Loopback.")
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

    private fun runSingleSession(snapshot: DeviceDiagnosticsSnapshot): Boolean {
        var handshakeCompleted = false
        val socket = Socket()
        try {
            socket.tcpNoDelay = true
            socket.receiveBufferSize = 512 * 1024
            socket.sendBufferSize = 512 * 1024
            // Chỉ kết nối duy nhất tới 127.0.0.1 (Loopback qua ADB Reverse Tunnel)
            socket.connect(InetSocketAddress(WireProtocol.LOOPBACK_HOST, port), 2000)
            socket.soTimeout = 0
            activeSocket = socket

            updateTelemetry {
                it.copy(
                    state = ClientConnectionState.HANDSHAKING,
                    statusMessage = "Đã mở socket 127.0.0.1:$port, đang xác thực HELLO..."
                )
            }

            val input = socket.getInputStream()
            val output = socket.getOutputStream()

            val nonceHex = WireProtocol.generateNonceHex()
            val authTag = WireProtocol.computeSessionProofHex(nonceHex, "AndroidClient", "CLIENT_HELLO")
            val helloJson = JSONObject()
                .put("appName", "WiredScreen Android Client")
                .put("appVersion", "0.1.0")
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
                    reconnectAttempt = 0,
                    statusMessage = "Đã kết nối với Windows Host qua cáp USB (127.0.0.1:$port)"
                )
            }

            // Gửi thông tin máy tính bảng & năng lực MediaCodec H.264 sang Windows Host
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

            val caps = snapshot.codecSummary
            val capsJson = JSONObject()
                .put("role", "AndroidClient")
                .put("h264Codecs", WireProtocol.listToJsonArray(caps.hardwareDecoders.ifEmpty { caps.decoderNames }))
                .put("supportsHardwareH264", caps.supportsHardwareH264)
                .put("supportsLowLatency", caps.supportsLowLatencyFeature)
                .put("maxSupportedWidth", caps.maxSupportedWidth)
                .put("maxSupportedHeight", caps.maxSupportedHeight)
                .put("maxSupportedFps", caps.maxSupportedFps)

            synchronized(writeLock) {
                WireProtocol.writeJsonFrame(output, WireMessageType.DEVICE_INFO, nextId(), devInfoJson)
                WireProtocol.writeJsonFrame(output, WireMessageType.CAPABILITIES, nextId(), capsJson)
            }

            // Vòng lặp nhận gói tin từ Windows Host
            while (true) {
                val frame = WireProtocol.readFrame(input) ?: break
                handleIncomingFrame(frame, output)
            }
        } catch (ex: Exception) {
            if (handshakeCompleted) {
                appendLog("Mất kết nối USB với Windows Host: ${ex.message}")
            }
        } finally {
            closeSocketQuietly()
        }

        return handshakeCompleted
    }

    private fun handleIncomingFrame(frame: WireFrame, output: java.io.OutputStream) {
        when (frame.type) {
            WireMessageType.DEVICE_INFO -> {
                val json = JSONObject(frame.payloadUtf8())
                val hostName = json.optString("deviceName", "Windows PC")
                val hostOs = json.optString("osVersion", "Windows")
                appendLog("Nhận thông tin Host: $hostName ($hostOs)")
                updateTelemetry { it.copy(hostDeviceName = "$hostName ($hostOs)") }
            }

            WireMessageType.CAPABILITIES -> {
                appendLog("Đã đồng bộ năng lực mã hóa H.264 từ Windows Host.")
            }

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
                    appendLog(String.format("Ping/Pong RTT tới Windows Host: %.2f ms", rttMs))
                    updateTelemetry { it.copy(lastPingRttMs = rttMs) }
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

            WireMessageType.TEST_RESULT -> {
                // Xác nhận cho khối dữ liệu chiều Android -> Windows
            }

            WireMessageType.DISCONNECT -> {
                val reason = runCatching { JSONObject(frame.payloadUtf8()).optString("reason") }.getOrDefault("")
                appendLog("Windows Host đóng phiên kết nối: $reason")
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
