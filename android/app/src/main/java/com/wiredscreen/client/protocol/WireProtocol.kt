package com.wiredscreen.client.protocol

import org.json.JSONArray
import org.json.JSONObject
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.SecureRandom
import java.util.zip.CRC32
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

enum class WireMessageType(val code: Byte) {
    HELLO(1),
    HELLO_ACK(2),
    DEVICE_INFO(3),
    CAPABILITIES(4),
    PING(5),
    PONG(6),
    TEST_DATA(7),
    TEST_RESULT(8),
    DISCONNECT(9),
    ERROR(10),

    // Task 03 + Task 04A Live Video Streaming
    STREAM_CONFIG(11),
    STREAM_START(12),
    STREAM_STOP(13),
    VIDEO_CONFIG(14),
    VIDEO_FRAME(15),
    REQUEST_KEYFRAME(16),
    STREAM_STATS(17),
    STREAM_ERROR(18),

    // Task 05A Low-Latency Independent Cursor Channel
    CURSOR_STATE(19),
    CURSOR_SHAPE(20),

    // Task 06 Touch Input & Gesture Control Channel
    INPUT_CAPABILITIES(21),
    INPUT_ENABLE(22),
    INPUT_DISABLE(23),
    INPUT_MODE_CHANGED(24),
    TOUCH_FRAME(25),
    TOUCH_CANCEL_ALL(26),
    MOUSE_MOVE(27),
    MOUSE_BUTTON(28),
    MOUSE_SCROLL(29),
    INPUT_STATE_RESET(30),
    INPUT_ERROR(31),
    DISPLAY_GEOMETRY(32);

    companion object {
        fun fromByte(value: Byte): WireMessageType =
            entries.firstOrNull { it.code == value }
                ?: throw IOException("MessageType không hợp lệ: $value")
    }
}

object VideoFrameFlags {
    const val NONE: Int = 0
    const val KEYFRAME: Int = 1 shl 0
    const val CODEC_CONFIG: Int = 1 shl 1
    const val END_OF_STREAM: Int = 1 shl 2
}

data class VideoBinaryHeader(
    val frameId: Long,
    val presentationTimestampUs: Long
)

data class CursorStatePacket(
    val sequenceNumber: Long,
    val isVisible: Boolean,
    val shapeId: Long,
    val normalizedXPermille10: Int,
    val normalizedYPermille10: Int,
    val timestampUs: Long
)

data class CursorShapePacket(
    val shapeId: Long,
    val width: Int,
    val height: Int,
    val hotspotX: Int,
    val hotspotY: Int,
    val argbPixels: IntArray
)

data class WireFrame(
    val version: Byte,
    val type: WireMessageType,
    val flags: Int,
    val messageId: Long,
    val timestampUnixMs: Long,
    val payload: ByteArray
) {
    fun payloadUtf8(): String = String(payload, Charsets.UTF_8)
}

object WireProtocol {
    const val MAGIC: Int = 0x5753524E // "WSRN"
    const val VERSION: Byte = 1
    const val HEADER_SIZE: Int = 24
    const val VIDEO_SUBHEADER_SIZE: Int = 16
    const val CURSOR_STATE_SIZE: Int = 25
    const val CURSOR_SHAPE_HEADER_SIZE: Int = 20
    const val TOUCH_FRAME_HEADER_SIZE: Int = 22
    const val TOUCH_CONTACT_RECORD_SIZE: Int = 18
    const val MAX_TOUCH_CONTACTS: Int = 10
    const val NORMALIZED_INPUT_SCALE: Int = 100_000
    const val TOUCH_CANCEL_ALL_SIZE: Int = 13
    const val MOUSE_MOVE_SIZE: Int = 28
    const val MOUSE_BUTTON_SIZE: Int = 22
    const val MOUSE_SCROLL_SIZE: Int = 28
    const val MAX_PAYLOAD_SIZE: Int = 4 * 1024 * 1024
    const val LOOPBACK_HOST: String = "127.0.0.1"
    const val DEFAULT_LOOPBACK_PORT: Int = 38451
    const val PROTOCOL_IDENTIFIER: String = "WIREDSCREEN-USB-V1"

    private val sharedSessionKey =
        "WiredScreen.LocalLoopback.SessionGuard.v1".toByteArray(Charsets.UTF_8)
    private val secureRandom = SecureRandom()

    fun generateNonceHex(byteCount: Int = 16): String {
        val bytes = ByteArray(byteCount)
        secureRandom.nextBytes(bytes)
        return bytes.toHexUpper()
    }

