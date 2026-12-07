package com.deskscreen.companion.mirror

import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.assertEquals
import org.junit.Test

class MirrorProtocolTest {
    @Test
    fun handshake_encodesExtendedFlagAndRequestedSize() {
        val bytes = MirrorProtocol.buildHandshake(1920, 1200, MirrorProtocol.FLAG_EXTENDED)
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)

        assertEquals(MirrorProtocol.HANDSHAKE_SIZE, bytes.size)
        assertEquals(MirrorProtocol.MAGIC, buffer.int)
        assertEquals(MirrorProtocol.VERSION.toByte(), buffer.get())
        assertEquals(MirrorProtocol.FLAG_EXTENDED.toByte(), buffer.get())
        assertEquals(0, buffer.short.toInt())
        assertEquals(1920, buffer.short.toInt() and 0xFFFF)
        assertEquals(1200, buffer.short.toInt() and 0xFFFF)
    }

    @Test
    fun handshake_defaultsToMirrorMode() {
        val bytes = MirrorProtocol.buildHandshake(1920, 1200)

        assertEquals(0, bytes[5].toInt())
    }

    @Test
    fun scroll_encodesNegativeDelta() {
        val bytes = MirrorProtocol.buildScroll(-3)
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)

        assertEquals(MirrorProtocol.TYPE_SCROLL.toByte(), buffer.get())
        assertEquals(-3, buffer.short.toInt())
    }
}
