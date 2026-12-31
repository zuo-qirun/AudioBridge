package dev.audiobridge

import java.nio.ByteBuffer

const val FRAME_BYTES = 960
const val BATCH_BYTES = 8192

// The HAL can give us 4096 bytes (1024 stereo samples) or an arbitrary
// partial block. Preserve the tail for the next 5 ms packet without padding.
internal class BatchReader(private val buffer: ByteBuffer, private val fill: () -> Int) {
    private val frame = ByteArray(FRAME_BYTES)
    init { buffer.limit(0) }

    // The result belongs to this reader and is valid until the next call.
    fun next(): ByteArray {
        var offset = 0
        while (offset < frame.size) {
            if (!buffer.hasRemaining()) {
                val n = fill()
                check(n in 4..buffer.capacity() && n % 4 == 0) { "无效的内录数据长度 $n" }
                buffer.position(0)
                buffer.limit(n)
            }
            val take = minOf(frame.size - offset, buffer.remaining())
            buffer.get(frame, offset, take)
            offset += take
        }
        return frame
    }
}
