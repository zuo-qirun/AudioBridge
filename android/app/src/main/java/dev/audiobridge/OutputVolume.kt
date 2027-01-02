package dev.audiobridge

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

// Only the playback thread touches the envelope. Volume changes come from the
// UI, without opening the device again or modifying Android's media volume.
internal class OutputVolume {
    companion object {
        const val Key = "outputVolumePercent"
        const val MaxPercent = 1000
        private const val Ceiling = 30000f

        // Give attenuation, normal boost and high boost a third of the track each.
        fun fromSlider(position: Float): Int = when {
            position <= 1f -> (position * 100).roundToInt()
            position <= 2f -> 100 + ((position - 1) * 40).roundToInt() * 5
            else -> 300 + ((position - 2) * 70).roundToInt() * 10
        }.coerceIn(0, MaxPercent)

        fun toSlider(percent: Int): Float = when {
            percent <= 100 -> percent / 100f
            percent <= 300 -> 1f + (percent - 100) / 200f
            else -> 2f + (percent - 300) / 700f
        }
    }

    @Volatile var percent = 100
        set(value) { field = value.coerceIn(0, MaxPercent) }
    private var gain = 1f

    fun process(samples: ShortArray, pairs: Int) {
        val requested = percent / 100f
        if (requested == 1f && gain == 1f) return
        if (requested == 0f) {
            samples.fill(0, 0, pairs * 2)
            gain = 0f
            return
        }

        // Look ahead only inside the already decoded ~5 ms block. Ramp down
        // before the first unsafe pair, linking channels to preserve the image.
        var peak = 0
        var ramp = pairs
        if (max(requested, gain) > 1f) {
            for (i in 0 until pairs) {
                val level = max(abs(samples[2 * i].toInt()), abs(samples[2 * i + 1].toInt()))
                peak = max(peak, level)
                if (ramp == pairs && level * gain > Ceiling) ramp = i
            }
        }
        // Never attenuate an already loud source below unity to create headroom.
        // Restore gain gradually after transients, including across packet edges.
        val limit = max(1f, Ceiling / max(1, peak))
        val next = min(min(requested, limit), gain + max(0.25f, gain * 0.08f))
        val step = (next - gain) / max(1, ramp)
        for (i in 0 until pairs) {
            val scale = if (i < ramp) gain + (i + 1) * step else next
            samples[2 * i] = (samples[2 * i] * scale).roundToInt().toShort()
            samples[2 * i + 1] = (samples[2 * i + 1] * scale).roundToInt().toShort()
        }
        gain = next
    }
}
