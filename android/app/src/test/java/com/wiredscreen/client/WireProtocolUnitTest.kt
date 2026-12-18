package com.wiredscreen.client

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

        // Mô phỏng luồng USB bị chia nhỏ từng mảnh 5 byte để kiểm thử xử lý partial read
        val fragmentedIn = DripInputStream(ByteArrayInputStream(baos.toByteArray()), 5)
        val decoded = WireProtocol.readFrame(fragmentedIn)

        assertNotNull(decoded)
        assertEquals(WireMessageType.TEST_DATA, decoded!!.type)
        assertEquals(99L, decoded.messageId)
        assertArrayEquals(payload, decoded.payload)
    }

    private class DripInputStream(inner: InputStream, private val maxChunk: Int) : FilterInputStream(inner) {
        override fun read(b: ByteArray, off: Int, len: Int): Int {
            return super.read(b, off, minOf(len, maxChunk))
        }
    }
}
