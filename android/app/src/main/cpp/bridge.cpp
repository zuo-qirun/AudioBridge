#include <jni.h>
#include <opus.h>

extern "C" JNIEXPORT jlong JNICALL
Java_dev_audiobridge_Encoder_create(JNIEnv *, jobject) {
    int error;
    auto enc = opus_encoder_create(48000, 2, OPUS_APPLICATION_RESTRICTED_LOWDELAY, &error);
    if (!enc) return 0;
    opus_encoder_ctl(enc, OPUS_SET_BITRATE(128000));
    opus_encoder_ctl(enc, OPUS_SET_COMPLEXITY(5));
    return reinterpret_cast<jlong>(enc);
}

extern "C" JNIEXPORT jbyteArray JNICALL
Java_dev_audiobridge_Encoder_encode(JNIEnv *env, jobject, jlong handle, jbyteArray pcm) {
    if (!handle || env->GetArrayLength(pcm) != 960) return nullptr;
    opus_int16 samples[480];
    env->GetByteArrayRegion(pcm, 0, 960, reinterpret_cast<jbyte *>(samples));
    unsigned char packet[1275];
    int n = opus_encode(reinterpret_cast<OpusEncoder *>(handle), samples, 240, packet, sizeof(packet));
    if (n < 1) return nullptr;
    auto out = env->NewByteArray(n);
    if (out) env->SetByteArrayRegion(out, 0, n, reinterpret_cast<jbyte *>(packet));
    return out;
}

extern "C" JNIEXPORT void JNICALL
Java_dev_audiobridge_Encoder_destroy(JNIEnv *, jobject, jlong handle) {
    opus_encoder_destroy(reinterpret_cast<OpusEncoder *>(handle));
}
