package com.wiredscreen.client

import android.content.Intent
import android.content.res.Configuration
import android.graphics.Color as AndroidColor
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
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
import androidx.compose.foundation.layout.systemBarsPadding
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
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventPass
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
import kotlin.math.abs

class MainActivity : ComponentActivity() {

    private lateinit var usbClient: UsbLoopbackClient
    private lateinit var initialSnapshot: DeviceDiagnosticsSnapshot

    @Volatile
    private var isStreamingFullscreenRequested: Boolean = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // Kích hoạt chế độ vẽ tràn viền (Edge-to-Edge) để khi streaming ẩn Status Bar & Navigation Bar sẽ không bị giật hoặc dư dải trống hệ thống
        WindowCompat.setDecorFitsSystemWindows(window, false)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            val lp = window.attributes
            lp.layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            window.attributes = lp
        }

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
                        isStreamingFullscreenRequested = fullscreen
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
            controller.hide(WindowInsetsCompat.Type.statusBars() or WindowInsetsCompat.Type.navigationBars())
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            applyPreferred60HzWindowMode(false)
            controller.show(WindowInsetsCompat.Type.statusBars() or WindowInsetsCompat.Type.navigationBars())
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        // Khi Windows Host nhấn "Kết nối USB" và gửi tín hiệu singleTop poke qua ADB, kết nối tức thì mà không cần bấm nút trên Android!
        usbClient.triggerImmediateConnectAttempt { DeviceDiagnosticsCollector.collect(applicationContext) }
    }

    override fun onStart() {
        super.onStart()
        usbClient.startAutoConnect { DeviceDiagnosticsCollector.collect(applicationContext) }
    }

    override fun onResume() {
        super.onResume()
        // Khôi phục Immersive Fullscreen và tự động đồng bộ lại kết nối + quyền điều khiển cảm ứng ngay khi quay lại ứng dụng (`BUG-01` & `BUG-03`)
        val currentlyStreaming = isStreamingFullscreenRequested ||
            (usbClient.telemetry.value.state == ClientConnectionState.CONNECTED && usbClient.telemetry.value.isStreamingVideo)
        if (currentlyStreaming) {
            updateWindowFlagsForStreaming(true)
        }
        usbClient.ensureConnectedAndResyncOnResume { DeviceDiagnosticsCollector.collect(applicationContext) }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            val currentlyStreaming = isStreamingFullscreenRequested ||
                (usbClient.telemetry.value.state == ClientConnectionState.CONNECTED && usbClient.telemetry.value.isStreamingVideo)
            if (currentlyStreaming) {
                updateWindowFlagsForStreaming(true)
            }
        }
    }

    override fun onPause() {
        // Giải phóng ngay lập tức mọi contact và nút chuột đang giữ khi rời khỏi foreground để Windows không bao giờ bị kẹt thao tác kéo thả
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

            // CHẾ ĐỘ STREAMING TOÀN MÀN HÌNH SẠCH 100% (Task 06A — BUG-01):
            // Mặc định không có bất kỳ nút nổi, badge, hamburger hay vùng overlay trong suốt nào trên màn hình.
            // Chạm đồng thời 3 ngón tay để mở Menu điều khiển ẩn (tự ẩn sau 5 giây không thao tác).
            isLiveVideoActive -> FullscreenLiveVideoView(
                telemetry = telemetry,
                usbClient = usbClient,
                supports60HzWindowMode = supports60HzWindowMode,
                onToggleAppWindow60Hz = onToggleAppWindow60Hz
            )

            else -> {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .systemBarsPadding()
                        .padding(14.dp)
                ) {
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
                                    usbClient.triggerImmediateConnectAttempt(snapshotProvider)
                                },
                                onDisconnect = { usbClient.stopSession(userInitiated = true) },
                                onPing = { usbClient.sendManualPing() }
                            )

                            ClientTab.DIAGNOSTICS -> DiagnosticsScreenView(
                                snapshot = snapshot,
                                usbClient = usbClient,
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
    var showHiddenMenu by remember { mutableStateOf(false) }
    var lastMenuInteractionTick by remember { mutableLongStateOf(0L) }
    var showPerfOverlay by remember { mutableStateOf(false) }
    var prefer60HzWindow by remember { mutableStateOf(false) }
    val inputState by usbClient.touchInputController.state.collectAsState()

    // Đăng ký callback mở Menu ẩn bằng cử chỉ chạm đồng thời 3 ngón tay
    DisposableEffect(usbClient) {
        usbClient.touchInputController.setOnHiddenMenuTriggeredListener {
            lastMenuInteractionTick = System.nanoTime()
            showHiddenMenu = true
        }
        onDispose {
            usbClient.touchInputController.setOnHiddenMenuTriggeredListener(null)
            usbClient.touchInputController.cancelAllLocalInput(
                sendNetworkReset = true,
                reason = "Exited fullscreen live video view"
            )
            usbClient.attachCursorOverlaySink(null)
            usbClient.detachVideoSurface(null)
        }
    }

    // Menu điều khiển ẩn tự động đóng sau đúng 5 giây không tương tác
    LaunchedEffect(showHiddenMenu, lastMenuInteractionTick) {
        if (showHiddenMenu) {
            delay(5000L)
            showHiddenMenu = false
        }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
    ) {
        // Căn chỉnh khung video theo đúng SỐ NGUYÊN PIXEL VẬT LÝ (Exact Physical-Pixel Aspect-Fit) thay vì toán học Dp số thực!
        // Tránh hoàn toàn sai số làm tròn 1 pixel (ví dụ 2303x1440 thay vì 2304x1440) khiến SurfaceFlinger kích hoạt bộ lọc Bilinear toàn màn hình.
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { ctx ->
                ExactPixelAspectFrameLayout(ctx) { laidOutW, laidOutH ->
                    usbClient.updateSurfaceLayoutSize(laidOutW, laidOutH)
                }.apply {
                    val innerVideoBox = FrameLayout(ctx).apply {
                        val surfaceView = SurfaceView(ctx).apply {
                            setBackgroundColor(AndroidColor.TRANSPARENT)
                            holder.addCallback(object : SurfaceHolder.Callback {
                                override fun surfaceCreated(holder: SurfaceHolder) {
                                    usbClient.attachVideoSurface(holder.surface)
                                }

                                override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                                    usbClient.updateSurfaceLayoutSize(width, height)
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

                    setTargetAspectSize(telemetry.streamWidth, telemetry.streamHeight)
                    tag = innerVideoBox
                    addView(
                        innerVideoBox,
                        FrameLayout.LayoutParams(
                            FrameLayout.LayoutParams.MATCH_PARENT,
                            FrameLayout.LayoutParams.MATCH_PARENT,
                            Gravity.CENTER
                        )
                    )
                }
            },
            update = { outer ->
                outer.setTargetAspectSize(telemetry.streamWidth, telemetry.streamHeight)
                val inner = outer.tag as? FrameLayout
                (inner?.tag as? CursorOverlayView)?.updateGeometry(
                    streamW = telemetry.streamWidth,
                    streamH = telemetry.streamHeight,
                    srcW = telemetry.sourceWidth,
                    srcH = telemetry.sourceHeight
                )
            }
        )

        // FPS / Performance Overlay tùy chọn — MẶC ĐỊNH TẮT HOÀN TOÀN (showPerfOverlay == false), chỉ hiện khi người dùng chủ động bật trong menu 3 ngón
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
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "FPS Nhận/Giải mã/Hiển thị: ${String.format("%.1f / %.1f / %.1f", dm.receivedFps, dm.decodedFps, dm.renderedFps)}",
                    color = Color(0xFF4ADE80),
                    fontSize = 10.5.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "Decoder: ${dm.decoderName} (${if (dm.isHardwareDecoder) "HW" else "SW"}) | ${String.format("%.2f ms", dm.averageDecodeMs)}",
                    color = Color(0xFFE2E8F0),
                    fontSize = 10.5.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "Chế độ: ${inputState.effectiveMode.displayLabelVi} | Điểm chạm: ${inputState.activeContactCount}",
                    color = Color(0xFFFDE047),
                    fontSize = 10.5.sp,
                    fontFamily = FontFamily.Monospace
                )
            }
        }

        // MENU ĐIỀU KHIỂN ẨN (chỉ render khi người dùng chạm đồng thời 3 ngón tay; khi đóng thì KHÔNG TỒN TẠI bất kỳ Box/Overlay nào trên cây UI!)
        if (showHiddenMenu) {
            val bumpInteraction = { lastMenuInteractionTick = System.nanoTime() }

            // Lớp chắn nền: chạm ra ngoài menu để đóng ngay và tuyệt đối không gửi thao tác xuyên qua xuống PC
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(0x55000000))
                    .pointerInput(Unit) {
                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            down.consume()
                            showHiddenMenu = false
                        }
                    },
                contentAlignment = Alignment.Center
            ) {
                Column(
                    modifier = Modifier
                        .widthIn(min = 300.dp, max = 380.dp)
                        .background(Color(0xF5141922), RoundedCornerShape(10.dp))
                        .border(1.dp, Color(0xFF334155), RoundedCornerShape(10.dp))
                        .pointerInput(Unit) {
                            // Ghi nhận mọi tương tác bên trong menu để reset bộ đếm tự ẩn 5 giây
                            awaitPointerEventScope {
                                while (true) {
                                    awaitPointerEvent(PointerEventPass.Initial)
                                    bumpInteraction()
                                }
                            }
                        }
                        .clickable(
                            interactionSource = remember { MutableInteractionSource() },
                            indication = null
                        ) { bumpInteraction() }
                        .padding(14.dp)
                        .verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(7.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = "Menu điều khiển ẩn",
                            fontWeight = FontWeight.Bold,
                            fontSize = 13.5.sp,
                            color = Color(0xFFF1F5F9)
                        )
                        Text(
                            text = "Tự ẩn sau 5 giây",
                            fontSize = 10.5.sp,
                            color = Color(0xFF94A3B8)
                        )
                    }

                    // Thông tin kết nối & độ phân giải
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(Color(0xFF0F131A), RoundedCornerShape(6.dp))
                            .border(1.dp, Color(0xFF283241), RoundedCornerShape(6.dp))
                            .padding(8.dp),
                        verticalArrangement = Arrangement.spacedBy(2.dp)
                    ) {
                        Text(
                            text = "Kết nối: Đã xác thực USB (${telemetry.hostDeviceName})",
                            fontSize = 11.sp,
                            color = Color(0xFF93C5FD)
                        )
                        Text(
                            text = "Độ phân giải: ${telemetry.streamWidth}x${telemetry.streamHeight} @ ${telemetry.streamFps}fps (Nguồn ${telemetry.sourceWidth}x${telemetry.sourceHeight})",
                            fontSize = 11.sp,
                            color = Color(0xFFCBD5E1)
                        )
                    }

                    // Chế độ điều khiển hiện tại & Tạm ngừng điều khiển (không bao giờ tự nâng quyền khi PC khóa Chỉ xem)
                    Text(
                        text = "Chế độ điều khiển: ${inputState.effectiveMode.displayLabelVi}",
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 12.sp,
                        color = if (inputState.effectiveMode != InputMode.VIEW_ONLY) Color(0xFF86EFAC) else Color(0xFFFDE68A)
                    )
                    Text(
                        text = inputState.statusNotice,
                        fontSize = 11.sp,
                        color = Color(0xFF94A3B8)
                    )

                    if (inputState.hostPermissionAllowed) {
                        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth()) {
                            InputModeChip(
                                title = "Tạm ngừng",
                                selected = inputState.selectedMode == InputMode.VIEW_ONLY,
                                modifier = Modifier.weight(1f)
                            ) {
                                bumpInteraction()
                                usbClient.touchInputController.selectModeFromUser(InputMode.VIEW_ONLY)
                            }
                            InputModeChip(
                                title = "Cảm ứng trực tiếp",
                                selected = inputState.selectedMode == InputMode.DIRECT_TOUCH,
                                modifier = Modifier.weight(1.35f)
                            ) {
                                bumpInteraction()
                                usbClient.touchInputController.selectModeFromUser(InputMode.DIRECT_TOUCH)
                            }
                        }

                        InputModeChip(
                            title = "Bàn di chuột",
                            selected = inputState.selectedMode == InputMode.TRACKPAD,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            bumpInteraction()
                            usbClient.touchInputController.selectModeFromUser(InputMode.TRACKPAD)
                        }
                    }

                    if (inputState.hostPermissionAllowed && inputState.selectedMode == InputMode.TRACKPAD) {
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
                                fontSize = 11.sp,
                                color = Color(0xFFE2E8F0)
                            )
                            Slider(
                                value = tp.mouseSensitivity,
                                onValueChange = { v ->
                                    bumpInteraction()
                                    usbClient.touchInputController.updateTrackpadSettings { it.copy(mouseSensitivity = v) }
                                },
                                valueRange = 0.5f..2.5f
                            )

                            Text(
                                text = "Độ nhạy cuộn: ${String.format("%.2fx", tp.scrollSensitivity)}",
                                fontSize = 11.sp,
                                color = Color(0xFFE2E8F0)
                            )
                            Slider(
                                value = tp.scrollSensitivity,
                                onValueChange = { v ->
                                    bumpInteraction()
                                    usbClient.touchInputController.updateTrackpadSettings { it.copy(scrollSensitivity = v) }
                                },
                                valueRange = 0.5f..2.5f
                            )

                            OutlinedButton(
                                onClick = {
                                    bumpInteraction()
                                    usbClient.touchInputController.updateTrackpadSettings {
                                        it.copy(naturalScrolling = !it.naturalScrolling)
                                    }
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text(
                                    text = if (tp.naturalScrolling) "Cuộn hai ngón: Tự nhiên (Đang bật)" else "Cuộn hai ngón: Cổ điển (Đang tắt)",
                                    fontSize = 11.sp,
                                    color = Color(0xFFCBD5E1)
                                )
                            }
                        }
                    }

                    OutlinedButton(
                        onClick = {
                            bumpInteraction()
                            showPerfOverlay = !showPerfOverlay
                        },
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = if (showPerfOverlay) "Tắt hiển thị FPS" else "Bật hiển thị FPS",
                            fontSize = 11.5.sp,
                            color = Color(0xFFE2E8F0)
                        )
                    }

                    if (supports60HzWindowMode) {
                        OutlinedButton(
                            onClick = {
                                bumpInteraction()
                                prefer60HzWindow = !prefer60HzWindow
                                onToggleAppWindow60Hz(prefer60HzWindow)
                            },
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = if (prefer60HzWindow) " Tần số màn hình: Khóa 60 Hz (Đang bật)" else "Khớp tần số màn hình 60 Hz",
                                fontSize = 11.5.sp,
                                color = Color(0xFF86EFAC)
                            )
                        }
                    }

                    OutlinedButton(
                        onClick = {
                            bumpInteraction()
                            usbClient.manualRequestKeyframe()
                        },
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Làm mới khung hình", fontSize = 11.5.sp, color = Color(0xFF93C5FD))
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = {
                                showHiddenMenu = false
                                usbClient.stopSession(userInitiated = true)
                            },
                            modifier = Modifier.weight(1f)
                        ) {
                            Text("Ngắt kết nối", fontSize = 11.5.sp, color = Color(0xFFFCA5A5))
                        }

                        Button(
                            onClick = { showHiddenMenu = false },
                            colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF334155)),
                            modifier = Modifier.weight(1f)
                        ) {
                            Text("Đóng menu", fontSize = 11.5.sp)
                        }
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
                text = "Màn hình mở rộng H.264 High Profile & cảm ứng độ trễ thấp qua cáp USB (v0.7.0)",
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
                text = "WiredScreen Client v0.7.0",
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
            TabSwitchButton("Chẩn đoán", activeTab == ClientTab.DIAGNOSTICS) { onSelectTab(ClientTab.DIAGNOSTICS) }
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
                    "Đã kết nối Windows — Chờ bấm 'Bắt đầu phát hình' trên PC"
                else
                    "Trạng thái chờ kết nối cáp USB",
                fontWeight = FontWeight.Bold,
                fontSize = 14.sp
            )
            Text(telemetry.statusMessage, fontSize = 12.sp, color = Color(0xFF93C5FD))

            // Hướng dẫn mở Menu ẩn một lần ngay tại màn hình chờ trước streaming (Yêu cầu BUG-01)
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(Color(0xFF111927), RoundedCornerShape(6.dp))
                    .border(1.dp, Color(0xFF1E3A8A), RoundedCornerShape(6.dp))
                    .padding(10.dp),
                verticalArrangement = Arrangement.spacedBy(3.dp)
            ) {
                Text(
                    text = "Chế độ toàn màn hình sạch 100%",
                    fontWeight = FontWeight.Bold,
                    fontSize = 12.sp,
                    color = Color(0xFF93C5FD)
                )
                Text(
                    text = "Khi đang phát hình, mọi nút nổi và thanh trạng thái được ẩn hoàn toàn để màn hình hiển thị nguyên bản. Chạm đồng thời 3 ngón tay vào màn hình bất kỳ lúc nào để mở Menu điều khiển.",
                    fontSize = 11.5.sp,
                    color = Color(0xFFD1D5DB)
                )
            }

            InfoLine("Thiết bị:", "${snapshot.manufacturer} ${snapshot.model} (Android ${snapshot.androidVersion}, API ${snapshot.apiLevel})")
            InfoLine("Độ phân giải màn hình:", "${snapshot.landscapeWidthPx} x ${snapshot.landscapeHeightPx} (${snapshot.densityDpi} dpi, ${snapshot.refreshRateHz.toInt()} Hz)")
            InfoLine(
                "Giải mã H.264 phần cứng:",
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

            Spacer(modifier = Modifier.height(4.dp))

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
    usbClient: UsbLoopbackClient,
    onRefreshDiagnostics: () -> Unit
) {
    val cs = snapshot.codecSummary
    val inputState by usbClient.touchInputController.state.collectAsState()
    val diag = inputState.diagnostics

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
            Text("Chẩn đoán phần cứng, Codec & Cảm ứng cục bộ", fontWeight = FontWeight.Bold, fontSize = 15.sp)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(
                    onClick = {
                        usbClient.touchInputController.isDiagnosticsEnabled = !diag.enabled
                    }
                ) {
                    Text(
                        text = if (diag.enabled) "Tắt chẩn đoán cảm ứng" else "Bật chẩn đoán cảm ứng",
                        fontSize = 12.sp,
                        color = if (diag.enabled) Color(0xFF86EFAC) else Color(0xFFE6EAF0)
                    )
                }
                OutlinedButton(onClick = onRefreshDiagnostics) {
                    Text("Đọc lại thông số", fontSize = 12.sp, color = Color(0xFFE6EAF0))
                }
            }
        }

        if (diag.enabled) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(Color(0xFF0E1116), RoundedCornerShape(6.dp))
                    .border(1.dp, Color(0xFF283241), RoundedCornerShape(6.dp))
                    .padding(10.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                Text("Bộ đếm chẩn đoán cảm ứng (Cục bộ — Không lưu tọa độ)", fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp, color = Color(0xFF93C5FD))
                InfoLine("Trạng thái phiên cảm ứng:", diag.sessionState)
                InfoLine("Sự kiện nhận / Đã gửi:", "${diag.touchEventsReceived} / ${diag.touchEventsSent}")
                InfoLine("Rơi sự kiện quan trọng / Hàng đợi:", "${diag.droppedCriticalEvents} / ${diag.inputQueueDepth}")
                InfoLine("Điểm chạm đang giữ / Phục hồi Resume:", "${inputState.activeContactCount} / ${diag.resumeRecoveryCount}")
                InfoLine("Thời gian xử lý trung bình:", String.format("%.1f µs", diag.averageProcessingUs))
            }
        }

        InfoLine("Model / Hãng sản xuất:", "${snapshot.model} / ${snapshot.manufacturer}")
        InfoLine("Hệ điều hành / Kiến trúc ABI:", "Android ${snapshot.androidVersion} (API ${snapshot.apiLevel}) | ${snapshot.primaryAbi}")
        InfoLine("Bộ nhớ RAM:", "Khả dụng ${snapshot.availableRamMb} MB / Tổng ${snapshot.totalRamMb} MB")
        InfoLine("Màn hình vật lý (Landscape):", "${snapshot.landscapeWidthPx} x ${snapshot.landscapeHeightPx} px | ${snapshot.densityDpi} dpi | ${snapshot.refreshRateHz} Hz")
        InfoLine("Pin & Cấp nguồn USB:", "${snapshot.batteryPercent}% | Sạc qua cổng USB PC: ${if (snapshot.isUsbCharging) "Có" else "Không"} | Nhiệt độ: ${snapshot.batteryTempCelsius} °C")
        InfoLine("Giải mã H.264 phần cứng:", if (cs.supportsHardwareH264) "Có (${cs.hardwareDecoders.joinToString(", ")})" else "Không phát hiện")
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
            modifier = Modifier.width(210.dp),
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

