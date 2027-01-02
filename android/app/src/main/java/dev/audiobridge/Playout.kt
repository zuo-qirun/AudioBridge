package dev.audiobridge

import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sign

// Kotlin port of the Windows receive path (AudioQueue, PlayoutDelay,
// PacketResampler, PcmConcealer). The clock is System.nanoTime for arrivals
// and output bytes for rendered time; the audio device supplies the pace.

internal data class QueueStats(
    val lengthMs: Int, val targetMs: Int, val played: Long, val lost: Long,
    val late: Long, val resets: Long, val waitingMs: Long, val trimmed: Long, val meanWaitMs: Double
)

internal class PlayoutDelay(mode: String) {
    companion object { const val History = 60; const val PerSecond = 200; const val Limit = 20 }
    private val peaks = IntArray(History)
    private val floor: Int
    private val margin: Int
    private var second = 0L
    private var lastMiss = -10000L
    private var lastStep = 0L
    private var lastGrowth = -100L
    private var transit = 0.0
    private var started = false
    private var required: Int
    var target: Int
        private set

    init {
        when (mode) {
            "fast" -> { target = 5; floor = 3; margin = 0 }
            "hifi" -> { target = 10; floor = 7; margin = 1 }
            "opus" -> { target = 8; floor = 8; margin = 1 }
            else -> throw IllegalArgumentException(mode)
        }
        required = floor
    }

    fun arrival(sequence: Long, rendered: Long) {
        val sample = rendered - sequence
        if (!started) { transit = sample.toDouble(); started = true }
        val delta = sample - transit
        // Follow oscillator drift. Do not let a burst of delayed packets move the baseline.
        transit += delta.coerceIn(-4.0, 4.0) / 100.0
        var peak = ceil(delta - 0.4).toInt().coerceIn(0, Limit)
        if (peak > 16) return
        // Fast mode trims the reserve for moderate spikes which already recur
        // within the recent 18 s window (where the higher target would stay
        // set for a full minute). Rare isolated stalls and Hi-fi/Opus keep the
        // full peak so they remain lossless. Mirrors Windows PlayoutDelay.
        if (margin == 0 && peak in 8..10) {
            var recent = 0
            for (i in 1..18) recent = max(recent, peaks[((second + History - i) % History).toInt()])
            if (recent >= 7) peak--
        }
        val slot = (second % History).toInt()
        peaks[slot] = max(peaks[slot], peak)
    }

    fun tick(rendered: Long) {
        val now = rendered / PerSecond
        if (now == second) return
        second = now
        peaks[(now % History).toInt()] = 0
        var high = 0
        var runnerUp = 0
        var recent = 0
        var shortPeak = 0
        for (i in 1..18) {
            recent = max(recent, peaks[((now + History - i) % History).toInt()])
            if (i == 6) shortPeak = recent
        }
        for (peak in peaks) {
            if (peak > high) { runnerUp = high; high = peak }
            else if (peak > runnerUp) runnerUp = peak
        }
        // One long stall should not leave every subsequent packet 100 ms behind.
        required = (max(min(high, 11), min(recent, max(13, runnerUp))) + margin).coerceIn(floor, Limit)
        val isolated = margin == 0 && high >= 15 && runnerUp <= 9 && shortPeak < high
        if (isolated) required = max(7, runnerUp)
        if (target < required) target = required
        else if (margin > 0 && now < 16) return
        else if (target > required && rendered - lastMiss >= (if (isolated) 1000 else 2000) &&
            rendered - lastStep >= (if (isolated) 200 else 600)) {
            target--
            lastStep = rendered
        }
    }

    fun miss(rendered: Long) {
        lastMiss = rendered
        if (rendered - lastGrowth < 20) return
        target = min(Limit, target + 2)
        lastGrowth = rendered
    }
}

internal class PacketResampler(frames: Int) {
    companion object { const val Frames = 240; const val Radius = 12; const val Taps = 2 * Radius }
    private val weights = FloatArray(frames * Taps)
    private val first = IntArray(frames)

    init {
        for (i in 0 until frames) {
            val position = i * (Frames - 1.0) / (frames - 1)
            val start = (position.toInt() - Radius + 1).coerceIn(0, Frames - Taps)
            first[i] = start * 2
            var sum = 0.0
            for (j in 0 until Taps) {
                val x = Math.PI * (start + j - position)
                val w = if (abs(x) >= Math.PI * Radius) 0.0 else if (x == 0.0) 1.0
                    else Math.sin(x) / x * Math.sin(x / Radius) / (x / Radius)
                weights[i * Taps + j] = w.toFloat()
                sum += w
            }
            for (j in 0 until Taps) weights[i * Taps + j] /= sum.toFloat()
        }
    }

