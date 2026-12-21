package com.wiredscreen.client.diagnostics

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.BatteryManager
import android.os.Build
import android.util.DisplayMetrics
import android.view.Display
import android.view.WindowManager
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sqrt

data class DecoderVideoMode(val width: Int, val height: Int, val fps: Int)

data class CodecCapabilitySummary(
    val decoderNames: List<String>,
    val hardwareDecoders: List<String>,
    val supportsHardwareH264: Boolean,
    val supportsLowLatencyFeature: Boolean,
    val supportsTarget1340x800At30: Boolean,
    val supportsTarget1340x800At60: Boolean,
    val maxSupportedWidth: Int,
    val maxSupportedHeight: Int,
    val maxSupportedFps: Int,
    val hardwareModes: List<DecoderVideoMode>
)

data class DeviceDiagnosticsSnapshot(
    val manufacturer: String,
    val model: String,
    val androidVersion: String,
    val apiLevel: Int,
    val primaryAbi: String,
    val totalRamMb: Long,
    val availableRamMb: Long,
    val landscapeWidthPx: Int,
    val landscapeHeightPx: Int,
    val densityDpi: Int,
    val refreshRateHz: Float,
    val batteryPercent: Int,
    val isUsbCharging: Boolean,
    val batteryTempCelsius: Float,
    val supportsUsbAccessoryFeature: Boolean,
    val codecSummary: CodecCapabilitySummary,
    val nativeWidth: Int,
    val nativeHeight: Int,
    val supportedRefreshRates: List<Float>
)

object DeviceDiagnosticsCollector {

    fun collect(context: Context): DeviceDiagnosticsSnapshot {
        val wm = context.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        val metrics = DisplayMetrics()
        @Suppress("DEPRECATION")
        val display: Display = wm.defaultDisplay
        @Suppress("DEPRECATION")
        display.getRealMetrics(metrics)

        val rawW = metrics.widthPixels
        val rawH = metrics.heightPixels
        val landscapeW = max(rawW, rawH)
        val landscapeH = min(rawW, rawH)

        @Suppress("DEPRECATION")
        val refreshHz = display.refreshRate

        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
        val memInfo = ActivityManager.MemoryInfo()
        am.getMemoryInfo(memInfo)
        val totalRamMb = memInfo.totalMem / (1024L * 1024L)
        val availRamMb = memInfo.availMem / (1024L * 1024L)

        val batteryIntent = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = batteryIntent?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = batteryIntent?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100
        val batteryPct = if (level >= 0 && scale > 0) ((level * 100f) / scale).roundToInt() else -1
        val plugged = batteryIntent?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        val isUsbPlugged = (plugged and BatteryManager.BATTERY_PLUGGED_USB) != 0
        val tempTenths = batteryIntent?.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) ?: 0
        val tempC = tempTenths / 10.0f

        val hasUsbAccessory = context.packageManager.hasSystemFeature(PackageManager.FEATURE_USB_ACCESSORY)
        val modes = display.supportedModes
        val native = modes.maxByOrNull { it.physicalWidth.toLong() * it.physicalHeight } ?: display.mode
        val nativeWidth = max(native.physicalWidth, native.physicalHeight)
        val nativeHeight = min(native.physicalWidth, native.physicalHeight)
        val codecSummary = queryH264Decoders(nativeWidth, nativeHeight)