    fun computeSessionProofHex(firstNonceHex: String, secondToken: String, roleTag: String): String {
        val material = "$PROTOCOL_IDENTIFIER:$roleTag:$firstNonceHex:$secondToken"
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(sharedSessionKey, "HmacSHA256"))
        val digest = mac.doFinal(material.toByteArray(Charsets.UTF_8))
        return digest.toHexUpper()
    }

    fun computeCrc32(data: ByteArray, offset: Int = 0, length: Int = data.size - offset): Long {
        val crc = CRC32()
        crc.update(data, offset, length)
        return crc.value and 0xFFFF_FFFFL
    }

    fun readVideoBinaryHeader(payload: ByteArray): VideoBinaryHeader {
        if (payload.size < VIDEO_SUBHEADER_SIZE) {
            throw IOException("Gói video nhị phân quá ngắn: ${payload.size} bytes")
        }
        val bb = ByteBuffer.wrap(payload, 0, VIDEO_SUBHEADER_SIZE).order(ByteOrder.BIG_ENDIAN)
        val frameId = bb.long
        val ptsUs = bb.long
        return VideoBinaryHeader(frameId, ptsUs)
    }

    fun readCursorStatePacket(payload: ByteArray): CursorStatePacket {
        if (payload.size < CURSOR_STATE_SIZE) {
            throw IOException("Gói CURSOR_STATE quá ngắn: ${payload.size} bytes")
        }
        val bb = ByteBuffer.wrap(payload, 0, CURSOR_STATE_SIZE).order(ByteOrder.BIG_ENDIAN)
        val seq = bb.int.toLong() and 0xFFFF_FFFFL
        val visible = bb.get().toInt() != 0
        val shapeId = bb.int.toLong() and 0xFFFF_FFFFL
        val normX = bb.int
        val normY = bb.int
        val tsUs = bb.long
        return CursorStatePacket(seq, visible, shapeId, normX, normY, tsUs)
    }

    fun readCursorShapePacket(payload: ByteArray): CursorShapePacket {
        if (payload.size < CURSOR_SHAPE_HEADER_SIZE) {
            throw IOException("Gói CURSOR_SHAPE quá ngắn: ${payload.size} bytes")
        }
        val bb = ByteBuffer.wrap(payload, 0, CURSOR_SHAPE_HEADER_SIZE).order(ByteOrder.BIG_ENDIAN)
        val shapeId = bb.int.toLong() and 0xFFFF_FFFFL
        val width = bb.int
        val height = bb.int
        val hotX = bb.int
        val hotY = bb.int
        val pixelCount = width * height
        if (width <= 0 || height <= 0 || width > 256 || height > 256 || payload.size < CURSOR_SHAPE_HEADER_SIZE + pixelCount * 4) {
            throw IOException("Kích thước bitmap CURSOR_SHAPE không hợp lệ: ${width}x${height} (${payload.size} bytes)")
        }

        // Chuyển đổi Windows BGRA32 (premultiplied/straight alpha) sang mảng Int ARGB_8888 (0xAARRGGBB) của Android Bitmap
        val argb = IntArray(pixelCount)
        var srcIdx = CURSOR_SHAPE_HEADER_SIZE
        for (i in 0 until pixelCount) {
            val b = payload[srcIdx].toInt() and 0xFF
            val g = payload[srcIdx + 1].toInt() and 0xFF
            val r = payload[srcIdx + 2].toInt() and 0xFF
            val a = payload[srcIdx + 3].toInt() and 0xFF
            argb[i] = (a shl 24) or (r shl 16) or (g shl 8) or b
            srcIdx += 4
        }

        return CursorShapePacket(shapeId, width, height, hotX, hotY, argb)
    }

    fun buildSyntheticTestPayload(totalBytes: Int, seed: Long, requestEchoBack: Boolean): ByteArray {
        require(totalBytes in 16..MAX_PAYLOAD_SIZE) {
            "Kích thước dữ liệu thử nghiệm ngoài phạm vi cho phép: $totalBytes"
        }
        val buf = ByteArray(totalBytes)
        buf[4] = if (requestEchoBack) 1 else 0

        var state = (seed and 0xFFFF_FFFFL).toInt()
        if (state == 0) state = -0x61c88647

        for (i in 5 until totalBytes) {
            state = state xor (state shl 13)
            state = state xor (state ushr 17)
            state = state xor (state shl 5)
            buf[i] = (state and 0xFF).toByte()
        }

        val crcValue = computeCrc32(buf, 4, totalBytes - 4).toInt()
        ByteBuffer.wrap(buf, 0, 4).order(ByteOrder.BIG_ENDIAN).putInt(crcValue)
        return buf
    }

    data class PayloadVerification(
        val isValid: Boolean,
        val expectedCrc32: Long,
        val actualCrc32: Long,
        val echoRequested: Boolean
    )

    fun verifySyntheticTestPayload(payload: ByteArray): PayloadVerification {
        if (payload.size < 5) {
            return PayloadVerification(false, 0L, 0L, false)
        }
        val expected = ByteBuffer.wrap(payload, 0, 4).order(ByteOrder.BIG_ENDIAN).int.toLong() and 0xFFFF_FFFFL
        val echoReq = (payload[4].toInt() and 0x01) != 0
        val actual = computeCrc32(payload, 4, payload.size - 4)
        return PayloadVerification(expected == actual, expected, actual, echoReq)
    }

    @Synchronized
    fun writeFrame(
        out: OutputStream,
        type: WireMessageType,
        messageId: Long,
        payload: ByteArray,
        flags: Int = 0
    ) {
        if (payload.size > MAX_PAYLOAD_SIZE) {
            throw IOException("Payload vượt quá giới hạn tối đa: ${payload.size}")
        }
        val header = ByteArray(HEADER_SIZE)
        val bb = ByteBuffer.wrap(header).order(ByteOrder.BIG_ENDIAN)
        bb.putInt(MAGIC)
        bb.put(VERSION)
        bb.put(type.code)
        bb.putShort((flags and 0xFFFF).toShort())
        bb.putInt((messageId and 0xFFFF_FFFFL).toInt())
        bb.putLong(System.currentTimeMillis())
        bb.putInt(payload.size)

        out.write(header)
        if (payload.isNotEmpty()) {
            out.write(payload)
        }
        out.flush()
    }

    fun writeJsonFrame(out: OutputStream, type: WireMessageType, messageId: Long, json: JSONObject) {
        writeFrame(out, type, messageId, json.toString().toByteArray(Charsets.UTF_8))
    }

    fun readFrame(input: InputStream): WireFrame? {
        val header = ByteArray(HEADER_SIZE)
        val headerRead = readExactOrEof(input, header)
        if (headerRead == 0) {
            return null
        }

        val bb = ByteBuffer.wrap(header).order(ByteOrder.BIG_ENDIAN)
        val magic = bb.int
        if (magic != MAGIC) {
            throw IOException(String.format("Magic header sai: 0x%08X", magic))
        }
        val ver = bb.get()
        if (ver != VERSION) {
            throw IOException("Phiên bản protocol không khớp: $ver")
        }
        val msgType = WireMessageType.fromByte(bb.get())
        val flags = bb.short.toInt() and 0xFFFF
        val msgId = bb.int.toLong() and 0xFFFF_FFFFL
        val ts = bb.long
        val payloadLenLong = bb.int.toLong() and 0xFFFF_FFFFL

        if (payloadLenLong < 0L || payloadLenLong > MAX_PAYLOAD_SIZE) {
            throw IOException("Kích thước payload không hợp lệ: $payloadLenLong")
        }

        val payloadLen = payloadLenLong.toInt()
        val payload = if (payloadLen == 0) ByteArray(0) else ByteArray(payloadLen)
        if (payloadLen > 0) {
            readExact(input, payload)
        }

        return WireFrame(ver, msgType, flags, msgId, ts, payload)
    }

    private fun readExactOrEof(input: InputStream, buffer: ByteArray): Int {
        var offset = 0
        while (offset < buffer.size) {
            val read = input.read(buffer, offset, buffer.size - offset)
            if (read < 0) {
                if (offset == 0) return 0
                throw EOFException("Luồng đóng bất ngờ khi đang đọc header ($offset/${buffer.size} bytes)")
            }
            offset += read
        }
        return offset
    }

    private fun readExact(input: InputStream, buffer: ByteArray) {
        var offset = 0
        while (offset < buffer.size) {
            val read = input.read(buffer, offset, buffer.size - offset)
            if (read < 0) {
                throw EOFException("Luồng đóng bất ngờ khi đang đọc payload ($offset/${buffer.size} bytes)")
            }
            offset += read
        }
    }

    private fun ByteArray.toHexUpper(): String {
        val chars = CharArray(size * 2)
        val hexDigits = "0123456789ABCDEF"
        for (i in indices) {
            val v = this[i].toInt() and 0xFF
            chars[i * 2] = hexDigits[v ushr 4]
            chars[i * 2 + 1] = hexDigits[v and 0x0F]
        }
        return String(chars)
    }

    fun listToJsonArray(items: List<String>): JSONArray {
        val arr = JSONArray()
        items.forEach { arr.put(it) }
        return arr
    }

    data class BinaryTouchContact(
        val pointerId: Int,
        val actionCode: Byte,
        val toolCode: Byte,
        val normX100k: Int,
        val normY100k: Int,
        val pressure1024: Int,
        val radiusPermille10: Int,
        val flags: Byte
    )

    fun encodeTouchFramePayload(
        sequenceNumber: Long,
        displayGeneration: Long,
        clientTimestampUs: Long,
        contacts: List<BinaryTouchContact>
    ): ByteArray {
        require(contacts.isNotEmpty() && contacts.size <= MAX_TOUCH_CONTACTS) {
            "Số lượng contact không hợp lệ: ${contacts.size}"
        }
        val buf = ByteArray(TOUCH_FRAME_HEADER_SIZE + contacts.size * TOUCH_CONTACT_RECORD_SIZE)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.BIG_ENDIAN)
        bb.putInt((sequenceNumber and 0xFFFF_FFFFL).toInt())
        bb.putLong(displayGeneration)
        bb.putLong(clientTimestampUs)
        bb.put(contacts.size.toByte())
        bb.put(0)

        for (c in contacts) {
            bb.putShort((c.pointerId and 0xFFFF).toShort())
            bb.put(c.actionCode)
            bb.put(c.toolCode)
            bb.putInt(c.normX100k.coerceIn(0, NORMALIZED_INPUT_SCALE))
            bb.putInt(c.normY100k.coerceIn(0, NORMALIZED_INPUT_SCALE))
            bb.putShort((c.pressure1024.coerceIn(0, 1024) and 0xFFFF).toShort())
            bb.putShort((c.radiusPermille10.coerceIn(0, 10_000) and 0xFFFF).toShort())
            bb.put(c.flags)
            bb.put(0)
        }
        return buf
    }

    fun encodeTouchCancelAllPayload(
        sequenceNumber: Long,
        displayGeneration: Long,
        reasonCode: Byte
    ): ByteArray {
        val buf = ByteArray(TOUCH_CANCEL_ALL_SIZE)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.BIG_ENDIAN)
        bb.putInt((sequenceNumber and 0xFFFF_FFFFL).toInt())
        bb.putLong(displayGeneration)
        bb.put(reasonCode)
        return buf
    }

    fun encodeMouseMovePayload(
        sequenceNumber: Long,
        displayGeneration: Long,
        deltaXSubpixel256: Int,
        deltaYSubpixel256: Int,
        clientTimestampUs: Long
    ): ByteArray {
        val buf = ByteArray(MOUSE_MOVE_SIZE)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.BIG_ENDIAN)
        bb.putInt((sequenceNumber and 0xFFFF_FFFFL).toInt())
        bb.putLong(displayGeneration)
        bb.putInt(deltaXSubpixel256)
        bb.putInt(deltaYSubpixel256)
        bb.putLong(clientTimestampUs)
        return buf
    }

    fun encodeMouseButtonPayload(
        sequenceNumber: Long,
        displayGeneration: Long,
        buttonCode: Byte,
        actionCode: Byte,
        clientTimestampUs: Long
    ): ByteArray {
        val buf = ByteArray(MOUSE_BUTTON_SIZE)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.BIG_ENDIAN)
        bb.putInt((sequenceNumber and 0xFFFF_FFFFL).toInt())
        bb.putLong(displayGeneration)
        bb.put(buttonCode)
        bb.put(actionCode)
        bb.putLong(clientTimestampUs)
        return buf
    }

    fun encodeMouseScrollPayload(
        sequenceNumber: Long,
        displayGeneration: Long,
        wheelDeltaX: Int,
        wheelDeltaY: Int,
        clientTimestampUs: Long
    ): ByteArray {
        val buf = ByteArray(MOUSE_SCROLL_SIZE)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.BIG_ENDIAN)
        bb.putInt((sequenceNumber and 0xFFFF_FFFFL).toInt())
        bb.putLong(displayGeneration)
        bb.putInt(wheelDeltaX)
        bb.putInt(wheelDeltaY)
        bb.putLong(clientTimestampUs)
        return buf
    }
}
