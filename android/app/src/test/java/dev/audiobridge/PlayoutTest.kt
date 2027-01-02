package dev.audiobridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.PriorityQueue
import kotlin.math.sin

class PlayoutTest {
    @Test fun recoverFromIsolatedSpike() {
        for (mode in listOf("fast", "hifi", "opus")) {
            val delay = PlayoutDelay(mode)
            delay.arrival(0, 0)
            delay.arrival(10, 26)
            delay.tick(200)
            assertTrue(delay.target >= 13)
            for (i in 2..14) delay.tick(i * 200L)
            if (mode == "fast") assertEquals(7, delay.target) else assertTrue(delay.target >= 13)
        }
    }

    @Test fun skipSparseBacklogAfterOutage() {
        AudioQueue("fast").use { q ->
            val silence = ByteArray(FRAME_BYTES)
            val fresh = constant(1024)
            val result = ByteArray(FRAME_BYTES)
            repeat(5) { q.offer(it.toLong(), silence, silence.size) }
            repeat(45) { q.read(result, 0, result.size) }
            q.offer(5, silence, silence.size)
            for (i in 25L..34L) q.offer(i, fresh, fresh.size)
            q.read(result, 0, result.size)
            assertEquals(1L, q.stats().trimmed)
            assertEquals(1024, shortAt(result, 400).toInt())
        }
    }

    @Test fun adjustDelayDuringPlayback() {
        assertEquals(0, AudioQueue.normalizeTarget(-1))
        assertEquals(10, AudioQueue.normalizeTarget(1))
        assertEquals(20, AudioQueue.normalizeTarget(18))
        assertEquals(300, AudioQueue.normalizeTarget(Int.MAX_VALUE))
        AudioQueue("fast").use { q ->
            fun offer(i: Int) = assertTrue(q.offer(i.toLong(), constant((1000 + i).toShort()), FRAME_BYTES))
            val block = ByteArray(FRAME_BYTES)
            fun read() = q.read(block, 0, block.size)
            q.setTargetMs(300)
            repeat(59) { offer(it) }
            read()
            assertEquals(0L, q.stats().played)
            offer(59)
            read()
            assertEquals(1000, shortAt(block, 0).toInt())
            q.setTargetMs(10)
            read()
            assertEquals(57L, q.stats().trimmed)
            assertEquals(1058, shortAt(block, 400).toInt())
            assertEquals(5, q.stats().lengthMs)
            q.setTargetMs(25)
            read()
            assertTrue(block.all { it == 0.toByte() })
            for (i in 60..63) offer(i)
            repeat(9) { read() }
            assertEquals(1L, q.stats().resets)
            assertEquals(25, q.stats().targetMs)
            q.setTargetMs(0)
            assertTrue(q.stats().targetMs > 25)
        }
    }

    @Test fun slowDeviceOpenSkipsStaleAudio() {
        AudioQueue("fast").use { q ->
            val block = ByteArray(FRAME_BYTES)
            repeat(30) { assertTrue(q.offer(it.toLong(), constant((1000 + it).toShort()), block.size)) }
            q.read(block, 0, block.size)
            assertEquals(24L, q.stats().trimmed)
            assertEquals(1024, shortAt(block, 400).toInt())
            assertEquals(25, q.stats().lengthMs)
        }
    }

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
        val volume = OutputVolume()
        val state = ReceiveState(key, "fast", volume)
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
            fun play(percent: Int, expected: Int) {
                volume.percent = percent
                repeat(40) {
                    val size = writer.wrapInto(frame, buffer)
                    assertTrue(state.accept(buffer, size))
                    state.queue.read(out, 0, out.size)
                }
                assertEquals(expected, shortAt(out, 400).toInt())
            }
            play(50, 500)
            play(300, 3000)
            play(1000, 10000)
            play(0, 0)
            play(100, 1000)
            assertEquals(0L, state.queue.stats().lost)
            assertEquals(0L, state.queue.stats().resets)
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

    @Test fun dampsRecurringFastSpikesOnly() {
        fun target(mode: String): Int {
            val delay = PlayoutDelay(mode)
            delay.arrival(0, 0)
            var rendered = 0L
            for (second in 0..100) {
                rendered = second * 200L
                delay.tick(rendered)
                if (second % 12 == 5) delay.arrival(rendered - 10, rendered)
            }
            return delay.target
        }
        val fast = target("fast")
        val hifi = target("hifi")
        println("recurring spike target fast=$fast hifi=$hifi")
        assertTrue(fast < hifi)
        assertTrue(fast <= 9)
        assertTrue(hifi >= 10)
    }
}
