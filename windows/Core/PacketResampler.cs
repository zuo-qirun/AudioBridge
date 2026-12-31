namespace AudioBridge;

// Drift correction needs just two ratios. Precompute normalized windowed-sinc
// coefficients so a correction preserves treble without a filter look-ahead
// buffer. Both channels use the same phase and packet endpoints stay aligned.
internal sealed class PacketResampler
{
    const int Frames = 240, Radius = 12, Taps = 2 * Radius;
    readonly float[] weights;
    readonly int[] first;

    public PacketResampler(int frames)
    {
        weights = new float[frames * Taps];
        first = new int[frames];
        for (int i = 0; i < frames; i++)
        {
            double position = i * (Frames - 1.0) / (frames - 1);
            int start = Math.Clamp((int)position - Radius + 1, 0, Frames - Taps);
            first[i] = start * 2;
            double sum = 0;
            for (int j = 0; j < Taps; j++)
            {
                double x = Math.PI * (start + j - position);
                double w = Math.Abs(x) >= Math.PI * Radius ? 0 :
                    x == 0 ? 1 : Math.Sin(x) / x * Math.Sin(x / Radius) / (x / Radius);
                weights[i * Taps + j] = (float)w;
                sum += w;
            }
            for (int j = 0; j < Taps; j++) weights[i * Taps + j] /= (float)sum;
        }
    }

    public void Write(ReadOnlySpan<short> source, Span<short> dest, float volume, bool ramp)
    {
        for (int i = 0; i < first.Length; i++)
        {
            int k = first[i];
            float l = 0, r = 0;
            for (int j = 0; j < Taps; j++)
            {
                float w = weights[i * Taps + j];
                l += source[k++] * w;
                r += source[k++] * w;
            }
            float gain = ramp && i < 48 ? volume * i / 48 : volume;
            dest[i * 2] = ToSample(l * gain);
            dest[i * 2 + 1] = ToSample(r * gain);
        }
    }

    static short ToSample(float value) =>
        (short)Math.Clamp(MathF.Round(value), short.MinValue, short.MaxValue);
}
