package dev.audiobridge

import kotlin.math.abs
import kotlin.random.Random
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class OutputVolumeTest {
    @Test fun sliderAndBounds() {
        val volume = OutputVolume()
        assertEquals(100, volume.percent)
        volume.percent = Int.MIN_VALUE
        assertEquals(0, volume.percent)
        volume.percent = Int.MAX_VALUE
        assertEquals(1000, volume.percent)
        assertEquals(listOf(0, 100, 300, 1000), (0..3).map { OutputVolume.fromSlider(it.toFloat()) })
        val sweep = (0..3000).map { OutputVolume.fromSlider(it / 1000f) }
        assertTrue(sweep.zipWithNext().all { (a, b) -> a <= b })
        for (percent in sweep) assertEquals(percent, OutputVolume.fromSlider(OutputVolume.toSlider(percent)))
    }

    @Test fun exactUnityAndMute() {
        val volume = OutputVolume()
        val samples = shortArrayOf(-32768, 32767, 0, -3, 7, 11)
        val copy = samples.clone()
        volume.process(copy, 3)
        assertArrayEquals(samples, copy)
        volume.percent = 0
        volume.process(copy, 2)
        assertArrayEquals(shortArrayOf(0, 0, 0, 0, 7, 11), copy)
    }

    @Test fun linkedPeakLimiterRecoversWithoutWrappingOrChangingStereoBalance() {
        val volume = OutputVolume().apply { percent = 1000 }
        val block = ShortArray(480)
        fun quiet() {
            for (i in block.indices step 2) { block[i] = 1000; block[i + 1] = -500 }
            volume.process(block, 240)
        }
        repeat(40) { quiet() }
        assertEquals(10000, block[0].toInt())
        assertEquals(-5000, block[1].toInt())
        for (i in block.indices step 2) { block[i] = 1000; block[i + 1] = -500 }
        block[200] = 20000
        block[201] = -10000
        volume.process(block, 240)
        assertTrue(block[0] > block[198])
        assertEquals(30000, block[200].toInt())
        assertEquals(-15000, block[201].toInt())
        quiet()
        assertTrue(block[0] in 1500..1550)
        repeat(40) { quiet() }
        assertEquals(10000, block[0].toInt())
        block[0] = Short.MIN_VALUE
        block[1] = Short.MAX_VALUE
        volume.process(block, 240)
        assertEquals(Short.MIN_VALUE, block[0])
        assertEquals(Short.MAX_VALUE, block[1])
    }

    @Test fun changingGainAcrossCorrectedBlocksPreservesSignsAndBounds() {
        val random = Random(123)
        val volume = OutputVolume()
        repeat(400) { n ->
            val pairs = 239 + n % 3
            val ceiling = random.nextInt(500, 32769)
            val samples = ShortArray(2 * pairs) { random.nextInt(-ceiling, ceiling).toShort() }
            val input = samples.clone()
            volume.percent = random.nextInt(1001)
            volume.process(samples, pairs)
            for (i in samples.indices) {
                assertTrue(input[i] * samples[i] >= 0)
                assertTrue(abs(samples[i].toInt()) <= maxOf(30000, abs(input[i].toInt())))
            }
        }
    }
}
