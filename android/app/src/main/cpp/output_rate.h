#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>

// 48 kHz -> 44.1 kHz. Keep phase and filter history across 5 ms packets.
// The 147 fractional positions repeat exactly every 160 input frames.
class OutputRate {
    static constexpr int taps = 96, phases = 147;
    float weights[phases][taps];
    int16_t history[(taps + 240) * 2]{};
    int phase = 0;

public:
    OutputRate() {
        constexpr double pi = 3.141592653589793, cutoff = 21000.0 / 24000;
        for (int p = 0; p < phases; ++p) {
            double total = 0;
            for (int j = 0; j < taps; ++j) {
                double x = j - (taps / 2 - 1) - double(p) / phases;
                double t = pi * x / (taps / 2);
                double window = .42 + .5 * std::cos(t) + .08 * std::cos(2 * t);
                double h = x == 0 ? cutoff : std::sin(pi * x * cutoff) / (pi * x);
                weights[p][j] = float(h * window);
                total += weights[p][j];
            }
            for (auto &w : weights[p]) w = float(w / total);
        }
    }

    // Input = 240 interleaved stereo frames. Output alternates 221 and 220.
    int convert(const int16_t *input, int16_t *output) {
        std::memcpy(history + taps * 2, input, 960);
        int n = 0;
        for (; phase < 240 * phases; phase += 160) {
            auto *src = history + (phase / phases + 1) * 2;
            const auto &filter = weights[phase % phases];
            float l = 0, r = 0;
            for (int j = 0; j < taps; ++j) {
                l += src[j * 2] * filter[j];
                r += src[j * 2 + 1] * filter[j];
            }
            output[n * 2] = int16_t(std::clamp(std::lrint(l), -32768L, 32767L));
            output[n * 2 + 1] = int16_t(std::clamp(std::lrint(r), -32768L, 32767L));
            ++n;
        }
        phase -= 240 * phases;
        std::memcpy(history, history + 240 * 2, taps * 4);
        return n;
    }
};
