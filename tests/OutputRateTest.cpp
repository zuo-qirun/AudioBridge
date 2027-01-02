// Standalone signal test for the Android output filter. Does not play audio.
#include "../android/app/src/main/cpp/output_rate.h"
#include <cstdio>

int main() {
    constexpr double tau = 6.283185307179586;
    for (int hz : {1000, 16000, 19000, 23000}) {
        OutputRate filter;
        int16_t input[480], output[442];
        int total = 0;
        double signal = 0, error = 0;
        for (int b = 0; b < 200; ++b) {
            for (int i = 0; i < 240; ++i) {
                input[2 * i] = int16_t(std::lrint(20000 * std::sin(tau * hz * (b * 240 + i) / 48000)));
                input[2 * i + 1] = 0;
            }
            int n = filter.convert(input, output);
            if (n != 221 - b % 2) return 1;
            for (int i = 0; i < n; ++i, ++total) {
                if (output[2 * i + 1] != 0) return 2;
                if (total < 100) continue;
                double expected = 20000 * std::sin(tau * hz * (total / 44100.0 - .001));
                signal += expected * expected;
                double diff = output[2 * i] - (hz > 22050 ? 0.0 : expected);
                error += diff * diff;
            }
        }
        if (total != 44100) return 3;
        double db = 10 * std::log10(signal / std::max(1.0, error));
        std::printf("%d Hz %s %.1f dB\n", hz, hz > 22050 ? "rejection" : "SNR", db);
        if (db < 60) return 4;
    }
}