    fun write(source: ShortArray, dest: ShortArray, ramp: Boolean) {
        for (i in first.indices) {
            var k = first[i]
            var l = 0f
            var r = 0f
            for (j in 0 until Taps) {
                val w = weights[i * Taps + j]
                l += source[k++] * w
                r += source[k++] * w
            }
            val gain = if (ramp && i < 48) i / 48f else 1f
            dest[i * 2] = ToSample(l * gain)
            dest[i * 2 + 1] = ToSample(r * gain)
        }
    }

    private fun ToSample(value: Float): Short {
        val rounded = Math.rint(value.toDouble())
        return when {
            rounded > Short.MAX_VALUE -> Short.MAX_VALUE
            rounded < Short.MIN_VALUE -> Short.MIN_VALUE
            else -> rounded.toInt().toShort()
        }
    }
}

internal class PcmConcealer {
    companion object { const val Frames = 240; const val History = 4 * Frames; const val Match = 96; const val Fade = 48; const val Horizon = 3 * Frames }
    private val history = ShortArray(History * 2)
    private var available = 0
    private var period = 0
    private var predicted = 0

    fun clear() { available = 0; period = 0; predicted = 0 }

    private fun findPeriod(): Int {
        var best = 0
        var bestError = Double.POSITIVE_INFINITY
        for (lag in 48..(available - Match)) {
            var error = 0.0
            var j = (History - Match) * 2
            while (j < History * 2) {
                val d = (history[j] - history[j - lag * 2]).toDouble()
                error += d * d
                if (error >= bestError) break
                j++
            }
            if (error < bestError) {
                best = lag
                bestError = error
                if (error == 0.0) break
            }
        }
        return best
    }

    private fun predict(index: Int, channel: Int): Double {
        if (period == 0 || index >= Horizon) return 0.0
        var value = history[(History - period + index % period) * 2 + channel].toDouble()
        if (index < 16) {
            val last = history[History * 2 - 2 + channel].toDouble()
            value = last + (value - last) * (index + 1) / 16
        }
        return value * min(1.0, (Horizon - 1 - index).toDouble() / (Horizon - Frames))
    }

    fun missing(pcm: ShortArray) {
        if (predicted == 0) period = findPeriod()
        for (i in 0 until Frames) {
            pcm[i * 2] = predict(predicted + i, 0).toInt().toShort()
            pcm[i * 2 + 1] = predict(predicted + i, 1).toInt().toShort()
        }
        predicted = min(Horizon, predicted + Frames)
    }

    fun received(pcm: ShortArray) {
        if (predicted != 0) {
            for (i in 0 until Fade) {
                for (ch in 0..1) {
                    val j = 2 * i + ch
                    val mix = (i + 1).toDouble() / Fade
                    pcm[j] = (predict(predicted + i, ch) * (1 - mix) + pcm[j] * mix).toInt().toShort()
                }
            }
            clear()
        }
        System.arraycopy(history, Frames * 2, history, 0, (History - Frames) * 2)
        System.arraycopy(pcm, 0, history, (History - Frames) * 2, Frames * 2)
        available = min(History, available + Frames)
    }
}

// One packet is 240 stereo sample pairs, or 5 ms. Only forced backlog trims
// can advance the cursor outside the rendering callback.
internal class AudioQueue(mode: String, private val volume: OutputVolume = OutputVolume()) : AutoCloseable {
    companion object {
        const val FrameSize = FRAME_BYTES
        const val Pairs = 240
        private const val AutoLimit = 40
        private const val Capacity = 100
        const val MinTargetMs = 10
        const val MaxTargetMs = 300
        fun normalizeTarget(ms: Int) = if (ms <= 0) 0 else (ms.coerceIn(MinTargetMs, MaxTargetMs) + 2) / 5 * 5
        private val Shorter = PacketResampler(Pairs - 1)
        private val Longer = PacketResampler(Pairs + 1)
    }

    private val opus = mode == "opus"
    private val delay = PlayoutDelay(mode)
    private val fast = mode == "fast"
    private val deadband = if (fast) 0.4 else 0.6
    private val decoder: Decoder? = if (opus) Decoder() else null
    private val conceal = PcmConcealer()
    private val packets = ByteArray(Capacity * 1275)
    private val sizes = IntArray(Capacity)
    private val arrivals = LongArray(Capacity)
    private val pcm = ShortArray(Pairs * 2)
    private val outSamples = ShortArray(Pairs * 2 + 2)
    private val output = ByteArray(FrameSize + 4)

