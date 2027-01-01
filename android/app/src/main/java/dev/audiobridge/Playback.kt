package dev.audiobridge

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.SocketTimeoutException
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread

internal class ReceiveState(key: String, mode: String) {
    private val reader = PacketReader(key, mode == "opus")
    val queue = AudioQueue(mode)
    private val plain = ByteArray(1275)
    @Volatile var lastPacket = System.nanoTime()
    @Volatile var packets = 0L

    @Synchronized
    fun accept(packet: ByteArray, size: Int): Boolean {
        val sequence = reader.open(packet, size, plain)
        if (sequence < 0) return false
        if (!queue.offer(sequence, plain, size - 24)) return false
        lastPacket = System.nanoTime()
        packets++
        return true
    }

    fun close() = queue.close()
}

// Plays the computer stream received on an already connected UDP socket.
// WAIT/SEND cycles inside one control connection reuse the socket and output.
internal class MobileReceiver(private val socket: DatagramSocket, private val mode: String) : AutoCloseable {
    @Volatile private var current: ReceiveState? = null
    @Volatile var failure: Throwable? = null
    private val active = AtomicBoolean(true)
    private val started = AtomicBoolean(false)
    private var playThread: Thread? = null
    private val receiveThread = thread(name = "BridgeRecv") { receiveLoop() }

    fun select(key: String) {
        val old = current
        current = ReceiveState(key, mode)
        old?.close()
        if (started.compareAndSet(false, true)) playThread = thread(name = "BridgePlay") { playLoop() }
    }

    fun clear() {
        val old = current
        current = null
        old?.close()
    }

    val starved: Boolean
        get() {
            val state = current ?: return false
            return System.nanoTime() - state.lastPacket > 3_000_000_000L
        }
    val packets: Long get() = current?.packets ?: 0L
    fun snapshot(): QueueStats? = current?.queue?.stats()

    private fun receiveLoop() {
        val buffer = ByteArray(1275 + 24)
        while (active.get()) {
            val packet = DatagramPacket(buffer, buffer.size)
            try {
                socket.receive(packet)
            } catch (e: SocketTimeoutException) {
                continue
            } catch (e: Exception) {
                if (active.get()) failure = e
                break
            }
            val state = current ?: continue
            try {
                state.accept(buffer, packet.length)
            } catch (e: Throwable) {
                if (active.get()) failure = e
                break
            }
        }
    }

    private fun playLoop() {
        var track: AudioTrack? = null
        try {
            val minimum = AudioTrack.getMinBufferSize(48000, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
            if (minimum <= 0) throw IllegalStateException("手机不支持 48 kHz 立体声播放")
            val output = AudioTrack.Builder()
                .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                .setAudioFormat(AudioFormat.Builder().setSampleRate(48000).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build())
                .setBufferSizeInBytes(maxOf(minimum, 4 * FRAME_BYTES))
                .setTransferMode(AudioTrack.MODE_STREAM)
                .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                .build()
            track = output
            val chunk = ByteArray(2 * FRAME_BYTES)
            output.play()
            while (active.get()) {
                val state = current
                if (state != null) state.queue.read(chunk, 0, chunk.size) else chunk.fill(0)
                var offset = 0
                while (offset < chunk.size && active.get()) {
                    val written = output.write(chunk, offset, chunk.size - offset, AudioTrack.WRITE_BLOCKING)
                    if (written < 0) throw IllegalStateException("播放写入失败 $written")
                    if (written == 0) { Thread.sleep(1); continue }
                    offset += written
                }
            }
        } catch (e: Throwable) {
            if (active.get()) failure = e
        } finally {
            track?.let {
                runCatching { it.pause() }
                runCatching { it.flush() }
                runCatching { it.stop() }
                runCatching { it.release() }
            }
        }
    }

    override fun close() {
        if (!active.getAndSet(false)) return
        clear()
        runCatching { socket.close() }
        runCatching { receiveThread.join(1000) }
        runCatching { playThread?.join(1500) }
    }
}
