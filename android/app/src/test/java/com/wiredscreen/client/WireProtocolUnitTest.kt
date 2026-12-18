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

    private class DripInputStream(inner: InputStream, private val maxChunk: Int) : FilterInputStream(inner) {
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            return super.read(b, off, minOf(len, maxChunk))
        }
    }
}
