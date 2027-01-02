#include <aaudio/AAudio.h>
#include <jni.h>
#include <atomic>
#include <memory>
#include "output_rate.h"

namespace {
// One producer (BridgePlay), one consumer (AAudio). The callback only copies
// ready stereo samples. No JNI, allocation, waits, locks or decoding there.
struct Output {
    static constexpr uint32_t capacity = 4096;
    int16_t ring[capacity * 2]{};
    std::atomic<uint32_t> head{0}, tail{0}, gaps{0};
    std::atomic<bool> failed{false};
    AAudioStream *stream = nullptr;
    int rate = 0, burst = 0, buffer = 0;
    uint32_t minimum = 0, reserve = 0, lastGaps = 0, quietSamples = 0;
    int lastXruns = 0;
    std::unique_ptr<OutputRate> resampler;

    ~Output() {
        if (stream) {
            AAudioStream_requestStop(stream);
            AAudioStream_close(stream);
        }
    }

    static aaudio_data_callback_result_t play(AAudioStream *, void *user, void *data, int32_t frames) {
        auto &s = *static_cast<Output *>(user);
        auto start = s.head.load(std::memory_order_relaxed);
        auto available = s.tail.load(std::memory_order_acquire) - start;
        auto n = std::min(available, uint32_t(frames));
        auto pos = start % capacity;
        auto first = std::min(n, capacity - pos);
        auto *out = static_cast<int16_t *>(data);
        std::memcpy(out, s.ring + pos * 2, first * 4);
        std::memcpy(out + first * 2, s.ring, (n - first) * 4);
        if (n < uint32_t(frames)) {
            std::memset(out + n * 2, 0, (frames - n) * 4);
            s.gaps.fetch_add(1, std::memory_order_relaxed);
        }
        s.head.store(start + n, std::memory_order_release);
        return AAUDIO_CALLBACK_RESULT_CONTINUE;
    }

    bool open() {
        AAudioStreamBuilder *b = nullptr;
        if (AAudio_createStreamBuilder(&b) != AAUDIO_OK) return false;
        AAudioStreamBuilder_setUsage(b, AAUDIO_USAGE_MEDIA);
        AAudioStreamBuilder_setContentType(b, AAUDIO_CONTENT_TYPE_MUSIC);
        AAudioStreamBuilder_setFormat(b, AAUDIO_FORMAT_PCM_I16);
        AAudioStreamBuilder_setChannelCount(b, 2);
        // Let Android choose the output rate. Forcing 48 kHz can disable the
        // fast mixer on a 44.1 kHz Bluetooth route.
        AAudioStreamBuilder_setPerformanceMode(b, AAUDIO_PERFORMANCE_MODE_LOW_LATENCY);
        AAudioStreamBuilder_setSharingMode(b, AAUDIO_SHARING_MODE_EXCLUSIVE);
        AAudioStreamBuilder_setDataCallback(b, play, this);
        AAudioStreamBuilder_setErrorCallback(b, [](AAudioStream *, void *user, aaudio_result_t) {
            static_cast<Output *>(user)->failed.store(true);
        }, this);
        auto result = AAudioStreamBuilder_openStream(b, &stream);
        AAudioStreamBuilder_delete(b);
        if (result != AAUDIO_OK) return false;
        rate = AAudioStream_getSampleRate(stream);
        burst = AAudioStream_getFramesPerBurst(stream);
        if ((rate != 48000 && rate != 44100) || burst <= 0 || burst > rate / 100 ||
            AAudioStream_getChannelCount(stream) != 2 ||
            AAudioStream_getFormat(stream) != AAUDIO_FORMAT_PCM_I16 ||
            AAudioStream_getPerformanceMode(stream) != AAUDIO_PERFORMANCE_MODE_LOW_LATENCY)
            return false;
        buffer = AAudioStream_setBufferSizeInFrames(stream, burst * 2);
        if (buffer <= 0 || buffer > rate / 40) return false;
        if (rate == 44100) resampler = std::make_unique<OutputRate>();
        // The mixer can consume two bursts back-to-back. A single 5 ms
        // packet cannot feed both 176-frame callbacks on a 44.1 kHz route.
        minimum = std::max(2 * burst, rate / 200);
        reserve = minimum;
        // Prime before the first callback. The producer follows the hardware
        // clock and reads the network queue only when room is available.
        tail.store(reserve + 2 * burst);
        return AAudioStream_requestStart(stream) == AAUDIO_OK;
    }

    uint32_t pending() const {
        return tail.load(std::memory_order_relaxed) - head.load(std::memory_order_acquire);
    }
};
}

extern "C" JNIEXPORT jlong JNICALL
Java_dev_audiobridge_NativeOutput_open(JNIEnv *, jobject) {
    auto out = std::make_unique<Output>();
    if (!out->open()) return 0;
    return reinterpret_cast<jlong>(out.release());
}

extern "C" JNIEXPORT jint JNICALL
Java_dev_audiobridge_NativeOutput_ready(JNIEnv *, jobject, jlong handle) {
    auto &out = *reinterpret_cast<Output *>(handle);
    if (out.failed.load()) return -1;
    return out.pending() <= out.reserve ? 1 : 0;
}

extern "C" JNIEXPORT jboolean JNICALL
Java_dev_audiobridge_NativeOutput_push(JNIEnv *env, jobject, jlong handle, jbyteArray chunk) {
    auto &out = *reinterpret_cast<Output *>(handle);
    if (env->GetArrayLength(chunk) != 960 || out.pending() > Output::capacity - 240) return false;
    int16_t input[480], converted[442];
    env->GetByteArrayRegion(chunk, 0, 960, reinterpret_cast<jbyte *>(input));
    uint32_t n = out.resampler ? out.resampler->convert(input, converted) : 240;
    auto *data = out.resampler ? converted : input;
    auto end = out.tail.load(std::memory_order_relaxed);
    auto pos = end % Output::capacity;
    auto first = std::min(n, Output::capacity - pos);
    std::memcpy(out.ring + pos * 2, data, first * 4);
    std::memcpy(out.ring, data + first * 2, (n - first) * 4);
    out.tail.store(end + n, std::memory_order_release);
    return true;
}

extern "C" JNIEXPORT void JNICALL
Java_dev_audiobridge_NativeOutput_sample(JNIEnv *env, jobject, jlong handle, jintArray stats) {
    auto &out = *reinterpret_cast<Output *>(handle);
    auto gaps = out.gaps.load();
    if (gaps != out.lastGaps) {
        out.reserve = std::min<uint32_t>(out.reserve + out.burst, out.rate / 50);
        out.lastGaps = gaps;
        out.quietSamples = 0;
    } else if (++out.quietSamples >= 20) {
        // Producer scheduling recovered. Do not leave startup headroom in
        // the path for the rest of a movie. Called every ~500 ms.
        out.reserve = std::max(out.minimum, out.reserve - out.burst);
        out.quietSamples = 0;
    }
    int xruns = std::max(0, AAudioStream_getXRunCount(out.stream));
    if (xruns > out.lastXruns && out.buffer + out.burst <= out.rate / 40) {
        int size = AAudioStream_setBufferSizeInFrames(out.stream, out.buffer + out.burst);
        if (size > 0) out.buffer = size;
    }
    out.lastXruns = xruns;
    jint values[] = {out.rate, out.buffer, int(out.pending()), int(gaps), xruns};
    env->SetIntArrayRegion(stats, 0, 5, values);
}

extern "C" JNIEXPORT void JNICALL
Java_dev_audiobridge_NativeOutput_release(JNIEnv *, jobject, jlong handle) {
    delete reinterpret_cast<Output *>(handle);
}
