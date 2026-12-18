package com.wiredscreen.client.input

import android.content.Context
import android.content.pm.PackageManager
import android.view.MotionEvent
import com.wiredscreen.client.protocol.WireMessageType
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONObject

/**
 * Bộ điều phối toàn bộ vòng đời cảm ứng & cử chỉ trên máy tính bảng Android (Task 06 — `v0.6.0`):
 * - Mặc định luôn khởi tạo ở chế độ `VIEW_ONLY` (Chỉ xem — chạm không ảnh hưởng Windows).
 * - Đồng bộ hai chiều quyền điều khiển (`INPUT_ENABLE` / `INPUT_DISABLE`), chế độ (`INPUT_MODE_CHANGED`) và
 *   thế hệ màn hình (`DISPLAY_GEOMETRY` / `STREAM_CONFIG`) với Windows Host mà không cần dừng video hay kết nối lại USB.
 * - Khi người dùng mở menu nổi `"≡"` trên Android, lớp chắn UI chặn hoàn toàn sự kiện chạm để không bao giờ truyền xuyên qua xuống Windows.
 * - Khi chuyển sang Background / tắt màn hình / xoay hướng / đổi chế độ / ngắt cáp USB -> lập tức hủy mọi contact và nhả mọi trạng thái kéo chuột!
 */