/**
 * Container đo kích thước con bằng đúng toán học số nguyên pixel vật lý (Integer Physical Pixels) thay vì Compose Dp float:
 * - Khi tỷ lệ luồng khớp tỷ lệ màn hình trong phạm vi <= 1 pixel (ví dụ luồng 2304x1440 hoặc 1920x1200/1280x800 16:10 trên màn 2304x1440 16:10),
 *   ép khớp chính xác `availW x availH` (`2304 x 1440`) để đạt Pixel-Perfect 1:1 Hardware Overlay Scanout khi phát 2304x1440!
 * - Khi khác tỷ lệ (ví dụ nguồn 16:9 1920x1080 trên màn 16:10 2304x1440 -> 2304x1296), căn giữa chính xác trên nền đen,
 *   và `innerVideoBox` chỉ bao đúng hình chữ nhật hiển thị thực tế nên tọa độ cảm ứng Direct Touch luôn khớp 100% không cần trừ letterbox kép!
 */
private class ExactPixelAspectFrameLayout(
    context: android.content.Context,
    private val onContentSizeMeasured: (Int, Int) -> Unit
) : FrameLayout(context) {
    private var videoW: Int = 1340
    private var videoH: Int = 800
    private var lastReportedW: Int = 0
    private var lastReportedH: Int = 0

    init {
        setBackgroundColor(AndroidColor.BLACK)
    }

    fun setTargetAspectSize(w: Int, h: Int) {
        val nw = w.coerceAtLeast(1)
        val nh = h.coerceAtLeast(1)
        if (nw != videoW || nh != videoH) {
            videoW = nw
            videoH = nh
            requestLayout()
        }
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val availW = MeasureSpec.getSize(widthMeasureSpec).coerceAtLeast(1)
        val availH = MeasureSpec.getSize(heightMeasureSpec).coerceAtLeast(1)

        var fitW = availW
        var fitH = ((availW.toLong() * videoH.toLong() + (videoW / 2)) / videoW.toLong()).toInt().coerceAtLeast(1)
        if (fitH > availH) {
            fitH = availH
            fitW = ((availH.toLong() * videoW.toLong() + (videoH / 2)) / videoH.toLong()).toInt().coerceAtLeast(1)
        }

        // Chống sai số làm tròn 1 px: nếu chênh lệch <= 1 px so với khung màn hình vật lý thì khớp tuyệt đối 100%
        if (abs(fitW - availW) <= 1) fitW = availW
        if (abs(fitH - availH) <= 1) fitH = availH

        for (i in 0 until childCount) {
            val child = getChildAt(i)
            if (child.visibility != View.GONE) {
                val childWSpec = MeasureSpec.makeMeasureSpec(fitW, MeasureSpec.EXACTLY)
                val childHSpec = MeasureSpec.makeMeasureSpec(fitH, MeasureSpec.EXACTLY)
                child.measure(childWSpec, childHSpec)
            }
        }

        setMeasuredDimension(availW, availH)
        if (fitW != lastReportedW || fitH != lastReportedH) {
            lastReportedW = fitW
            lastReportedH = fitH
            onContentSizeMeasured(fitW, fitH)
        }
    }
}
