package com.wiredscreen.client

import android.graphics.Color as AndroidColor
import android.content.res.Configuration
import android.os.Build
import android.os.Bundle
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.WindowManager
import android.widget.FrameLayout
import kotlin.math.abs
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.wiredscreen.client.diagnostics.DeviceDiagnosticsCollector
import com.wiredscreen.client.diagnostics.DeviceDiagnosticsSnapshot
import com.wiredscreen.client.input.InputMode
import com.wiredscreen.client.protocol.CursorShapePacket
import com.wiredscreen.client.protocol.CursorStatePacket
import com.wiredscreen.client.transport.ClientConnectionState
import com.wiredscreen.client.transport.ClientSessionTelemetry
import com.wiredscreen.client.transport.UsbLoopbackClient
import com.wiredscreen.client.ui.CursorOverlayView
import kotlinx.coroutines.delay

class MainActivity : ComponentActivity() {

    private lateinit var usbClient: UsbLoopbackClient
    private lateinit var initialSnapshot: DeviceDiagnosticsSnapshot

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        initialSnapshot = DeviceDiagnosticsCollector.collect(applicationContext)
        usbClient = UsbLoopbackClient(applicationContext)

        setContent {
            val scheme = darkColorScheme(
                primary = Color(0xFF3B82F6),
                background = Color(0xFF111418),
                surface = Color(0xFF181C22),
                onBackground = Color(0xFFE6EAF0),
                onSurface = Color(0xFFE6EAF0)
            )

            MaterialTheme(colorScheme = scheme) {
                WiredScreenRoot(
                    snapshotProvider = { DeviceDiagnosticsCollector.collect(applicationContext) },
                    initialSnapshot = initialSnapshot,
                    usbClient = usbClient,
                    onStreamingFullscreenChanged = { fullscreen ->
                        runOnUiThread {
                            updateWindowFlagsForStreaming(fullscreen)
                        }
                    },
                    onToggleAppWindow60Hz = { prefer60Hz ->
                        runOnUiThread {
                            applyPreferred60HzWindowMode(prefer60Hz)
                        }
                    },
                    supports60HzWindowMode = hasDistinct60HzDisplayMode()
                )
            }
        }
    }

    private fun hasDistinct60HzDisplayMode(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return false
        val modes = windowManager.defaultDisplay?.supportedModes ?: return false
        val has60 = modes.any { abs(it.refreshRate - 60f) <= 1.2f }
        val hasHigher = modes.any { it.refreshRate > 65f }
        return has60 && hasHigher
    }

    private fun applyPreferred60HzWindowMode(prefer60Hz: Boolean) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return
        val display = windowManager.defaultDisplay ?: return
        val currentMode = display.mode ?: return
        val attrs = window.attributes
        if (!prefer60Hz) {
            attrs.preferredDisplayModeId = 0
            window.attributes = attrs
            return
        }
        val mode60 = display.supportedModes.firstOrNull {
            it.physicalWidth == currentMode.physicalWidth &&
                it.physicalHeight == currentMode.physicalHeight &&
                abs(it.refreshRate - 60f) <= 1.2f
        }
        if (mode60 != null) {
            attrs.preferredDisplayModeId = mode60.modeId
            window.attributes = attrs
        }
    }

    private fun updateWindowFlagsForStreaming(isStreaming: Boolean) {
        val controller = WindowCompat.getInsetsController(window, window.decorView)
        if (isStreaming) {
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            controller.systemBarsBehavior =
                WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            controller.hide(WindowInsetsCompat.Type.systemBars())
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            applyPreferred60HzWindowMode(false)
            controller.show(WindowInsetsCompat.Type.systemBars())
        }
    }

    override fun onStart() {
        super.onStart()
        usbClient.startAutoConnect { DeviceDiagnosticsCollector.collect(applicationContext) }
    }

    override fun onPause() {
        usbClient.touchInputController.cancelAllLocalInput(
            sendNetworkReset = true,
            reason = "Android app paused"
        )
        super.onPause()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        usbClient.touchInputController.cancelAllLocalInput(
            sendNetworkReset = true,
            reason = "Android configuration/orientation changed"
        )
    }

    override fun onStop() {
        updateWindowFlagsForStreaming(false)
        usbClient.stopSession(userInitiated = false)
        super.onStop()
    }

    override fun onDestroy() {
        usbClient.touchInputController.close()
        super.onDestroy()
    }
}

