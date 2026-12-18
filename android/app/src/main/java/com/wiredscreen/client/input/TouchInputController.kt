package com.wiredscreen.client.input

import android.content.Context
import android.content.pm.PackageManager
import android.view.MotionEvent
import android.view.ViewConfiguration
import com.wiredscreen.client.protocol.WireMessageType
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.atomic.AtomicLong

/**
 * Bộ điều phối toàn bộ vòng đời cảm ứng & cử chỉ trên máy tính bảng Android (Task 06A — `v0.6.1`):
 * - Tích hợp `SimultaneousThreeFingerDetector` nhận diện chạm 3 ngón đồng thời mở Menu điều khiển ẩn mà không thêm độ trễ cho 1–2 ngón;
 *   ngay khi kích hoạt 3 ngón, hủy sạch mọi contact đã kịp gửi về Windows (`TOUCH_CANCEL_ALL`) để không gây click nhầm!
 * - Sửa `BUG-03`: khi quay lại ứng dụng (`onForegroundResume`) mà phiên đã xác thực, tự động gửi lại `INPUT_CAPABILITIES`
 *   để Windows Host đồng bộ lại `DISPLAY_GEOMETRY` + `INPUT_ENABLE/INPUT_DISABLE` + `INPUT_MODE_CHANGED` ngay lập tức.
 * - Tích hợp bộ đếm chẩn đoán kỹ thuật cục bộ (mặc định tắt, không lưu lịch sử tọa độ chi tiết hay dữ liệu màn hình).
 */
