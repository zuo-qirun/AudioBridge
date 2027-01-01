package dev.audiobridge

import org.junit.Assert.*
import org.junit.Test
import java.nio.ByteBuffer
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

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
        val buffer = ByteArray(1299)
        val decoder = Cipher.getInstance("AES/GCM/NoPadding")
        val key = SecretKeySpec("BA".repeat(32).unhex(), "AES")
        repeat(300) { i ->
            val plain = ByteArray(listOf(960, 87, 1275, 1)[i % 4]) { (i + it).toByte() }
            val size = writer.wrapInto(plain, buffer)
            assertEquals(plain.size + 24, size)
            assertEquals(i.toLong(), ByteBuffer.wrap(buffer).long)
            val iv = ByteBuffer.allocate(12).putInt(0).putLong(i.toLong()).array()
            decoder.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
            assertArrayEquals(plain, decoder.doFinal(buffer, 8, size - 8))
        }
    }
    @Test fun readerMatchesWriter() {
        val key = "CD".repeat(32)
        val writer = PacketWriter(key)
        val reader = PacketReader(key, opus = false)
        val buffer = ByteArray(1299)
        val plain = ByteArray(1275)
        repeat(300) { i ->
            val frame = ByteArray(960) { (i + it).toByte() }
            val size = writer.wrapInto(frame, buffer)
            assertEquals(i.toLong(), reader.open(buffer, size, plain))
            assertArrayEquals(frame, plain.copyOf(960))
        }
        val size = writer.wrapInto(ByteArray(960), buffer)
        buffer[size - 1] = (buffer[size - 1].toInt() xor 1).toByte()
        assertEquals(-1L, reader.open(buffer, size, plain))
        assertEquals(-1L, reader.open(buffer, size - 1, plain))
        val sizeAgain = writer.wrapInto(ByteArray(960), buffer)
        assertEquals(-1L, PacketReader("EF".repeat(32), false).open(buffer, sizeAgain, plain))
        val opusReader = PacketReader(key, opus = true)
        assertEquals(301L, opusReader.open(buffer, sizeAgain, plain))
        val opus = PacketWriter(key)
        val shortPacket = ByteArray(87)
        val opusSize = opus.wrapInto(shortPacket, buffer)
        assertEquals(-1L, reader.open(buffer, opusSize, plain))
        assertEquals(0L, opusReader.open(buffer, opusSize, plain))
        assertArrayEquals(shortPacket, plain.copyOf(87))
    }
    @Test fun batchesPreserveEverySample() {
        for (sizes in listOf(listOf(4096), listOf(4, 952, 8, 1920, 256, 8192, 4084))) {
            val buffer = ByteBuffer.allocateDirect(BATCH_BYTES)
            var offset = 0
            var calls = 0
            val reader = BatchReader(buffer.asReadOnlyBuffer()) {
                val n = sizes[calls++ % sizes.size]
                buffer.clear()
                buffer.put(ByteArray(n) { ((offset + it) % 251).toByte() })
                offset += n
                n
            }
            repeat(640) { frame ->
                assertArrayEquals(ByteArray(FRAME_BYTES) { ((frame * FRAME_BYTES + it) % 251).toByte() }, reader.next())
            }
            if (sizes.size == 1) assertEquals(150, calls)
        }
    }
    @Test fun rejectBrokenBatch() {
        for (size in listOf(-4, 0, 7, BATCH_BYTES + 4)) {
            val reader = BatchReader(ByteBuffer.allocate(BATCH_BYTES)) { size }
            assertThrows(IllegalStateException::class.java) { reader.next() }
        }
    }
}
