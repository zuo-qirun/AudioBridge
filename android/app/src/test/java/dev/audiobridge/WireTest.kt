package dev.audiobridge

import org.junit.Assert.*
import org.junit.Test

class WireTest {
    @Test fun pairing() {
        val pin = "0123ABCD".repeat(8)
        assertEquals("192.168.1.2", Target.parse("AB1|192.168.1.2|$pin|12345678").host)
        for (bad in listOf("AB1|192.168.1.2||12345678", "AB1|999.0.0.1|$pin|12345678",
            "AB1|127.0.0.1|$pin|1234", "AB1|127.0.0.1|$pin|$pin")) {
            assertThrows(IllegalArgumentException::class.java) { Target.parse(bad) }
        }
    }
    @Test fun packets() {
        val writer = PacketWriter("BA".repeat(32))
        val a = writer.wrap(ByteArray(960))
        val b = writer.wrap(ByteArray(960))
        assertEquals(984, a.size)
        assertEquals(0, a[7].toInt())
        assertEquals(1, b[7].toInt())
        assertFalse(a.drop(8) == b.drop(8))
    }
}