    private var next = 0L
    private var played = 0L
    private var lost = 0L
    private var late = 0L
    private var resets = 0L
    private var renderedBytes = 0L
    private var waiting = 0L
    private var trimmed = 0L
    private var waitNanos = 0L
    private var firstArrival = -1L
    private var lastResume = -400L
    private var newest = -1L
    private var catchUpUntil = 0L
    private var stalled = 0
    private var readSize = 0
    private var count = 0
    private var outOffset = 0
    private var outLength = 0
    private var consecutiveMisses = 0
    private var held = 0
    private var primed = false
    private var fadeIn = false
    private var resuming = false
    private var realign = false
    private var manual = 0
    private val target get() = if (manual == 0) delay.target else manual
    private var depth = 0.0
    private var correction = 0.0

    @Synchronized
    fun setTargetMs(ms: Int) {
        val value = normalizeTarget(ms) / 5
        if (value == manual) return
        manual = value
        realign = firstArrival >= 0
    }

    @Synchronized
    fun stats() = QueueStats(
        count * 5, target * 5, played, lost, late, resets, waiting * 5, trimmed,
        waitNanos / 1_000_000.0 / max(1, played - lost)
    )

    private fun advance(to: Long) {
        var s = next
        while (s < to && count != 0) {
            val slot = (s % Capacity).toInt()
            if (sizes[slot] != 0) { count--; trimmed++; sizes[slot] = 0 }
            s++
        }
        next = to
    }

    @Synchronized
    fun offer(sequence: Long, packet: ByteArray, length: Int): Boolean {
        if (sequence < 0 || sequence >= Long.MAX_VALUE - 100 || length !in 1..1275 ||
            (!opus && length != FrameSize) || packet.size < length) return false
        if (sequence < next) { late++; return false }
        val limit = if (manual == 0) AutoLimit else Capacity
        if (sequence - next >= limit) {
            // During recovery the radio can deliver a long backlog all at
            // once. Slide the window instead of cutting it to a random
            // length depending on how many times it wrapped.
            val contiguous = resuming && count == limit && sequence - next == limit.toLong()
            advance(sequence - (if (contiguous) limit else target) + 1)
            if (!resuming) resets++
            primed = false
            resuming = true
            fadeIn = true
            conceal.clear()
        }
        val slot = (sequence % Capacity).toInt()
        if (sizes[slot] != 0) return false
        System.arraycopy(packet, 0, packets, slot * 1275, length)
        arrivals[slot] = System.nanoTime()
        sizes[slot] = length
        newest = max(newest, sequence)
        count++
        if (firstArrival < 0) firstArrival = renderedBytes / FrameSize
        delay.arrival(sequence, renderedBytes / FrameSize - firstArrival)
        return true
    }

    // Low-pass the queue depth to follow clock drift without following each radio burst.
    // Stretch or shorten by at most one stereo sample per packet (0.42%).
    private fun outputPairs(): Int {
        depth += (count - depth) / 100.0
        val reserve = when {
            manual != 0 -> 0.0
            target <= 5 && readSize <= 2 * FrameSize -> 0.25
            else -> 1.0
        }
        val error = target + reserve - depth
        if (abs(error) <= deadband) return Pairs
        correction += ((error - deadband * sign(error)) * 0.45).coerceIn(-1.0, 1.0)
        val extra = correction.toInt()
        correction -= extra
        return Pairs + extra
    }