class TouchInputController(
    context: Context,
    rawFrameWriter: (WireMessageType, ByteArray) -> Unit,
    jsonFrameWriter: (WireMessageType, JSONObject) -> Unit
) {
    private val appContext = context.applicationContext
    private val sender = TouchInputSender(rawFrameWriter, jsonFrameWriter)
    private val trackpadController = TrackpadController(appContext, sender)

    private val _state = MutableStateFlow(InputState())
    val state: StateFlow<InputState> = _state.asStateFlow()

    @Volatile
    private var currentSessionId: String = ""

    @Volatile
    private var streamWidth: Int = 1920

    @Volatile
    private var streamHeight: Int = 1080

    @Volatile
    private var sourceWidth: Int = 1920

    @Volatile
    private var sourceHeight: Int = 1080

    private val gestureProcessor = GestureProcessor(
        sender = sender,
        onStylusObserved = {
            if (!_state.value.stylusDetected) {
                _state.value = _state.value.copy(stylusDetected = true)
            }
        },
        onActiveContactCountChanged = { count ->
            if (_state.value.activeContactCount != count) {
                _state.value = _state.value.copy(activeContactCount = count)
            }
        }
    )

    fun onSessionAuthenticated(sessionId: String) {
        currentSessionId = sessionId
        sender.resetSessionSequence()
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)

        // Lần kết nối mới luôn mặc định về Chỉ xem cho tới khi Host gửi quyền và người dùng chọn chế độ
        _state.value = _state.value.copy(
            selectedMode = InputMode.VIEW_ONLY,
            hostPermissionAllowed = false,
            displayGeneration = 0L,
            activeContactCount = 0,
            statusNotice = "Chỉ xem (Bật 'Cho phép điều khiển từ tablet' trên PC để mở khóa)"
        )

        val pm = appContext.packageManager
        val maxPoints = when {
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN_MULTITOUCH_JAZZHAND) -> 10
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN_MULTITOUCH_DISTINCT) -> 5
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN) -> 2
            else -> 1
        }

        val modesJson = JSONArray()
            .put(InputMode.VIEW_ONLY.wireName)
            .put(InputMode.DIRECT_TOUCH.wireName)
            .put(InputMode.TRACKPAD.wireName)

        val capsJson = JSONObject()
            .put("sessionId", sessionId)
            .put("role", "AndroidClient")
            .put("maxTouchPoints", maxPoints)
            .put("supportsNativeTouchInjection", false)
            .put("supportsStylusHoverAndPressure", true)
            .put("supportsTrackpadRelativeMouse", true)
            .put("supportedModes", modesJson)

        sender.enqueueControlJson(WireMessageType.INPUT_CAPABILITIES, capsJson)
    }

    fun onDisplayGeometryUpdated(
        displayGeneration: Long,
        streamW: Int,
        streamH: Int,
        srcW: Int,
        srcH: Int
    ) {
        streamWidth = streamW.coerceAtLeast(2)
        streamHeight = streamH.coerceAtLeast(2)
        sourceWidth = if (srcW > 0) srcW else streamWidth
        sourceHeight = if (srcH > 0) srcH else streamHeight

        gestureProcessor.updateGeneration(displayGeneration)
        trackpadController.updateGeneration(displayGeneration)

        _state.value = _state.value.copy(displayGeneration = displayGeneration)
    }

    fun onHostInputPermissionReceived(allowed: Boolean, activeModeWire: String?, reason: String) {
        if (!allowed) {
            gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
            trackpadController.cancelActiveGesture(sendButtonRelease = false)
            sender.clearPendingMovesOnly()
        }

        val hostMode = InputMode.fromWireName(activeModeWire)
        val cur = _state.value
        val nextSelected = if (allowed) {
            if (hostMode != InputMode.VIEW_ONLY) hostMode
            else if (cur.selectedMode != InputMode.VIEW_ONLY) cur.selectedMode
            else InputMode.DIRECT_TOUCH
        } else {
            cur.selectedMode
        }

        val notice = if (allowed) {
            "Đang bật: ${nextSelected.displayLabelVi}"
        } else {
            if (reason.isNotBlank()) reason else "PC đang khóa quyền điều khiển (Chỉ xem)"
        }

        _state.value = cur.copy(
            hostPermissionAllowed = allowed,
            selectedMode = nextSelected,
            activeContactCount = if (allowed) cur.activeContactCount else 0,
            statusNotice = notice
        )
    }

    fun onHostModeChangedReceived(modeWire: String, hostAllowed: Boolean) {
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)
        sender.clearPendingMovesOnly()

        val newMode = InputMode.fromWireName(modeWire)
        val notice = if (!hostAllowed || newMode == InputMode.VIEW_ONLY) {
            if (!hostAllowed) "PC đang khóa quyền điều khiển (Chỉ xem)" else "Đang ở chế độ Chỉ xem"
        } else {
            "Đang bật: ${newMode.displayLabelVi}"
        }

        _state.value = _state.value.copy(
            selectedMode = newMode,
            hostPermissionAllowed = hostAllowed,
            activeContactCount = 0,
            statusNotice = notice
        )
    }

    fun onHostInputResetReceived(reason: String) {
        cancelAllLocalInput(sendNetworkReset = false, reason = reason)
    }

    fun selectModeFromUser(newMode: InputMode) {
        val cur = _state.value
        if (cur.selectedMode != newMode) {
            gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = true, reasonCode = 5)
            trackpadController.cancelActiveGesture(sendButtonRelease = true)
        }

        val notice = when {
            newMode == InputMode.VIEW_ONLY -> "Đang ở chế độ Chỉ xem (Chạm không gửi về PC)"
            !cur.hostPermissionAllowed -> "Đã chọn ${newMode.displayLabelVi} — Hãy tích 'Cho phép điều khiển từ tablet' trên PC!"
            else -> "Đang bật: ${newMode.displayLabelVi}"
        }

        _state.value = cur.copy(
            selectedMode = newMode,
            activeContactCount = 0,
            statusNotice = notice
        )

        if (currentSessionId.isNotEmpty()) {
            val reqJson = JSONObject()
                .put("sessionId", currentSessionId)
                .put("displayGeneration", cur.displayGeneration)
                .put("requestedByRole", "AndroidClient")
                .put("mode", newMode.wireName)
                .put("hostInputAllowed", cur.hostPermissionAllowed)
            sender.enqueueControlJson(WireMessageType.INPUT_MODE_CHANGED, reqJson)
        }
    }

    fun updateTrackpadSettings(updater: (TrackpadSettings) -> TrackpadSettings) {
        val next = updater(_state.value.trackpadSettings)
        trackpadController.updateSettings(next)
        _state.value = _state.value.copy(trackpadSettings = next)
    }

    fun handleSurfaceTouchEvent(event: MotionEvent, viewWidth: Float, viewHeight: Float): Boolean {
        val st = _state.value
        if (!st.hostPermissionAllowed || st.selectedMode == InputMode.VIEW_ONLY || st.displayGeneration <= 0L) {
            return false
        }

        return when (st.selectedMode) {
            InputMode.DIRECT_TOUCH -> gestureProcessor.onTouchEvent(
                event = event,
                viewWidth = viewWidth,
                viewHeight = viewHeight,
                streamWidth = streamWidth,
                streamHeight = streamHeight,
                sourceWidth = sourceWidth,
                sourceHeight = sourceHeight
            )
            InputMode.TRACKPAD -> trackpadController.onTouchEvent(event)
            InputMode.VIEW_ONLY -> false
        }
    }

    fun handleSurfaceHoverEvent(event: MotionEvent, viewWidth: Float, viewHeight: Float): Boolean {
        val st = _state.value
        if (!st.hostPermissionAllowed || st.selectedMode != InputMode.DIRECT_TOUCH || st.displayGeneration <= 0L) {
            return false
        }

        return gestureProcessor.onHoverEvent(
            event = event,
            viewWidth = viewWidth,
            viewHeight = viewHeight,
            streamWidth = streamWidth,
            streamHeight = streamHeight,
            sourceWidth = sourceWidth,
            sourceHeight = sourceHeight
        )
    }

    fun cancelAllLocalInput(sendNetworkReset: Boolean, reason: String) {
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = sendNetworkReset, reasonCode = 6)
        trackpadController.cancelActiveGesture(sendButtonRelease = sendNetworkReset)
        sender.clearPendingMovesOnly()

        if (sendNetworkReset && currentSessionId.isNotEmpty()) {
            val rstJson = JSONObject()
                .put("sessionId", currentSessionId)
                .put("displayGeneration", _state.value.displayGeneration)
                .put("reason", reason)
            sender.enqueueControlJson(WireMessageType.INPUT_STATE_RESET, rstJson)
        }
    }

    fun onSessionDisconnected() {
        currentSessionId = ""
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)
        sender.resetSessionSequence()
        _state.value = _state.value.copy(
            hostPermissionAllowed = false,
            displayGeneration = 0L,
            activeContactCount = 0,
            statusNotice = "Đã ngắt kết nối USB"
        )
    }

    fun close() {
        onSessionDisconnected()
        sender.close()
    }
}