private enum class ClientTab {
    CONNECTION,
    DIAGNOSTICS
}

@Composable
private fun WiredScreenRoot(
    snapshotProvider: () -> DeviceDiagnosticsSnapshot,
    initialSnapshot: DeviceDiagnosticsSnapshot,
    usbClient: UsbLoopbackClient,
    onStreamingFullscreenChanged: (Boolean) -> Unit,
    onToggleAppWindow60Hz: (Boolean) -> Unit,
    supports60HzWindowMode: Boolean
) {
    var showSplash by remember { mutableStateOf(true) }
    var activeTab by remember { mutableStateOf(ClientTab.CONNECTION) }
    var snapshot by remember { mutableStateOf(initialSnapshot) }

    val telemetry by usbClient.telemetry.collectAsState()
    val logs by usbClient.logs.collectAsState()

    val isLiveVideoActive = telemetry.state == ClientConnectionState.CONNECTED && telemetry.isStreamingVideo

    LaunchedEffect(Unit) {
        delay(450)
        showSplash = false
    }

    LaunchedEffect(isLiveVideoActive) {
        onStreamingFullscreenChanged(isLiveVideoActive)
    }

    Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        when {
            showSplash -> SplashView()

            // CHẾ ĐỘ STREAMING TOÀN MÀN HÌNH:
            // Không có thanh toolbar cố định che hình; tự động hủy SurfaceView ngay khi ngắt kết nối hoặc Stop Streaming để không bao giờ treo ở frame cũ.
            isLiveVideoActive -> FullscreenLiveVideoView(
                telemetry = telemetry,
                usbClient = usbClient,
                supports60HzWindowMode = supports60HzWindowMode,
                onToggleAppWindow60Hz = onToggleAppWindow60Hz
            )

            else -> {
                Column(modifier = Modifier.fillMaxSize().padding(14.dp)) {
                    TopHeaderBar(
                        snapshot = snapshot,
                        telemetry = telemetry,
                        activeTab = activeTab,
                        onSelectTab = {
                            if (it == ClientTab.DIAGNOSTICS) {
                                snapshot = snapshotProvider()
                            }
                            activeTab = it
                        }
                    )

                    Spacer(modifier = Modifier.height(10.dp))

                    Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
                        when (activeTab) {
                            ClientTab.CONNECTION -> ConnectionDashboardView(
                                snapshot = snapshot,
                                telemetry = telemetry,
                                logs = logs,
                                onReconnect = {
                                    snapshot = snapshotProvider()
                                    usbClient.startAutoConnect(snapshotProvider)
                                },
                                onDisconnect = { usbClient.stopSession(userInitiated = true) },
                                onPing = { usbClient.sendManualPing() }
                            )

                            ClientTab.DIAGNOSTICS -> DiagnosticsScreenView(
                                snapshot = snapshot,
                                onRefreshDiagnostics = { snapshot = snapshotProvider() }
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun FullscreenLiveVideoView(
    telemetry: ClientSessionTelemetry,
    usbClient: UsbLoopbackClient,
    supports60HzWindowMode: Boolean,
    onToggleAppWindow60Hz: (Boolean) -> Unit
) {
    var showFloatingPanel by remember { mutableStateOf(false) }
    var showPerfOverlay by remember { mutableStateOf(false) }
    var prefer60HzWindow by remember { mutableStateOf(false) }
    val inputState by usbClient.touchInputController.state.collectAsState()

    // Ngay khi mở bảng menu nổi "≡", hủy mọi điểm chạm đang giữ để không bao giờ kẹt hay xuyên qua lớp điều khiển!
    LaunchedEffect(showFloatingPanel) {
        if (showFloatingPanel) {
            usbClient.touchInputController.cancelAllLocalInput(
                sendNetworkReset = true,
                reason = "Opened floating menu"
            )
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            usbClient.touchInputController.cancelAllLocalInput(
                sendNetworkReset = true,
                reason = "Exited fullscreen live video view"
            )
            usbClient.attachCursorOverlaySink(null)
            usbClient.detachVideoSurface(null)
        }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
    ) {
        // Giữ nguyên tỷ lệ hình ảnh (Aspect-Ratio Fit), căn giữa trên nền đen, tuyệt đối không kéo méo chữ/hình và không crop nội dung desktop
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = Alignment.Center
        ) {
            val streamW = telemetry.streamWidth.coerceAtLeast(1)
            val streamH = telemetry.streamHeight.coerceAtLeast(1)
            val videoAspect = streamW.toFloat() / streamH.toFloat()
            val containerAspect = maxWidth.value / maxHeight.value.coerceAtLeast(1f)

            val boxWidth = if (containerAspect > videoAspect) {
                maxHeight * videoAspect
            } else {
                maxWidth
            }
            val boxHeight = if (containerAspect > videoAspect) {
                maxHeight
            } else {
                maxWidth / videoAspect
            }

            AndroidView(
                modifier = Modifier.size(boxWidth, boxHeight),
                factory = { ctx ->
                    FrameLayout(ctx).apply {
                        val surfaceView = SurfaceView(ctx).apply {
                            setBackgroundColor(AndroidColor.TRANSPARENT)
                            holder.addCallback(object : SurfaceHolder.Callback {
                                override fun surfaceCreated(holder: SurfaceHolder) {
                                    usbClient.attachVideoSurface(holder.surface)
                                }

                                override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                                    usbClient.attachVideoSurface(holder.surface)
                                }

                                override fun surfaceDestroyed(holder: SurfaceHolder) {
                                    usbClient.detachVideoSurface(holder.surface)
                                }
                            })
                        }

                        val cursorView = CursorOverlayView(ctx).apply {
                            updateGeometry(
                                streamW = telemetry.streamWidth,
                                streamH = telemetry.streamHeight,
                                srcW = telemetry.sourceWidth,
                                srcH = telemetry.sourceHeight
                            )
                        }

                        tag = cursorView

                        addView(
                            surfaceView,
                            FrameLayout.LayoutParams(
                                FrameLayout.LayoutParams.MATCH_PARENT,
                                FrameLayout.LayoutParams.MATCH_PARENT
                            )
                        )
                        addView(
                            cursorView,
                            FrameLayout.LayoutParams(
                                FrameLayout.LayoutParams.MATCH_PARENT,
                                FrameLayout.LayoutParams.MATCH_PARENT
                            )
                        )

                        setOnTouchListener { v, motionEvent ->
                            usbClient.touchInputController.handleSurfaceTouchEvent(
                                event = motionEvent,
                                viewWidth = v.width.toFloat(),
                                viewHeight = v.height.toFloat()
                            )
                        }

                        setOnHoverListener { v, hoverEvent ->
                            usbClient.touchInputController.handleSurfaceHoverEvent(
                                event = hoverEvent,
                                viewWidth = v.width.toFloat(),
                                viewHeight = v.height.toFloat()
                            )
                        }

                        usbClient.attachCursorOverlaySink(object : UsbLoopbackClient.CursorOverlaySink {
                            override fun onCursorShape(packet: CursorShapePacket) {
                                cursorView.applyCursorShape(packet)
                            }

                            override fun onCursorState(packet: CursorStatePacket) {
                                cursorView.applyCursorState(packet)
                            }

                            override fun onCursorReset() {
                                cursorView.clearCursor()
                            }
                        })
                    }
                },
                update = { container ->
                    (container.tag as? CursorOverlayView)?.updateGeometry(
                        streamW = telemetry.streamWidth,
                        streamH = telemetry.streamHeight,
                        srcW = telemetry.sourceWidth,
                        srcH = telemetry.sourceHeight
                    )
                }
            )
        }

        // Performance Overlay tùy chọn (mặc định tắt để không che màn hình)
        if (showPerfOverlay) {
            val dm = telemetry.decoderMetrics
            Column(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .padding(10.dp)
                    .background(Color(0xBF0F131A), RoundedCornerShape(6.dp))
                    .border(1.dp, Color(0xFF334155), RoundedCornerShape(6.dp))
                    .padding(10.dp)
            ) {
                Text(
                    text = "Luồng USB: ${telemetry.streamWidth}x${telemetry.streamHeight} @ ${telemetry.streamFps}fps",
                    color = Color(0xFF93C5FD),
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "FPS Nhận/Giải mã/Hiển thị: ${String.format("%.1f / %.1f / %.1f", dm.receivedFps, dm.decodedFps, dm.renderedFps)}",
                    color = Color(0xFF4ADE80),
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "Decoder: ${dm.decoderName} (${if (dm.isHardwareDecoder) "HW" else "SW"}) | ${String.format("%.2f ms", dm.averageDecodeMs)} | P95: ${String.format("%.1f ms", dm.frameIntervalP95Ms)}",
                    color = Color(0xFFE2E8F0),
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "Queue: ${dm.queueDepth} | Drop: ${dm.droppedFrames} | Ping RTT: ${telemetry.lastPingRttMs?.let { String.format("%.2f ms", it) } ?: "—"} | RAM: ${String.format("%.1f MB", telemetry.appMemoryMb)}",
                    color = Color(0xFFCBD5E1),
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "Input: ${inputState.effectiveMode.displayLabelVi} | Contacts: ${inputState.activeContactCount}${if (inputState.stylusDetected) " | S Pen" else ""}",
                    color = Color(0xFFFDE047),
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace
                )
            }
        }

        // Khi bảng menu nổi đang mở: phủ một lớp chắn trong suốt nuốt trọn mọi sự kiện chạm nền để KHÔNG BAO GIỜ xuyên qua xuống Windows,
        // đồng thời chạm ra ngoài bảng sẽ đóng nhanh menu!
        if (showFloatingPanel) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .pointerInput(Unit) {
                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            down.consume()
                            showFloatingPanel = false
                        }
                    }
            )
        }

        // Nút mở bảng điều khiển siêu gọn ở góc trên phải + nút thoát nhanh về Chỉ xem khi đang điều khiển
        Box(
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(10.dp)
        ) {
            if (!showFloatingPanel) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    if (inputState.effectiveMode != InputMode.VIEW_ONLY) {
                        Box(
                            modifier = Modifier
                                .background(Color(0x8815803D), RoundedCornerShape(14.dp))
                                .border(1.dp, Color(0x9922C55E), RoundedCornerShape(14.dp))
                                .clickable {
                                    usbClient.touchInputController.selectModeFromUser(InputMode.VIEW_ONLY)
                                }
                                .padding(horizontal = 9.dp, vertical = 5.dp)
                        ) {
                            Text(
                                text = "${inputState.effectiveMode.displayLabelVi} ✕",
                                fontSize = 11.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = Color(0xFFEFF6FF)
                            )
                        }
                    }

                    Box(
                        modifier = Modifier
                            .background(Color(0x661E293B), RoundedCornerShape(16.dp))
                            .border(1.dp, Color(0x66475569), RoundedCornerShape(16.dp))
                            .clickable { showFloatingPanel = true }
                            .padding(horizontal = 10.dp, vertical = 5.dp)
                    ) {
                        Text(text = "≡", fontSize = 14.sp, fontWeight = FontWeight.Bold, color = Color(0xCCFFFFFF))
                    }
                }
            } else {
                Column(
                    modifier = Modifier
                        .widthIn(min = 250.dp, max = 310.dp)
                        .background(Color(0xF2141922), RoundedCornerShape(8.dp))
                        .border(1.dp, Color(0xFF334155), RoundedCornerShape(8.dp))
                        .clickable(
                            interactionSource = remember { MutableInteractionSource() },
                            indication = null
                        ) { /* Chặn sự kiện chạm không xuyên qua khung menu */ }
                        .padding(12.dp)
                        .verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Text(
                        text = "Điều khiển WiredScreen (v0.6)",
                        fontWeight = FontWeight.Bold,
                        fontSize = 12.5.sp,
                        color = Color(0xFFF1F5F9)
                    )

                    Text(
                        text = "Chế độ điều khiển",
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 11.5.sp,
                        color = Color(0xFF93C5FD)
                    )
                    Text(
                        text = inputState.statusNotice,
                        fontSize = 10.5.sp,
                        color = if (inputState.hostPermissionAllowed && inputState.selectedMode != InputMode.VIEW_ONLY)
                            Color(0xFF86EFAC) else Color(0xFFFDE68A)
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp), modifier = Modifier.fillMaxWidth()) {
                        InputModeChip(
                            title = "Chỉ xem",
                            selected = inputState.selectedMode == InputMode.VIEW_ONLY,
                            modifier = Modifier.weight(1f)
                        ) {
                            usbClient.touchInputController.selectModeFromUser(InputMode.VIEW_ONLY)
                        }
                        InputModeChip(
                            title = "Cảm ứng trực tiếp",
                            selected = inputState.selectedMode == InputMode.DIRECT_TOUCH,
                            modifier = Modifier.weight(1.35f)
                        ) {
                            usbClient.touchInputController.selectModeFromUser(InputMode.DIRECT_TOUCH)
                        }
                    }

                    InputModeChip(
                        title = "Bàn di chuột (Trackpad)",
                        selected = inputState.selectedMode == InputMode.TRACKPAD,
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        usbClient.touchInputController.selectModeFromUser(InputMode.TRACKPAD)
                    }

                    if (inputState.selectedMode == InputMode.TRACKPAD) {
                        val tp = inputState.trackpadSettings
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .background(Color(0xFF0F131A), RoundedCornerShape(6.dp))
                                .border(1.dp, Color(0xFF283241), RoundedCornerShape(6.dp))
                                .padding(8.dp),
                            verticalArrangement = Arrangement.spacedBy(4.dp)
                        ) {
                            Text(
                                text = "Độ nhạy chuột: ${String.format("%.2fx", tp.mouseSensitivity)}",
                                fontSize = 10.8.sp,
                                color = Color(0xFFE2E8F0)
                            )
                            Slider(
                                value = tp.mouseSensitivity,
                                onValueChange = { v ->
                                    usbClient.touchInputController.updateTrackpadSettings { it.copy(mouseSensitivity = v) }
                                },
                                valueRange = 0.5f..2.5f
                            )

                            Text(
                                text = "Độ nhạy cuộn: ${String.format("%.2fx", tp.scrollSensitivity)}",
                                fontSize = 10.8.sp,
                                color = Color(0xFFE2E8F0)
                            )
                            Slider(
                                value = tp.scrollSensitivity,
                                onValueChange = { v ->
                                    usbClient.touchInputController.updateTrackpadSettings { it.copy(scrollSensitivity = v) }
                                },
                                valueRange = 0.5f..2.5f
                            )

                            OutlinedButton(
                                onClick = {
                                    usbClient.touchInputController.updateTrackpadSettings {
                                        it.copy(naturalScrolling = !it.naturalScrolling)
                                    }
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text(
                                    text = if (tp.naturalScrolling) "Đảo chiều cuộn: Tự nhiên (Bật)" else "Đảo chiều cuộn: Cổ điển (Tắt)",
                                    fontSize = 11.sp,
                                    color = Color(0xFFCBD5E1)
                                )
                            }
                        }
                    }

                    OutlinedButton(onClick = { showPerfOverlay = !showPerfOverlay }, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            text = if (showPerfOverlay) "Ẩn thông số hiệu năng" else "Hiện thông số hiệu năng",
                            fontSize = 11.5.sp,
                            color = Color(0xFFE2E8F0)
                        )
                    }
                    if (supports60HzWindowMode) {
                        OutlinedButton(
                            onClick = {
                                prefer60HzWindow = !prefer60HzWindow
                                onToggleAppWindow60Hz(prefer60HzWindow)
                            },
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = if (prefer60HzWindow) "Chế độ cửa sổ: Khóa 60Hz (Đang bật)" else "Khớp màn hình 60Hz (Mượt 60 FPS)",
                                fontSize = 11.5.sp,
                                color = Color(0xFF86EFAC)
                            )
                        }
                    }
                    OutlinedButton(onClick = { usbClient.manualRequestKeyframe() }, modifier = Modifier.fillMaxWidth()) {
                        Text("Làm mới khung hình (IDR)", fontSize = 11.5.sp, color = Color(0xFF93C5FD))
                    }
                    OutlinedButton(onClick = { usbClient.stopSession(userInitiated = true) }, modifier = Modifier.fillMaxWidth()) {
                        Text("Ngắt kết nối USB", fontSize = 11.5.sp, color = Color(0xFFFCA5A5))
                    }
                    Button(
                        onClick = { showFloatingPanel = false },
                        colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF334155)),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Thu gọn", fontSize = 11.5.sp)
                    }
                }
            }
        }
    }
}

