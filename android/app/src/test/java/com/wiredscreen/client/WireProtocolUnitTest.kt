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

    @Test
    fun simultaneousThreeFingerDetector_triggersOnlyOnTrueSimultaneous3Fingers_andNeverInterferesWithSwipeOrPinch() {
        val detector = com.wiredscreen.client.input.SimultaneousThreeFingerDetector(
            maxPreMoveDistancePx = 28f,
            simultaneousWindowMs = 180L
        )

        // 1) Vuốt nhanh 1 ngón: đi qua 100%, không bao giờ kích hoạt menu
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.PASS_THROUGH,
            detector.onMotionSample(0, 0, 1, 1000L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 500f, 800f)))
        )
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.PASS_THROUGH,
            detector.onMotionSample(2, 0, 1, 1020L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 500f, 400f)))
        )
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.PASS_THROUGH,
            detector.onMotionSample(1, 0, 1, 1060L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 500f, 200f)))
        )

        // 2) Pinch zoom 2 ngón (đã dịch chuyển > 28px) rồi ngón thứ 3 vô tình chạm vào -> KHÔNG kích hoạt nhầm menu!
        detector.onMotionSample(0, 0, 1, 2000L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 400f, 400f)))
        detector.onMotionSample(
            5, 1, 2, 2015L,
            listOf(
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 400f, 400f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(1, 600f, 400f)
            )
        )
        // Hai ngón kéo giãn pinch zoom
        detector.onMotionSample(
            2, 0, 2, 2050L,
            listOf(
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 320f, 400f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(1, 680f, 400f)
            )
        )
        val accidentalThirdDecision = detector.onMotionSample(
            5, 2, 3, 2080L,
            listOf(
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 320f, 400f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(1, 680f, 400f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(2, 500f, 500f)
            )
        )
        assertEquals(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.PASS_THROUGH, accidentalThirdDecision)
        detector.onMotionSample(1, 0, 1, 2120L, emptyList())

        // 3) Chạm đồng thời 3 ngón tay thực sự (trong vòng 45ms, độ rung < 10px) -> PHẢI kích hoạt TRIGGER_MENU_AND_CANCEL_CONTACTS
        // và nuốt toàn bộ phần còn lại của cử chỉ cho đến khi ACTION_UP cuối cùng!
        detector.onMotionSample(0, 0, 1, 3000L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 400f, 500f)))
        detector.onMotionSample(
            5, 1, 2, 3020L,
            listOf(
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 402f, 501f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(1, 550f, 480f)
            )
        )
        val menuTrigger = detector.onMotionSample(
            5, 2, 3, 3045L,
            listOf(
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 403f, 502f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(1, 551f, 481f),
                com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(2, 700f, 510f)
            )
        )
        assertEquals(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.TRIGGER_MENU_AND_CANCEL_CONTACTS, menuTrigger)
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.CONSUME_SUPPRESSED_GESTURE,
            detector.onMotionSample(6, 2, 3, 3090L, emptyList())
        )
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.CONSUME_SUPPRESSED_GESTURE,
            detector.onMotionSample(1, 0, 1, 3110L, emptyList())
        )
        // Sau khi nhấc hết tay, cử chỉ 1 ngón kế tiếp lại hoạt động bình thường
        assertEquals(
            com.wiredscreen.client.input.SimultaneousThreeFingerDetector.Decision.PASS_THROUGH,
            detector.onMotionSample(0, 0, 1, 3200L, listOf(com.wiredscreen.client.input.SimultaneousThreeFingerDetector.PointerCoord(0, 500f, 500f)))
        )
    }

    @Test
    fun touchInputSender_preservesStrictDownMovesUpOrdering_across100Swipes_andBoundsCongestedMoves() {
        val capturedActions = ArrayList<Byte>()
        val sender = com.wiredscreen.client.input.TouchInputSender(
            rawFrameWriter = { type, payload ->
                if (type == WireMessageType.TOUCH_FRAME && payload.size >= WireProtocol.TOUCH_FRAME_HEADER_SIZE + WireProtocol.TOUCH_CONTACT_RECORD_SIZE) {
                    val actionByte = payload[WireProtocol.TOUCH_FRAME_HEADER_SIZE + 2]
                    synchronized(capturedActions) {
                        capturedActions.add(actionByte)
                    }
                }
            },
            jsonFrameWriter = { _, _ -> }
        )

        try {
            // Mô phỏng 100 lượt vuốt liên tiếp (mỗi lượt: DOWN -> 8 MOVE -> UP)
            for (swipe in 0 until 100) {
                sender.enqueueTouchFrame(
                    displayGeneration = 1L,
                    clientTimestampUs = swipe * 10_000L,
                    contacts = listOf(WireProtocol.BinaryTouchContact(0, com.wiredscreen.client.input.TouchActionCode.DOWN, 0, 50_000, 80_000, 512, 80, 1)),
                    isPureMoveOrHover = false
                )
                for (step in 1..8) {
                    sender.enqueueTouchFrame(
                        displayGeneration = 1L,
                        clientTimestampUs = swipe * 10_000L + step * 500L,
                        contacts = listOf(WireProtocol.BinaryTouchContact(0, com.wiredscreen.client.input.TouchActionCode.MOVE, 0, 50_000, 80_000 - step * 7_000, 512, 80, 1)),
                        isPureMoveOrHover = true
                    )
                }
                sender.enqueueTouchFrame(
                    displayGeneration = 1L,
                    clientTimestampUs = swipe * 10_000L + 6_000L,
                    contacts = listOf(WireProtocol.BinaryTouchContact(0, com.wiredscreen.client.input.TouchActionCode.UP, 0, 50_000, 20_000, 0, 80, 1)),
                    isPureMoveOrHover = false
                )
                sender.drainAllPendingSynchronously()
            }

            assertEquals(0L, sender.droppedCriticalEventsCount)

            val snapshot: List<Byte> = synchronized(capturedActions) { capturedActions.toList() }
            var downCount = 0
            var upCount = 0
            var isDown = false
            var movesInCurrentSwipe = 0

            for (act in snapshot) {
                when (act) {
                    com.wiredscreen.client.input.TouchActionCode.DOWN -> {
                        org.junit.Assert.assertFalse("DOWN received while already down", isDown)
                        isDown = true
                        movesInCurrentSwipe = 0
                        downCount++
                    }
                    com.wiredscreen.client.input.TouchActionCode.MOVE -> {
                        assertTrue("MOVE must never arrive before DOWN or after UP", isDown)
                        movesInCurrentSwipe++
                    }
                    com.wiredscreen.client.input.TouchActionCode.UP -> {
                        assertTrue("UP must match an active DOWN", isDown)
                        assertTrue("Swipe trajectory must preserve intermediate MOVEs", movesInCurrentSwipe >= 2)
                        isDown = false
                        upCount++
                    }
                }
            }

            assertEquals(100, downCount)
            assertEquals(100, upCount)
            org.junit.Assert.assertFalse(isDown)
        } finally {
            sender.close()
        }
    }

    private class DripInputStream(inner: InputStream, private val maxChunk: Int) : FilterInputStream(inner) {
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            return super.read(b, off, minOf(len, maxChunk))
        }
    }
}
