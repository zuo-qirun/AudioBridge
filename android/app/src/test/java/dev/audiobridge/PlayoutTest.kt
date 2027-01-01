package dev.audiobridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.PriorityQueue
import kotlin.math.sin

class PlayoutTest {
    private fun constant(value: Short) = ByteArray(FRAME_BYTES).also { b ->
        for (i in 0 until FRAME_BYTES step 2) {
            b[i] = (value.toInt() and 255).toByte()
            b[i + 1] = ((value.toInt() shr 8) and 255).toByte()
        }
    }
    private fun shortAt(b: ByteArray, index: Int) =
        ((b[index].toInt() and 255) or ((b[index + 1].toInt() and 255) shl 8)).toShort()

    @Test fun retainTemporaryBacklog() {
        AudioQueue("hifi").use { q ->
            val data = ByteArray(FRAME_BYTES)
            for (i in 0 until 18) assertTrue(q.offer(i.toLong(), data, data.size))
            val s = q.stats()
            assertEquals(90, s.lengthMs)
            assertEquals(50, s.targetMs)
            assertEquals(0L, s.resets)
        }
    }

    @Test fun concealIsolatedPcmGap() {
        AudioQueue("fast").use { q ->
            q.gain = 1f
            val constant = constant(1000)
            val read = ByteArray(FRAME_BYTES)
            for (i in 0 until 7) if (i != 3) assertTrue(q.offer(i.toLong(), constant, constant.size))
            repeat(4) { q.read(read, 0, read.size) }
            assertTrue(shortAt(read, 0) > 0)
            assertTrue(shortAt(read, 958) > 990)
            assertEquals(1L, q.stats().lost)
            assertEquals(0L, q.stats().resets)
            for (i in 7 until 4020) {
                q.offer(i.toLong(), constant, constant.size)
                q.read(read, 0, read.size)
                if (i == 1900) assertEquals(15, q.stats().targetMs)
            }
            assertEquals(15, q.stats().targetMs)
        }
    }

    @Test fun receiveStateDecryptsIntoQueue() {
        val key = "12".repeat(32)
        val writer = PacketWriter(key)
        val state = ReceiveState(key, "fast")
        try {
            val buffer = ByteArray(1299)
            val frame = constant(1000)
            repeat(10) {
                val size = writer.wrapInto(frame, buffer)
                assertTrue(state.accept(buffer, size))
            }
            assertEquals(10L, state.packets)
            val out = ByteArray(FRAME_BYTES)
            repeat(4) { state.queue.read(out, 0, out.size) }
            assertEquals(1000, shortAt(out, 0).toInt())
            assertEquals(0L, state.queue.stats().lost)
        } finally { state.close() }
    }

    @Test fun compensatedDriftWithoutLoss() {
        data class Packet(val sequence: Int, val arrival: Double)
        for (speed in doubleArrayOf(1.0, .999, 1.001)) {
            AudioQueue("hifi").use { clock ->
                val data = ByteArray(FRAME_BYTES)
                val schedule = PriorityQueue<Packet>(compareBy { it.arrival })
                var sequence = 0
                for (batch in 1..5700) {
                    val t = batch * 1024.0 / (48 * speed)
                    val arrival = t + 4 + 2 * sin(batch * .77) + (if (t % 12000 < 24) 32.0 else 0.0)
                    while ((sequence + 1) * 240 <= batch * 1024) schedule.add(Packet(sequence++, arrival))
                }
                val read = ByteArray(1920)
                var t = 4
                while (t <= 120000) {
                    while (!schedule.isEmpty() && schedule.peek()!!.arrival <= t.toDouble()) {
                        clock.offer(schedule.poll()!!.sequence.toLong(), data, data.size)
                    }
                    clock.read(read, 0, read.size)
                    t += 10
                }
                val s = clock.stats()
                println("clock=$speed depth=${s.lengthMs} lost=${s.lost} late=${s.late} resets=${s.resets}")
                assertTrue(s.played > 23900L)
                assertEquals(0L, s.resets)
                assertEquals(0L, s.lost)
                assertTrue(s.lengthMs in 10..85)
            }
        }
    }
}