@Composable
private fun InputModeChip(
    title: String,
    selected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    if (selected) {
        Button(
            onClick = onClick,
            modifier = modifier,
            colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2563EB))
        ) {
            Text(text = title, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
        }
    } else {
        OutlinedButton(onClick = onClick, modifier = modifier) {
            Text(text = title, fontSize = 11.sp, color = Color(0xFFE2E8F0))
        }
    }
}

@Composable
private fun SplashView() {
    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(
                text = "WiredScreen",
                fontSize = 26.sp,
                fontWeight = FontWeight.Bold,
                color = Color(0xFFE6EAF0)
            )
            Spacer(modifier = Modifier.height(6.dp))
            Text(
                text = "Màn hình mở rộng H.264 & cảm ứng độ trễ thấp qua cáp USB (v0.6.0)",
                fontSize = 13.sp,
                color = Color(0xFF9AA4B2)
            )
        }
    }
}

@Composable
private fun TopHeaderBar(
    snapshot: DeviceDiagnosticsSnapshot,
    telemetry: ClientSessionTelemetry,
    activeTab: ClientTab,
    onSelectTab: (ClientTab) -> Unit
) {
    val badgeColor = when (telemetry.state) {
        ClientConnectionState.CONNECTED -> Color(0xFF15803D)
        ClientConnectionState.HANDSHAKING, ClientConnectionState.WAITING_FOR_USB_TUNNEL -> Color(0xFFB45309)
        ClientConnectionState.ERROR -> Color(0xFFB91C1C)
        else -> Color(0xFF374151)
    }

    val stateLabel = when (telemetry.state) {
        ClientConnectionState.IDLE -> "Sẵn sàng"
        ClientConnectionState.WAITING_FOR_USB_TUNNEL -> "Đang chờ kết nối USB"
        ClientConnectionState.HANDSHAKING -> "Đang xác thực"
        ClientConnectionState.CONNECTED -> "Đã kết nối — Chờ phát hình"
        ClientConnectionState.DISCONNECTED -> "Đã ngắt kết nối"
        ClientConnectionState.ERROR -> "Lỗi kết nối"
    }

    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(Color(0xFF181C22))
            .border(1.dp, Color(0xFF2B323C))
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "WiredScreen Client",
                fontSize = 16.sp,
                fontWeight = FontWeight.Bold,
                color = Color(0xFFE6EAF0)
            )
            Spacer(modifier = Modifier.width(12.dp))
            Box(
                modifier = Modifier
                    .background(badgeColor)
                    .padding(horizontal = 10.dp, vertical = 4.dp)
            ) {
                Text(text = stateLabel, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = Color.White)
            }
            Spacer(modifier = Modifier.width(12.dp))
            Text(
                text = "${snapshot.manufacturer} ${snapshot.model} | ${snapshot.landscapeWidthPx}x${snapshot.landscapeHeightPx} @ ${snapshot.refreshRateHz.toInt()}Hz",
                fontSize = 12.sp,
                color = Color(0xFF9AA4B2)
            )
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            TabSwitchButton("Trạng thái USB", activeTab == ClientTab.CONNECTION) { onSelectTab(ClientTab.CONNECTION) }
            TabSwitchButton("Chẩn đoán Codec", activeTab == ClientTab.DIAGNOSTICS) { onSelectTab(ClientTab.DIAGNOSTICS) }
        }
    }
}

