package dev.audiobridge

import android.content.Intent
import android.media.*
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Test
import kotlin.math.sin

// Opt-in only. Uses a disposable pairing issued by windows/Checks on a test emulator.
class BridgeTest {
    @Test fun loopback() {
        val args = InstrumentationRegistry.getArguments()
        val pair = args.getString("pair") ?: return
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        Thread.sleep(1000)
        val tone = ShortArray(48000) { (1200 * sin(it * Math.PI / 48)).toInt().toShort() }
        val track = AudioTrack.Builder().setAudioAttributes(AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(48000).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO).build())
            .setTransferMode(AudioTrack.MODE_STATIC).setBufferSizeInBytes(tone.size * 2).build()
        track.write(tone, 0, tone.size)
        track.setLoopPoints(0, tone.size, -1)
        val service = Intent(ctx, BridgeService::class.java)
        try {
            track.play()
            ctx.startForegroundService(Intent(service).setAction("TEST"))
            Thread.sleep(3500)
            check(status.value.text == "内录有信号") { status.value.toString() }
            for (mode in modes) {
                val request = Intent(service).putExtra("mode", mode)
                if (mode == "fast") request.putExtra("pair", pair)
                ctx.startForegroundService(request)
                Thread.sleep(5000)
                val state = status.value
                android.util.Log.i("BridgeTest", "$mode $state")
                check(state.text == "正在流转" && !state.detail.contains("静音")) { state.toString() }
                ctx.stopService(service)
                Thread.sleep(1000)
            }
        } finally {
            ctx.stopService(service)
            track.release()
        }
    }
}