class TouchInputController(
    context: Context,
    rawFrameWriter: (WireMessageType, ByteArray) -> Unit,
    jsonFrameWriter: (WireMessageType, JSONObject) -> Unit
) {
    private val appContext = context.applicationContext
    private val sender = TouchInputSender(rawFrameWriter, jsonFrameWriter)
    private val trackpadController = TrackpadController(appContext, sender)

    private val touchSlopPx = ViewConfiguration.get(appContext).scaledTouchSlop.toFloat().coerceAtLeast(8f)
    private val threeFingerDetector = SimultaneousThreeFingerDetector(
        maxPreMoveDistancePx = touchSlopPx * 1.75f,
        simultaneousWindowMs = 180L
    )

    private val _state = MutableStateFlow(InputState())
    val state: StateFlow<InputState> = _state.asStateFlow()

    @Volatile
    private var hiddenMenuOpenCallback: (() -> Unit)? = null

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

    private val touchEventsReceivedCounter = AtomicLong(0L)
    private val resumeRecoveryCounter = AtomicLong(0L)
    private val totalProcessingTimeNs = AtomicLong(0L)
    private val processedSamplesCounter = AtomicLong(0L)
    private var hadAuthenticatedSessionBefore: Boolean = false

    @Volatile
    var isDiagnosticsEnabled: Boolean = false
        set(value) {
            field = value
            refreshDiagnosticsInState()
        }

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

    fun setOnHiddenMenuTriggeredListener(listener: (() -> Unit)?) {
        hiddenMenuOpenCallback = listener
    }

    fun onSessionAuthenticated(sessionId: String) {
        if (hadAuthenticatedSessionBefore) {
            resumeRecoveryCounter.incrementAndGet()
        }
        hadAuthenticatedSessionBefore = true

        currentSessionId = sessionId
        sender.resetSessionSequence()
        threeFingerDetector.reset()
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)

        // Lần kết nối mới luôn mặc định về Chỉ xem cho tới khi Windows Host gửi quyền thực tế xuống
        _state.value = _state.value.copy(
            selectedMode = InputMode.VIEW_ONLY,
            hostPermissionAllowed = false,
            displayGeneration = 0L,
            activeContactCount = 0,
            statusNotice = "Chỉ xem (Chọn chế độ điều khiển trên PC để kích hoạt)"
        )
        refreshDiagnosticsInState()

        sendInputCapabilitiesToHost(sessionId)
    }

    /**
     * Được gọi khi Activity quay trở lại foreground (`onResume`):
     * - Xóa mọi trạng thái cử chỉ lơ lửng cũ.
     * - Nếu socket vẫn đang giữ kết nối từ trước (ví dụ sau `onPause -> onResume` nhanh mà không qua `onStop`),
     *   chủ động gửi lại `INPUT_CAPABILITIES` để Windows Host đồng bộ lại toàn bộ quyền điều khiển và thế hệ màn hình!
     */
    fun onForegroundResumed() {
        threeFingerDetector.reset()
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)

        val sid = currentSessionId
        if (sid.isNotEmpty()) {
            resumeRecoveryCounter.incrementAndGet()
            sendInputCapabilitiesToHost(sid)
            refreshDiagnosticsInState()
        }
    }

    private fun sendInputCapabilitiesToHost(sessionId: String) {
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
        refreshDiagnosticsInState()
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
            InputMode.VIEW_ONLY
        }

        val notice = if (allowed) {
            "Đang hoạt động: ${nextSelected.displayLabelVi}"
        } else {
            if (reason.isNotBlank()) reason else "PC đang đặt chế độ Chỉ xem"
        }

        _state.value = cur.copy(
            hostPermissionAllowed = allowed,
            selectedMode = nextSelected,
            activeContactCount = if (allowed) cur.activeContactCount else 0,
            statusNotice = notice
        )
        refreshDiagnosticsInState()
    }

    fun onHostModeChangedReceived(modeWire: String, hostAllowed: Boolean) {
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)
        sender.clearPendingMovesOnly()

        val newMode = if (hostAllowed) InputMode.fromWireName(modeWire) else InputMode.VIEW_ONLY
        val notice = if (!hostAllowed || newMode == InputMode.VIEW_ONLY) {
            if (!hostAllowed) "PC đang đặt chế độ Chỉ xem" else "Đã tạm ngừng điều khiển (Chỉ xem)"
        } else {
            "Đang hoạt động: ${newMode.displayLabelVi}"
        }

        _state.value = _state.value.copy(
            selectedMode = newMode,
            hostPermissionAllowed = hostAllowed,
            activeContactCount = 0,
            statusNotice = notice
        )
        refreshDiagnosticsInState()
    }

    fun onHostInputResetReceived(reason: String) {
        cancelAllLocalInput(sendNetworkReset = false, reason = reason)
    }

    fun selectModeFromUser(newMode: InputMode) {
        val cur = _state.value
        // Bảo mật: không bao giờ cho phép Android tự nâng quyền khi Windows Host chưa cấp phép!
        if (!cur.hostPermissionAllowed && newMode != InputMode.VIEW_ONLY) {
            _state.value = cur.copy(
                selectedMode = InputMode.VIEW_ONLY,
                statusNotice = "PC đang đặt chế độ Chỉ xem — Hãy cấp quyền trên ứng dụng Windows trước!"
            )
            refreshDiagnosticsInState()
            return
        }

        if (cur.selectedMode != newMode) {
            gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = true, reasonCode = 5)
            trackpadController.cancelActiveGesture(sendButtonRelease = true)
        }

        val notice = when (newMode) {
            InputMode.VIEW_ONLY -> "Đã tạm ngừng điều khiển (Chỉ xem)"
            else -> "Đang hoạt động: ${newMode.displayLabelVi}"
        }

        _state.value = cur.copy(
            selectedMode = newMode,
            activeContactCount = 0,
            statusNotice = notice
        )
        refreshDiagnosticsInState()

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
        val startNs = if (isDiagnosticsEnabled) System.nanoTime() else 0L
        if (isDiagnosticsEnabled) {
            touchEventsReceivedCounter.incrementAndGet()
        }

        // 1) Kiểm tra cử chỉ chạm đồng thời 3 ngón tay để mở Menu điều khiển ẩn (hoạt động cả khi đang Chỉ xem lẫn đang điều khiển!)
        val ptrCoords = ArrayList<SimultaneousThreeFingerDetector.PointerCoord>(event.pointerCount)
        for (i in 0 until event.pointerCount) {
            ptrCoords.add(
                SimultaneousThreeFingerDetector.PointerCoord(
                    pointerId = event.getPointerId(i),
                    x = event.getX(i),
                    y = event.getY(i)
                )
            )
        }
        val actIdx = event.actionIndex.coerceIn(0, (event.pointerCount - 1).coerceAtLeast(0))
        val actPid = if (event.pointerCount > 0) event.getPointerId(actIdx) else -1

        when (threeFingerDetector.onMotionSample(
            actionMasked = event.actionMasked,
            actionPointerId = actPid,
            pointerCount = event.pointerCount,
            eventTimeMs = event.eventTime,
            pointers = ptrCoords
        )) {
            SimultaneousThreeFingerDetector.Decision.TRIGGER_MENU_AND_CANCEL_CONTACTS -> {
                // Hủy ngay lập tức mọi điểm chạm 1–2 ngón đã gửi trước khi ngón thứ 3 chạm xuống để KHÔNG click nhầm trên Windows!
                cancelAllLocalInput(sendNetworkReset = true, reason = "3-finger hidden menu gesture")
                hiddenMenuOpenCallback?.invoke()
                recordProcessingEnd(startNs)
                return true
            }
            SimultaneousThreeFingerDetector.Decision.CONSUME_SUPPRESSED_GESTURE -> {
                recordProcessingEnd(startNs)
                return true
            }
            SimultaneousThreeFingerDetector.Decision.PASS_THROUGH -> Unit
        }

        // 2) Nếu đang ở chế độ Chỉ xem (hoặc Host chưa mở quyền): vẫn trả về true để View tiếp tục nhận đủ đa điểm cho cử chỉ 3 ngón mở menu, nhưng không gửi bất kỳ gói nào về PC!
        val st = _state.value
        if (!st.hostPermissionAllowed || st.selectedMode == InputMode.VIEW_ONLY || st.displayGeneration <= 0L) {
            recordProcessingEnd(startNs)
            return true
        }

        val handled = when (st.selectedMode) {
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
            InputMode.VIEW_ONLY -> true
        }

        recordProcessingEnd(startNs)
        return handled || true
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
        threeFingerDetector.reset()
        gestureProcessor.cancelAllActiveContacts(sendNetworkCancel = false)
        trackpadController.cancelActiveGesture(sendButtonRelease = false)
        sender.resetSessionSequence()
        _state.value = _state.value.copy(
            selectedMode = InputMode.VIEW_ONLY,
            hostPermissionAllowed = false,
            displayGeneration = 0L,
            activeContactCount = 0,
            statusNotice = "Đã ngắt kết nối USB"
        )
        refreshDiagnosticsInState()
    }

    private fun recordProcessingEnd(startNs: Long) {
        if (!isDiagnosticsEnabled || startNs <= 0L) return
        val elapsedNs = (System.nanoTime() - startNs).coerceAtLeast(0L)
        totalProcessingTimeNs.addAndGet(elapsedNs)
        val count = processedSamplesCounter.incrementAndGet()
        if (count % 8L == 1L) {
            refreshDiagnosticsInState()
        }
    }

    fun sampleDiagnosticsSnapshot(): ClientTouchDiagnosticsSnapshot {
        val st = _state.value
        val count = processedSamplesCounter.get()
        val avgUs = if (count > 0L) (totalProcessingTimeNs.get().toDouble() / count.toDouble()) / 1000.0 else 0.0
        val stateLabel = when {
            currentSessionId.isEmpty() -> "Disconnected"
            !st.hostPermissionAllowed -> "HostViewOnly"
            st.selectedMode == InputMode.VIEW_ONLY -> "PausedOnTablet"
            else -> st.selectedMode.wireName
        }
        return ClientTouchDiagnosticsSnapshot(
            enabled = isDiagnosticsEnabled,
            touchEventsReceived = touchEventsReceivedCounter.get(),
            touchEventsSent = sender.eventsSentCount,
            droppedCriticalEvents = sender.droppedCriticalEventsCount,
            inputQueueDepth = sender.queueDepthSnapshot,
            resumeRecoveryCount = resumeRecoveryCounter.get(),
            sessionState = stateLabel,
            averageProcessingUs = avgUs
        )
    }

    private fun refreshDiagnosticsInState() {
        _state.value = _state.value.copy(diagnostics = sampleDiagnosticsSnapshot())
    }

    fun close() {
        onSessionDisconnected()
        sender.close()
    }
}