@Composable
private fun TabSwitchButton(title: String, selected: Boolean, onClick: () -> Unit) {
    if (selected) {
        Button(
            onClick = onClick,
            colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2563EB))
        ) {
            Text(text = title, fontSize = 12.sp)
        }
    } else {
        OutlinedButton(onClick = onClick) {
            Text(text = title, fontSize = 12.sp, color = Color(0xFFD0D7E2))
        }
    }
}

@Composable
private fun ConnectionDashboardView(
    snapshot: DeviceDiagnosticsSnapshot,
    telemetry: ClientSessionTelemetry,
    logs: List<String>,
    onReconnect: () -> Unit,
    onDisconnect: () -> Unit,
    onPing: () -> Unit
) {
    Row(modifier = Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(
            modifier = Modifier
                .weight(0.48f)
                .fillMaxHeight()
                .background(Color(0xFF181C22))
                .border(1.dp, Color(0xFF2B323C))
                .padding(14.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Text(
                text = if (telemetry.state == ClientConnectionState.CONNECTED)
                    "Đã kết nối Windows — Đang chờ bấm 'Bắt đầu phát hình' trên PC"
                else
                    "Trạng thái chờ kết nối cáp USB",
                fontWeight = FontWeight.Bold,
                fontSize = 14.sp
            )
            Text(telemetry.statusMessage, fontSize = 12.sp, color = Color(0xFF93C5FD))

            InfoLine("Thiết bị:", "${snapshot.manufacturer} ${snapshot.model} (Android ${snapshot.androidVersion}, API ${snapshot.apiLevel})")
            InfoLine("Độ phân giải màn hình:", "${snapshot.landscapeWidthPx} x ${snapshot.landscapeHeightPx} (${snapshot.densityDpi} dpi, ${snapshot.refreshRateHz.toInt()} Hz)")
            InfoLine(
                "H.264 Hardware Decoder:",
                if (snapshot.codecSummary.supportsHardwareH264)
                    "Sẵn sàng (${snapshot.codecSummary.hardwareDecoders.first()})"
                else
                    "Phần mềm dự phòng"
            )
            InfoLine("Máy chủ Windows:", telemetry.hostDeviceName)
            InfoLine("Mã phiên / Profile:", "${telemetry.sessionId} / ${telemetry.activeProfileId}")
            InfoLine(
                "Độ trễ Ping USB:",
                telemetry.lastPingRttMs?.let { String.format("%.2f ms", it) } ?: "Chưa đo"
            )

            Spacer(modifier = Modifier.height(6.dp))

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = onReconnect,
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2563EB))
                ) {
                    Text("Kiểm tra lại kết nối", fontSize = 12.sp)
                }

                if (telemetry.state == ClientConnectionState.CONNECTED) {
                    OutlinedButton(onClick = onPing) {
                        Text("Ping PC", fontSize = 12.sp, color = Color(0xFFE6EAF0))
                    }
                    OutlinedButton(onClick = onDisconnect) {
                        Text("Ngắt kết nối", fontSize = 12.sp, color = Color(0xFFFCA5A5))
                    }
                }
            }
        }

        Column(
            modifier = Modifier
                .weight(0.52f)
                .fillMaxHeight()
                .background(Color(0xFF181C22))
                .border(1.dp, Color(0xFF2B323C))
                .padding(14.dp)
        ) {
            Text("Nhật ký giao thức USB Loopback (127.0.0.1:38451)", fontWeight = FontWeight.Bold, fontSize = 14.sp)
            Spacer(modifier = Modifier.height(8.dp))
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(0xFF0E1116))
                    .border(1.dp, Color(0xFF242A33))
                    .padding(10.dp)
                    .verticalScroll(rememberScrollState())
            ) {
                if (logs.isEmpty()) {
                    Text("Chưa có sự kiện kết nối.", fontSize = 12.sp, color = Color(0xFF6B7280), fontFamily = FontFamily.Monospace)
                } else {
                    logs.forEach { line ->
                        Text(
                            text = line,
                            fontSize = 11.5.sp,
                            color = Color(0xFFD1D5DB),
                            fontFamily = FontFamily.Monospace,
                            modifier = Modifier.padding(vertical = 1.dp)
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun DiagnosticsScreenView(
    snapshot: DeviceDiagnosticsSnapshot,
    onRefreshDiagnostics: () -> Unit
) {
    val cs = snapshot.codecSummary
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color(0xFF181C22))
            .border(1.dp, Color(0xFF2B323C))
            .padding(16.dp)
            .verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text("Chẩn đoán phần cứng & MediaCodec H.264 thực tế", fontWeight = FontWeight.Bold, fontSize = 15.sp)
            OutlinedButton(onClick = onRefreshDiagnostics) {
                Text("Đọc lại thông số", fontSize = 12.sp, color = Color(0xFFE6EAF0))
            }
        }

        InfoLine("Model / Hãng sản xuất:", "${snapshot.model} / ${snapshot.manufacturer}")
        InfoLine("Hệ điều hành / Kiến trúc ABI:", "Android ${snapshot.androidVersion} (API ${snapshot.apiLevel}) | ${snapshot.primaryAbi}")
        InfoLine("Bộ nhớ RAM:", "Khả dụng ${snapshot.availableRamMb} MB / Tổng ${snapshot.totalRamMb} MB")
        InfoLine("Màn hình vật lý (Landscape):", "${snapshot.landscapeWidthPx} x ${snapshot.landscapeHeightPx} px | ${snapshot.densityDpi} dpi | ${snapshot.refreshRateHz} Hz")
        InfoLine("Pin & Cấp nguồn USB:", "${snapshot.batteryPercent}% | Sạc qua cổng USB PC: ${if (snapshot.isUsbCharging) "Có" else "Không"} | Nhiệt độ: ${snapshot.batteryTempCelsius} °C")
        InfoLine("Hỗ trợ USB Accessory (AOAP):", if (snapshot.supportsUsbAccessoryFeature) "Có công bố (android.hardware.usb.accessory)" else "Không công bố")
        InfoLine("Hardware H.264 Decoder:", if (cs.supportsHardwareH264) "Có (${cs.hardwareDecoders.joinToString(", ")})" else "Không phát hiện")
        InfoLine("Tất cả H.264 Decoders:", cs.decoderNames.joinToString(", "))
        InfoLine("Cờ Low-Latency Decoder (API 30+):", if (cs.supportsLowLatencyFeature) "Được hỗ trợ" else "Không công bố cờ chuẩn")
        InfoLine(
            "Khả năng giải mã mục tiêu 1340x800:",
            "30 FPS: ${if (cs.supportsTarget1340x800At30) "Hỗ trợ" else "Chưa xác nhận"} | 60 FPS: ${if (cs.supportsTarget1340x800At60) "Hỗ trợ" else "Chưa xác nhận"}"
        )
        InfoLine("Giới hạn khung hình tối đa của Codec:", "${cs.maxSupportedWidth} x ${cs.maxSupportedHeight} @ ${cs.maxSupportedFps} FPS")
    }
}

@Composable
private fun InfoLine(label: String, value: String) {
    Row(modifier = Modifier.fillMaxWidth()) {
        Text(
            text = label,
            modifier = Modifier.width(185.dp),
            fontSize = 12.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(0xFF9AA4B2)
        )
        Text(
            text = value,
            fontSize = 12.sp,
            color = Color(0xFFE6EAF0)
        )
    }
}
