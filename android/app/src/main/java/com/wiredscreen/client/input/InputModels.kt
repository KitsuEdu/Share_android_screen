package com.wiredscreen.client.input

enum class InputMode(val wireName: String, val displayLabelVi: String) {
    VIEW_ONLY("ViewOnly", "Chỉ xem"),
    DIRECT_TOUCH("DirectTouch", "Cảm ứng trực tiếp"),
    TRACKPAD("Trackpad", "Bàn di chuột");

    companion object {
        fun fromWireName(raw: String?): InputMode = when {
            raw.equals("DirectTouch", ignoreCase = true) -> DIRECT_TOUCH
            raw.equals("Trackpad", ignoreCase = true) -> TRACKPAD
            else -> VIEW_ONLY
        }
    }
}

object TouchActionCode {
    const val DOWN: Byte = 1
    const val MOVE: Byte = 2
    const val UP: Byte = 3
    const val CANCEL: Byte = 4
    const val HOVER_MOVE: Byte = 5
    const val HOVER_EXIT: Byte = 6
}

object TouchToolCode {
    const val FINGER: Byte = 0
    const val STYLUS: Byte = 1
    const val ERASER: Byte = 2
}

object MouseButtonCode {
    const val LEFT: Byte = 1
    const val RIGHT: Byte = 2
    const val MIDDLE: Byte = 3
}

object MouseButtonActionCode {
    const val DOWN: Byte = 1
    const val UP: Byte = 2
    const val CLICK: Byte = 3
    const val DOUBLE_CLICK: Byte = 4
}

data class TrackpadSettings(
    val mouseSensitivity: Float = 1.25f, // 0.5x .. 2.5x
    val scrollSensitivity: Float = 1.0f, // 0.5x .. 2.5x
    val naturalScrolling: Boolean = true,
    val tapToClick: Boolean = true,
    val pointerAcceleration: Boolean = true
)

data class ClientTouchDiagnosticsSnapshot(
    val enabled: Boolean = false,
    val touchEventsReceived: Long = 0L,
    val touchEventsSent: Long = 0L,
    val droppedCriticalEvents: Long = 0L,
    val inputQueueDepth: Int = 0,
    val resumeRecoveryCount: Long = 0L,
    val sessionState: String = "ViewOnly",
    val averageProcessingUs: Double = 0.0
)

data class InputState(
    val selectedMode: InputMode = InputMode.VIEW_ONLY,
    val hostPermissionAllowed: Boolean = false,
    val displayGeneration: Long = 0L,
    val statusNotice: String = "Chỉ xem (Mặc định an toàn)",
    val activeContactCount: Int = 0,
    val stylusDetected: Boolean = false,
    val trackpadSettings: TrackpadSettings = TrackpadSettings(),
    val diagnostics: ClientTouchDiagnosticsSnapshot = ClientTouchDiagnosticsSnapshot()
) {
    val effectiveMode: InputMode
        get() = if (hostPermissionAllowed) selectedMode else InputMode.VIEW_ONLY
}
