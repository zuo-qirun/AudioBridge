package dev.audiobridge

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.Process
import android.util.Log
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.locks.LockSupport
import kotlin.concurrent.thread

internal object NativeOutput {
    init { System.loadLibrary("bridge") }
    external fun open(): Long
    external fun ready(handle: Long): Int
    external fun push(handle: Long, chunk: ByteArray): Boolean
    external fun sample(handle: Long, stats: IntArray)
    external fun release(handle: Long)
}

internal class ReceiveState(key: String, mode: String, volume: OutputVolume = OutputVolume()) {
    private val reader = PacketReader(key, mode == "opus")
    val queue = AudioQueue(mode, volume)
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

// Keep the local bind independent of outgoing routes. A VPN can give a
// connected socket a different local address from the one the PC sends to.
// WAIT/SEND cycles inside one control connection reuse the socket and output.
internal class MobileReceiver(
    private val socket: DatagramSocket, private val mode: String, private val peer: InetSocketAddress,
    private val volume: OutputVolume
) : AutoCloseable {
    @Volatile private var current: ReceiveState? = null
    @Volatile var failure: Throwable? = null
    @Volatile var outputInfo = ""
        private set
    private val active = AtomicBoolean(true)
    private val started = AtomicBoolean(false)
    private var playThread: Thread? = null
    private val receiveThread = thread(name = "BridgeRecv") { receiveLoop() }

    fun select(key: String, targetMs: Int) {
        val old = current
        current = ReceiveState(key, mode, volume).also { it.queue.setTargetMs(targetMs) }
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
    fun setTargetMs(ms: Int) { current?.queue?.setTargetMs(ms) }
    fun snapshot(): QueueStats? = current?.queue?.stats()

    private fun receiveLoop() {
        runCatching { Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO) }
        val buffer = ByteArray(1275 + 24)
        val packet = DatagramPacket(buffer, buffer.size)
        while (active.get()) {
            packet.length = buffer.size
            try {
                socket.receive(packet)
            } catch (e: SocketTimeoutException) {
                continue
            } catch (e: Exception) {
                if (active.get()) failure = e
                break
            }
            if (packet.port != peer.port || packet.address != peer.address) continue
            val state = current ?: continue
            try {
                state.accept(buffer, packet.length)
            } catch (e: Throwable) {
                if (active.get()) failure = e
                break
            }
        }
    }

    private fun readChunk(chunk: ByteArray) {
        val state = current
        if (state != null) state.queue.read(chunk, 0, chunk.size) else chunk.fill(0)
    }

    // Only the producer touches JNI. The hardware callback consumes a bounded
    // FIFO and never waits for the network, JVM or the jitter queue's monitor.
    private fun playNative(handle: Long): Boolean {
        val stats = IntArray(5)
        val chunk = ByteArray(FRAME_BYTES)
        var writes = 0
        var last = System.nanoTime()
        try {
            while (active.get()) {
                when (NativeOutput.ready(handle)) {
                    -1 -> return false // Output disconnected. Re-query the new route.
                    0 -> {
                        // A Bluetooth route may prefetch a burst, then take
                        // over 500 ms to start. Avoid reopening mid-startup.
                        val timeout = if (writes < 10) 1_500_000_000L else 500_000_000L
                        if (System.nanoTime() - last > timeout) return false
                        LockSupport.parkNanos(1_000_000)
                        continue
                    }
                }
                readChunk(chunk)
                if (!NativeOutput.push(handle, chunk)) return false
                last = System.nanoTime()
                if (writes++ % 100 == 0) {
                    NativeOutput.sample(handle, stats)
                    val (rate, frames, queued, gaps, xruns) = stats
                    val bufferMs = (frames * 1000 + rate / 2) / rate
                    val fifoMs = (queued * 1000 + rate / 2) / rate
                    outputInfo = "AAudio · ${rate / 1000.0} kHz · 缓冲 $bufferMs ms · 待播 $fifoMs ms · 欠载 ${gaps + xruns}"
                    if (writes == 1) Log.i("AudioBridge", outputInfo)
                }
            }
            return true
        } finally { NativeOutput.release(handle) }
    }

    private fun playLoop() {
        try {
            runCatching { Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO) }
            repeat(2) {
                if (!active.get()) return
                val handle = try { NativeOutput.open() } catch (_: LinkageError) { 0L }
                if (handle == 0L) return playTrack()
                if (playNative(handle)) return
            }
            if (active.get()) playTrack()
        } catch (e: Throwable) {
            if (active.get()) failure = e
        }
    }

    private fun playTrack() {
        var track: AudioTrack? = null
        try {
            val minimum = AudioTrack.getMinBufferSize(48000, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
            if (minimum <= 0) throw IllegalStateException("手机不支持 48 kHz 立体声播放")
            val output = AudioTrack.Builder()
                .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                .setAudioFormat(AudioFormat.Builder().setSampleRate(48000).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build())
                .setBufferSizeInBytes(maxOf(minimum, 10 * FRAME_BYTES))
                .setTransferMode(AudioTrack.MODE_STREAM)
                .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                .build()
            track = output
            // Non-fast mixers may pull 20 ms at once. A 15 ms limit there
            // starves every callback and the network queue grows indefinitely.
            var packets = if (output.performanceMode == AudioTrack.PERFORMANCE_MODE_LOW_LATENCY) 3 else 5
            runCatching { output.setBufferSizeInFrames(packets * AudioQueue.Pairs) }
            var previous = 0
            var writes = 0
            val chunk = ByteArray(FRAME_BYTES)
            output.play()
            while (active.get()) {
                readChunk(chunk)
                var offset = 0
                while (offset < chunk.size && active.get()) {
                    val written = output.write(chunk, offset, chunk.size - offset, AudioTrack.WRITE_BLOCKING)
                    if (written < 0) throw IllegalStateException("播放写入失败 $written")
                    if (written == 0) { Thread.sleep(1); continue }
                    offset += written
                }
                if (writes++ % 100 == 0) {
                    val underruns = output.underrunCount
                    if (underruns > previous && packets < 10) {
                        packets++
                        runCatching { output.setBufferSizeInFrames(packets * AudioQueue.Pairs) }
                    }
                    previous = underruns
                    outputInfo = "AudioTrack · 48 kHz · 缓冲 ${output.bufferSizeInFrames / 48} ms · 欠载 $underruns"
                }
            }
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
