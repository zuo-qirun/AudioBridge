package dev.audiobridge

import android.annotation.SuppressLint
import android.content.AttributionSource
import android.content.Context
import android.content.ContextWrapper
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Process
import android.os.SharedMemory
import android.os.SystemClock
import java.nio.ByteBuffer
import kotlin.system.exitProcess

// Shizuku v13 constructs this Binder in its shell process. It has no network responsibilities.
class Capture(private val context: Context) : ICapture.Stub() {
    private var record: AudioRecord? = null
    private var shared: ByteBuffer? = null

    @SuppressLint("MissingPermission", "WrongConstant")
    @Synchronized override fun start(): String {
        stop()
        return try {
            val shell = object : ContextWrapper(context) {
                override fun getPackageName() = "com.android.shell"
                override fun getOpPackageName() = packageName
                override fun getAttributionSource(): AttributionSource =
                    AttributionSource.Builder(Process.myUid()).setPackageName(packageName).build()
            }
            val format = AudioFormat.Builder().setSampleRate(48000)
                .setChannelMask(AudioFormat.CHANNEL_IN_STEREO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build()
            val minimum = AudioRecord.getMinBufferSize(48000, format.channelMask, format.encoding)
            check(minimum > 0) { "系统不支持 48 kHz 立体声" }
            val input = AudioRecord.Builder().setContext(shell)
                .setAudioSource(MediaRecorder.AudioSource.REMOTE_SUBMIX)
                .setAudioFormat(format).setBufferSizeInBytes(maxOf(7680, minimum * 4)).build()
            record = input
            input.startRecording()
            check(input.recordingState == AudioRecord.RECORDSTATE_RECORDING) { "系统拒绝内录" }
            ""
        } catch (e: Exception) {
            stop()
            "REMOTE_SUBMIX 启动失败 · ${e.message ?: e.javaClass.simpleName}"
        }
    }

    @Synchronized override fun attach(memory: SharedMemory) {
        memory.use {
            check(record != null && shared == null && it.size == BATCH_BYTES)
            shared = it.mapReadWrite()
        }
    }

    // A synchronous call hands ownership of the mapping to the writer until it
    // returns. Drain what the HAL has ready, never wait for a whole batch.
    @Synchronized override fun readBatch(): Int {
        val input = checkNotNull(record)
        val buffer = checkNotNull(shared)
        val deadline = SystemClock.elapsedRealtime() + 1200
        while (true) {
            val n = input.read(buffer, buffer.capacity(), AudioRecord.READ_NON_BLOCKING)
            check(n >= 0) { "内录读取错误 $n" }
            if (n > 0) return n
            check(SystemClock.elapsedRealtime() < deadline) { "内录无数据" }
            SystemClock.sleep(1)
        }
    }

    @Synchronized override fun readFrame(): ByteArray {
        val input = checkNotNull(record)
        val data = ByteArray(FRAME_BYTES)
        val deadline = SystemClock.elapsedRealtime() + 1200
        var size = 0
        while (size < data.size) {
            val n = input.read(data, size, data.size - size, AudioRecord.READ_NON_BLOCKING)
            check(n >= 0) { "内录读取错误 $n" }
            if (n == 0) {
                check(SystemClock.elapsedRealtime() < deadline) { "内录无数据" }
                SystemClock.sleep(1)
            }
            size += n
        }
        return data
    }
    @Synchronized override fun stop() {
        shared?.let(SharedMemory::unmap)
        shared = null
        val input = record ?: return
        record = null
        runCatching { input.stop() }
        input.release()
    }
    override fun destroy() { stop(); exitProcess(0) }
}

// Keep the original binder path for devices which cannot share a mapping.
class CaptureReader(private val capture: ICapture) : AutoCloseable {
    private val mapping = runCatching {
        SharedMemory.create("AudioBridge-PCM", BATCH_BYTES).use { memory ->
            capture.attach(memory)
            memory.mapReadOnly()
        }
    }.getOrNull()
    private val batches = mapping?.let { BatchReader(it, capture::readBatch) }
    val shared get() = batches != null
    fun next() = batches?.next() ?: capture.readFrame()
    override fun close() { mapping?.let(SharedMemory::unmap) }
}

class Encoder : AutoCloseable {
    private external fun create(): Long
    private external fun encode(handle: Long, data: ByteArray): ByteArray?
    private external fun destroy(handle: Long)
    private val handle = create().also { check(it != 0L) }
    fun compress(data: ByteArray) = checkNotNull(encode(handle, data)) { "Opus 编码失败" }
    override fun close() = destroy(handle)
    companion object { init { System.loadLibrary("bridge") } }
}

class Decoder : AutoCloseable {
    private external fun create(): Long
    private external fun nativeDecode(handle: Long, packet: ByteArray, offset: Int, length: Int, pcm: ShortArray): Int
    private external fun destroy(handle: Long)
    private var handle = create().also { check(it != 0L) { "Opus 解码器创建失败" } }
    fun decode(packet: ByteArray, offset: Int, length: Int, pcm: ShortArray): Boolean =
        nativeDecode(handle, packet, offset, length, pcm) > 0
    override fun close() { if (handle != 0L) { destroy(handle); handle = 0L } }
    companion object { init { System.loadLibrary("bridge") } }
}