    private fun fill() {
        outOffset = 0
        outLength = FrameSize
        val rendered = if (firstArrival < 0) 0L else renderedBytes / FrameSize - firstArrival
        delay.tick(rendered)
        // Only counting present slots misses the time occupied by gaps in
        // sparse, delayed batches. Limit their span during the first 100 ms.
        if (resuming && stalled >= 36 && count >= 2 && newest - next + 1 > count + 3)
            catchUpUntil = rendered + 20
        if (fast && manual == 0 && rendered < catchUpUntil) {
            val live = newest + 1 - (target + 2).coerceIn(10, 16)
            if (next < live) {
                advance(live)
                fadeIn = true
                held = 0
                consecutiveMisses = 0
                conceal.clear()
                depth = count.toDouble()
            }
        }
        // A slow device open can leave 100+ ms queued before the first
        // callback. Clock correction only drains ~4 ms/s. Skip stale audio
        // once, but don't follow each normal capture or Wi-Fi burst.
        val behind = count > target + 6 && (manual != 0 || played == 0L ||
            (primed && depth > target + 6 && count > target + 8))
        if (realign || behind) {
            val keep = if (realign || manual != 0) target else target + 1
            while (count > keep) advance(next + 1)
            primed = false
            resuming = false
            realign = false
            fadeIn = true
            conceal.clear()
        }
        if (!primed) {
            val largeFirstBatch = manual == 0 && !resuming && count >= target + 3 &&
                rendered < (1 + readSize / FrameSize).coerceIn(3, 5).toLong()
            if (largeFirstBatch || count < (if (resuming && manual == 0) 2 else target)) {
                if (resuming) { waiting++; stalled++ }
                output.fill(0, 0, outLength)
                return
            }
            if (resuming) {
                // Retain a little more of a burst if several stalls occur
                // within two seconds. After 350 ms of silence, skip stale
                // audio and return close to the live edge immediately.
                val keep = if (manual != 0) target else if (stalled >= 70) target.coerceIn(14, 20)
                    else if (rendered - lastResume < 400) 35 else 26
                while (count > keep) advance(next + 1)
                lastResume = rendered
                stalled = 0
            }
            while (sizes[(next % Capacity).toInt()] == 0) next++
            primed = true
            resuming = false
            depth = count.toDouble()
            correction = 0.0
            held = 0
            consecutiveMisses = 0
        }

        if (held != 0 && count > 0) {
            // If a held packet really was lost, its time has already been
            // covered by concealment. Do not synthesize the same gap twice.
            while (held > 0 && sizes[(next % Capacity).toInt()] == 0) { next++; held-- }
            held = 0
        }

        played++
        val slot = (next % Capacity).toInt()
        val present = sizes[slot] != 0
        val dataOffset = slot * 1275
        val dataLength = sizes[slot]
        if (!present) {
            lost++
            consecutiveMisses++
            // Isolated loss with later data already queued does not imply
            // a slow link. Reordering is measured separately by arrival().
            if (count == 0) delay.miss(rendered)
            // An empty queue can mean that a whole batch is late. Hold its
            // sequence number so we can still play it when the batch arrives.
            if (count != 0) next++
            else {
                held++
                if (consecutiveMisses >= 3) {
                    primed = false
                    resuming = true
                    resets++
                }
            }
        } else {
            waitNanos += System.nanoTime() - arrivals[slot]
            sizes[slot] = 0
            count--
            next++
            consecutiveMisses = 0
        }

        if (decoder != null) {
            val decoded = try { decoder.decode(packets, dataOffset, dataLength, pcm) }
                catch (e: Throwable) { false }
            if (!decoded) pcm.fill(0)
        } else if (present) {
            for (i in 0 until Pairs * 2) {
                val o = dataOffset + i * 2
                pcm[i] = ((packets[o].toInt() and 255) or ((packets[o + 1].toInt() and 255) shl 8)).toShort()
            }
            conceal.received(pcm)
        } else {
            conceal.missing(pcm)
        }

        val pairs = if (present) outputPairs() else Pairs
        outLength = pairs * 4
        val ramp = present && fadeIn
        if (present) fadeIn = false
        if (pairs != Pairs) {
            (if (pairs > Pairs) Longer else Shorter).write(pcm, outSamples, ramp)
        } else {
            System.arraycopy(pcm, 0, outSamples, 0, Pairs * 2)
            if (ramp) for (i in 0 until 48) {
                val g = i / 48f
                outSamples[i * 2] = (pcm[i * 2] * g).toInt().toShort()
                outSamples[i * 2 + 1] = (pcm[i * 2 + 1] * g).toInt().toShort()
            }
        }
        volume.process(outSamples, pairs)
        for (i in 0 until pairs * 2) {
            val v = outSamples[i].toInt()
            output[i * 2] = v.toByte()
            output[i * 2 + 1] = (v shr 8).toByte()
        }
    }

    @Synchronized
    fun read(buffer: ByteArray, start: Int, count: Int): Int {
        readSize = count
        var written = 0
        while (written < count) {
            if (outOffset == outLength) fill()
            val n = min(count - written, outLength - outOffset)
            System.arraycopy(output, outOffset, buffer, start + written, n)
            outOffset += n
            written += n
            renderedBytes += n
        }
        return count
    }

    @Synchronized
    override fun close() { decoder?.close() }
}
