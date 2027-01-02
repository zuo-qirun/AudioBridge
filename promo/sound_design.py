"""Render subtle stereo air sweeps and tap foley, timed to the Bili cut."""
from array import array
from math import exp, sin, pi, sqrt
from random import Random
from pathlib import Path
import wave

rate = 48_000
rng = Random(131)
mix = array('f', [0.0]) * (rate * 30 * 2)


def pan(t, sample, pos):
    i = round(t * rate) * 2
    if 0 <= i < len(mix):
        mix[i] += sample * sqrt((1 - pos) * 0.5)
        mix[i + 1] += sample * sqrt((1 + pos) * 0.5)


def air(t, gain, direction, length):
    # Two moving low-pass cutoffs give the swipe a soft, band-limited edge.
    low = high = 0
    for j in range(round(length * rate)):
        p = j / (rate * length)
        env = exp(-((p - 0.47) / 0.24) ** 2) * sin(pi * p)
        noise = rng.uniform(-1, 1)
        low += (noise - low) * (0.06 + 0.32 * env)
        high += (noise - high) * 0.028
        pan(t + (p - 0.47) * length, (low - high) * env * gain,
            direction * (p * 2 - 1))


def touch(t, gain):
    last = 0
    for j in range(3600):
        x = j / rate
        last += (rng.uniform(-1, 1) - last) * 0.55
        sample = exp(-x * 530) * last + 0.48 * exp(-x * 112) * sin(1780 * x - 6300 * x * x)
        pan(t + x, sample * gain, 0.36)


for moment in [4.5, 9.5, 15, 20.5]:
    air(moment, 0.103, -0.94, 0.74)
air(0.39, 0.092, 0.92, 1.11)
air(25.58, 0.087, -0.8, 1.22)
for moment in [6.51, 8.11, 11.28, 16.84, 18.67, 21.22]:
    touch(moment, 0.155)

folder = Path(__file__).resolve().parent.parent / 'artifacts' / 'media'
folder.mkdir(parents=True, exist_ok=True)
with wave.open(str(folder / 'gestures.wav'), 'wb') as out:
    out.setparams((2, 2, rate, 0, 'NONE', 'not compressed'))
    out.writeframes(array('h', (round(v * 32767) for v in mix)).tobytes())
