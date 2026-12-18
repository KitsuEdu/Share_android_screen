package com.wiredscreen.client

import android.graphics.Color as AndroidColor
import android.os.Bundle
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.wiredscreen.client.diagnostics.DeviceDiagnosticsCollector
import com.wiredscreen.client.diagnostics.DeviceDiagnosticsSnapshot
import com.wiredscreen.client.transport.ClientConnectionState
import com.wiredscreen.client.transport.ClientSessionTelemetry
import com.wiredscreen.client.transport.UsbLoopbackClient
import kotlinx.coroutines.delay

class MainActivity : ComponentActivity() {

    private lateinit var usbClient: UsbLoopbackClient
    private lateinit var initialSnapshot: DeviceDiagnosticsSnapshot

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        initialSnapshot = DeviceDiagnosticsCollector.collect(applicationContext)
        usbClient = UsbLoopbackClient()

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
                    onKeepScreenOnChanged = { keepOn ->
                        runOnUiThread {
                            if (keepOn) {
                                window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                            } else {
                                window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                            }
                        }
                    }
                )
            }
        }
    }

    override fun onStart() {
        super.onStart()
        usbClient.startAutoConnect { DeviceDiagnosticsCollector.collect(applicationContext) }
    }

    override fun onStop() {
        // Không chạy tác vụ ngầm liên tục khi ứng dụng bị đưa xuống nền hoặc tắt màn hình
        usbClient.stopSession(userInitiated = false)
        super.onStop()
    }
}

private enum class ClientTab {
    CONNECTION,
    DIAGNOSTICS,
    STAGE_PREVIEW
}

@Composable
private fun WiredScreenRoot(
    snapshotProvider: () -> DeviceDiagnosticsSnapshot,
    initialSnapshot: DeviceDiagnosticsSnapshot,
    usbClient: UsbLoopbackClient,
    onKeepScreenOnChanged: (Boolean) -> Unit
) {
    var showSplash by remember { mutableStateOf(true) }
    var activeTab by remember { mutableStateOf(ClientTab.CONNECTION) }
    var snapshot by remember { mutableStateOf(initialSnapshot) }

    val telemetry by usbClient.telemetry.collectAsState()
    val logs by usbClient.logs.collectAsState()

    LaunchedEffect(Unit) {
        delay(650)
        showSplash = false
    }

    LaunchedEffect(telemetry.state) {
        onKeepScreenOnChanged(telemetry.state == ClientConnectionState.CONNECTED)
    }

    Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        if (showSplash) {
            SplashView()
        } else {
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

                        ClientTab.STAGE_PREVIEW -> SurfaceStagePlaceholderView(
                            snapshot = snapshot,
                            telemetry = telemetry
                        )
                    }
                }
            }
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
                text = "Màn hình mở rộng độ trễ thấp qua cáp USB (v0.1)",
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
        ClientConnectionState.WAITING_FOR_USB_TUNNEL -> "Chờ USB Tunnel"
        ClientConnectionState.HANDSHAKING -> "Đang xác thực"
        ClientConnectionState.CONNECTED -> "Đã kết nối Windows"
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
            TabSwitchButton("Kết nối USB", activeTab == ClientTab.CONNECTION) { onSelectTab(ClientTab.CONNECTION) }
            TabSwitchButton("Chẩn đoán", activeTab == ClientTab.DIAGNOSTICS) { onSelectTab(ClientTab.DIAGNOSTICS) }
            TabSwitchButton("Khung SurfaceView", activeTab == ClientTab.STAGE_PREVIEW) { onSelectTab(ClientTab.STAGE_PREVIEW) }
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
        // Cột trái: Thông tin trạng thái thiết bị, decoder và kết nối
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
            Text("Trạng thái phiên kết nối USB", fontWeight = FontWeight.Bold, fontSize = 14.sp)
            Text(telemetry.statusMessage, fontSize = 12.sp, color = Color(0xFF93C5FD))

            InfoLine("Thiết bị:", "${snapshot.manufacturer} ${snapshot.model} (Android ${snapshot.androidVersion}, API ${snapshot.apiLevel})")
            InfoLine("Độ phân giải thực:", "${snapshot.landscapeWidthPx} x ${snapshot.landscapeHeightPx} (${snapshot.densityDpi} dpi, ${snapshot.refreshRateHz.toInt()} Hz)")
            InfoLine(
                "Trạng thái Decoder H.264:",
                if (snapshot.codecSummary.supportsHardwareH264)
                    "Phần cứng sẵn sàng (${snapshot.codecSummary.hardwareDecoders.first()})"
                else
                    "Phần mềm dự phòng"
            )
            InfoLine("Máy chủ Windows:", telemetry.hostDeviceName)
            InfoLine("Mã phiên / Profile:", "${telemetry.sessionId} / ${telemetry.activeProfileId}")
            InfoLine(
                "Độ trễ Ping USB:",
                telemetry.lastPingRttMs?.let { String.format("%.2f ms", it) } ?: "Chưa đo"
            )
            InfoLine(
                "Dữ liệu thử nghiệm:",
                "Đã nhận ${telemetry.packetsReceived} gói (${telemetry.bytesVerified / 1024} KB) | Lỗi CRC: ${telemetry.crcErrors}"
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

        // Cột phải: Nhật ký giao thức thời gian thực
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
private fun SurfaceStagePlaceholderView(
    snapshot: DeviceDiagnosticsSnapshot,
    telemetry: ClientSessionTelemetry
) {
    var surfaceReady by remember { mutableStateOf(false) }
    var surfaceDimensions by remember { mutableStateOf("Chưa khởi tạo") }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .border(1.dp, Color(0xFF2B323C))
    ) {
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { ctx ->
                SurfaceView(ctx).apply {
                    setBackgroundColor(AndroidColor.rgb(14, 17, 22))
                    holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) {
                            surfaceReady = true
                        }

                        override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                            surfaceReady = true
                            surfaceDimensions = "${width} x ${height} px"
                        }

                        override fun surfaceDestroyed(holder: SurfaceHolder) {
                            surfaceReady = false
                        }
                    })
                }
            }
        )

        Column(
            modifier = Modifier
                .align(Alignment.Center)
                .background(Color(0xCC181C22))
                .border(1.dp, Color(0xFF374151))
                .padding(18.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(
                text = "Khung hiển thị SurfaceView (Sẵn sàng cho Task 04 Video Streaming)",
                fontWeight = FontWeight.Bold,
                fontSize = 14.sp,
                color = Color(0xFFE6EAF0)
            )
            Spacer(modifier = Modifier.height(6.dp))
            Text(
                text = "Trạng thái SurfaceHolder: ${if (surfaceReady) "Sẵn sàng ($surfaceDimensions)" else "Đang khởi tạo"} | " +
                    "Decoder ưu tiên: ${snapshot.codecSummary.hardwareDecoders.firstOrNull() ?: "Software"}",
                fontSize = 12.sp,
                color = Color(0xFF9AA4B2)
            )
            Spacer(modifier = Modifier.height(4.dp))
            Text(
                text = "Trạng thái kết nối USB hiện tại: ${telemetry.state} (Task 01 chưa truyền hình ảnh màn hình)",
                fontSize = 12.sp,
                color = Color(0xFF93C5FD)
            )
        }
    }
}

@Composable
private fun InfoLine(label: String, value: String) {
    Row(modifier = Modifier.fillMaxWidth()) {
        Text(
            text = label,
            modifier = Modifier.width(175.dp),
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
