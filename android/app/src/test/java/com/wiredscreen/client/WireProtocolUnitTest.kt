package com.wiredscreen.client

import com.wiredscreen.client.decoder.H264SurfaceDecoder
import com.wiredscreen.client.protocol.WireMessageType
import com.wiredscreen.client.protocol.WireProtocol
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.FilterInputStream
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

class WireProtocolUnitTest {

    @Test
    fun framing_roundTrip_handlesFragmentedStream_andVerifiesCrc32() {
        val payload = WireProtocol.buildSyntheticTestPayload(
            totalBytes = 2048,
            seed = 0x12345678L,
            requestEchoBack = true
        )
        val verification = WireProtocol.verifySyntheticTestPayload(payload)
        assertTrue(verification.isValid)
        assertTrue(verification.echoRequested)

        val baos = ByteArrayOutputStream()
        WireProtocol.writeFrame(baos, WireMessageType.TEST_DATA, 99L, payload)

        val fragmentedIn = DripInputStream(ByteArrayInputStream(baos.toByteArray()), 5)
        val decoded = WireProtocol.readFrame(fragmentedIn)

        assertNotNull(decoded)
        assertEquals(WireMessageType.TEST_DATA, decoded!!.type)
        assertEquals(99L, decoded.messageId)
        assertArrayEquals(payload, decoded.payload)
    }

    @Test
    fun annexB_spsPpsSplitter_and_videoSubheader_parseCorrectly() {
        val sampleAnnexB = byteArrayOf(
            0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1F, // SPS (type 7)
            0, 0, 0, 1, 0x68, 0xCE.toByte(), 0x3C, 0x80.toByte() // PPS (type 8)
        )
        val (sps, pps) = H264SurfaceDecoder.splitSpsAndPps(sampleAnnexB)
        assertNotNull(sps)
        assertNotNull(pps)
        assertEquals(8, sps!!.size)
        assertEquals(8, pps!!.size)

        val videoPayload = ByteArray(16 + sampleAnnexB.size)
        ByteBuffer.wrap(videoPayload, 0, 16).order(ByteOrder.BIG_ENDIAN)
            .putLong(42L)
            .putLong(33333L)
        System.arraycopy(sampleAnnexB, 0, videoPayload, 16, sampleAnnexB.size)

        val header = WireProtocol.readVideoBinaryHeader(videoPayload)
        assertEquals(42L, header.frameId)
        assertEquals(33333L, header.presentationTimestampUs)
    }

    @Test
    fun cursorState_and_cursorShape_binaryPackets_parseBgraToArgbCorrectly() {
        val stateBuf = ByteArray(WireProtocol.CURSOR_STATE_SIZE)
        ByteBuffer.wrap(stateBuf).order(ByteOrder.BIG_ENDIAN)
            .putInt(125)
            .put(1.toByte())
            .putInt(0xCAFEBABE.toInt())
            .putInt(7500)
            .putInt(2500)
            .putLong(999_888L)

        val state = WireProtocol.readCursorStatePacket(stateBuf)
        assertEquals(125L, state.sequenceNumber)
        assertTrue(state.isVisible)
        assertEquals(0xCAFEBABEL, state.shapeId)
        assertEquals(7500, state.normalizedXPermille10)
        assertEquals(2500, state.normalizedYPermille10)
        assertEquals(999_888L, state.timestampUs)

        // 2x2 Windows BGRA32 cursor: pixel 0 = (B=0x11, G=0x22, R=0x33, A=0xFF) -> ARGB 0xFF332211
        val shapeBuf = ByteArray(WireProtocol.CURSOR_SHAPE_HEADER_SIZE + 16)
        ByteBuffer.wrap(shapeBuf, 0, WireProtocol.CURSOR_SHAPE_HEADER_SIZE).order(ByteOrder.BIG_ENDIAN)
            .putInt(0xCAFEBABE.toInt())
            .putInt(2)
            .putInt(2)
            .putInt(1)
            .putInt(0)
        shapeBuf[20] = 0x11
        shapeBuf[21] = 0x22
        shapeBuf[22] = 0x33
        shapeBuf[23] = 0xFF.toByte()

        val shape = WireProtocol.readCursorShapePacket(shapeBuf)
        assertEquals(0xCAFEBABEL, shape.shapeId)
        assertEquals(2, shape.width)
        assertEquals(2, shape.height)
        assertEquals(1, shape.hotspotX)
        assertEquals(0, shape.hotspotY)
        assertEquals(0xFF332211.toInt(), shape.argbPixels[0])
    }

    @Test
    fun coordinateMapper_and_touchFrameBinaryEncoder_handleLetterboxAndCornersPrecisely() {
        val rect = com.wiredscreen.client.input.CoordinateMapper.computeContentRectInSurfaceView(
            viewWidth = 2304f,
            viewHeight = 1375f,
            streamWidth = 1340,
            streamHeight = 800,
            sourceWidth = 1920,
            sourceHeight = 1080
        )
        assertTrue(rect.top > 10f)

        val blackBarHit = com.wiredscreen.client.input.CoordinateMapper.normalizeSurfaceTouchPoint(
            touchX = 1152f,
            touchY = rect.top * 0.3f,
            viewWidth = 2304f,
            viewHeight = 1375f,
            streamWidth = 1340,
            streamHeight = 800,
            sourceWidth = 1920,
            sourceHeight = 1080,
            clampOutsideToEdge = false
        )
        org.junit.Assert.assertNull(blackBarHit)

        val centerHit = com.wiredscreen.client.input.CoordinateMapper.normalizeSurfaceTouchPoint(
            touchX = rect.left + rect.width * 0.5f,
            touchY = rect.top + rect.height * 0.5f,
            viewWidth = 2304f,
            viewHeight = 1375f,
            streamWidth = 1340,
            streamHeight = 800,
            sourceWidth = 1920,
            sourceHeight = 1080,
            clampOutsideToEdge = false
        )
        assertNotNull(centerHit)
        assertEquals(50_000, centerHit!!.normX100k)
        assertEquals(50_000, centerHit.normY100k)

        val bytes = WireProtocol.encodeTouchFramePayload(
            sequenceNumber = 7L,
            displayGeneration = 3L,
            clientTimestampUs = 555_000L,
            contacts = listOf(
                WireProtocol.BinaryTouchContact(0, 1, 0, 0, 0, 512, 80, 1),
                WireProtocol.BinaryTouchContact(1, 2, 1, 100_000, 100_000, 900, 40, 0)
            )
        )
        assertEquals(WireProtocol.TOUCH_FRAME_HEADER_SIZE + 2 * WireProtocol.TOUCH_CONTACT_RECORD_SIZE, bytes.size)
    }

    private class DripInputStream(inner: InputStream, private val maxChunk: Int) : FilterInputStream(inner) {
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            return super.read(b, off, minOf(len, maxChunk))
        }
    }
}