        return DeviceDiagnosticsSnapshot(
            manufacturer = Build.MANUFACTURER.orEmpty(),
            model = Build.MODEL.orEmpty(),
            androidVersion = Build.VERSION.RELEASE.orEmpty(),
            apiLevel = Build.VERSION.SDK_INT,
            primaryAbi = Build.SUPPORTED_ABIS.firstOrNull() ?: "arm64-v8a",
            totalRamMb = totalRamMb,
            availableRamMb = availRamMb,
            landscapeWidthPx = landscapeW,
            landscapeHeightPx = landscapeH,
            densityDpi = metrics.densityDpi,
            refreshRateHz = refreshHz,
            batteryPercent = batteryPct,
            isUsbCharging = isUsbPlugged,
            batteryTempCelsius = tempC,
            supportsUsbAccessoryFeature = hasUsbAccessory,
            codecSummary = codecSummary,
            nativeWidth = nativeWidth,
            nativeHeight = nativeHeight,
            supportedRefreshRates = modes.map { it.refreshRate }.distinct().sorted()
        )
    }

    private fun queryH264Decoders(nativeWidth: Int, nativeHeight: Int): CodecCapabilitySummary {
        val codecList = MediaCodecList(MediaCodecList.ALL_CODECS)
        val allH264Decoders = mutableListOf<String>()
        val hwDecoders = mutableListOf<String>()
        var lowLatencySupported = false
        var supports1340x800x30 = false
        var supports1340x800x60 = false
        var maxW = 1920
        var maxH = 1080
        var maxFps = 60
        val hardwareModes = linkedSetOf<DecoderVideoMode>()
        val balancedScale = min(1.0, sqrt(2_304_000.0 / (nativeWidth.toDouble() * nativeHeight)))
        val candidateSizes = listOf(1.0, balancedScale, 0.75, 0.5).map { scale ->
            (nativeWidth * scale / 2).toInt() * 2 to (nativeHeight * scale / 2).toInt() * 2
        }.distinct().filter { (width, height) -> width >= 2 && height >= 2 }

        for (info in codecList.codecInfos) {
            if (info.isEncoder) continue
            val supportsAvc = info.supportedTypes.any { it.equals(MediaFormat.MIMETYPE_VIDEO_AVC, ignoreCase = true) }
            if (!supportsAvc) continue

            allH264Decoders.add(info.name)
            val isHw = isHardwareCodec(info)
            if (isHw) {
                hwDecoders.add(info.name)
            }

            try {
                val caps = info.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    if (caps.isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency)) {
                        lowLatencySupported = true
                    }
                }
                val vCaps = caps.videoCapabilities
                if (vCaps != null) {
                    if (isHw) {
                        for ((width, height) in candidateSizes) {
                            for (fps in listOf(15, 30, 60)) {
                                if (vCaps.areSizeAndRateSupported(width, height, fps.toDouble())) {
                                    hardwareModes += DecoderVideoMode(width, height, fps)
                                }
                            }
                        }
                    }
                    maxW = max(maxW, vCaps.supportedWidths.upper)
                    maxH = max(maxH, vCaps.supportedHeights.upper)
                    maxFps = max(maxFps, vCaps.supportedFrameRates.upper)

                    if (vCaps.areSizeAndRateSupported(1340, 800, 30.0) || vCaps.areSizeAndRateSupported(1344, 800, 30.0)) {
                        supports1340x800x30 = true
                    }
                    if (vCaps.areSizeAndRateSupported(1340, 800, 60.0) || vCaps.areSizeAndRateSupported(1344, 800, 60.0)) {
                        supports1340x800x60 = true
                    }
                }
            } catch (_: Exception) {
                // Một số vendor codec có thể ném ngoại lệ khi đọc capabilities chi tiết
            }
        }

        return CodecCapabilitySummary(
            decoderNames = allH264Decoders,
            hardwareDecoders = hwDecoders,
            supportsHardwareH264 = hwDecoders.isNotEmpty(),
            supportsLowLatencyFeature = lowLatencySupported,
            supportsTarget1340x800At30 = supports1340x800x30,
            supportsTarget1340x800At60 = supports1340x800x60,
            maxSupportedWidth = maxW,
            maxSupportedHeight = maxH,
            maxSupportedFps = maxFps,
            hardwareModes = hardwareModes.toList()
        )
    }

    private fun isHardwareCodec(info: MediaCodecInfo): Boolean {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            return info.isHardwareAccelerated && !info.isSoftwareOnly
        }
        val lower = info.name.lowercase()
        return !lower.startsWith("omx.google.") &&
            !lower.startsWith("c2.android.") &&
            !lower.contains("sw")
    }
}
