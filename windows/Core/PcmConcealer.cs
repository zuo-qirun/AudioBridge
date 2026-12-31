namespace AudioBridge;

// A short waveform extrapolation for missing PCM only. Use the same period
// for both channels to preserve stereo positioning. Never feed predictions
// back into the history or hold a stale note across a longer outage.
internal sealed class PcmConcealer
{
    const int Frames = 240, History = 4 * Frames, Match = 96, Fade = 48;
    const int Horizon = 3 * Frames;
    readonly short[] history = new short[History * 2];
    int available, period, predicted;

    public void Clear() => available = period = predicted = 0;

    int FindPeriod()
    {
        int best = 0;
        double bestError = double.PositiveInfinity;
        for (int lag = 48; lag <= available - Match; lag++)
        {
            double error = 0;
            for (int j = (History - Match) * 2; j < History * 2; j++)
            {
                double d = history[j] - history[j - lag * 2];
                error += d * d;
                if (error >= bestError) break;
            }
            if (error < bestError)
            {
                best = lag;
                bestError = error;
                if (error == 0) break;
            }
        }
        return best;
    }

    double Predict(int index, int channel)
    {
        if (period == 0 || index >= Horizon) return 0;
        double value = history[(History - period + index % period) * 2 + channel];
        if (index < 16)
        {
            double last = history[History * 2 - 2 + channel];
            value = last + (value - last) * (index + 1) / 16;
        }
        return value * Math.Min(1, (Horizon - 1 - index) / (double)(Horizon - Frames));
    }

    public void Missing(Span<short> pcm)
    {
        if (predicted == 0) period = FindPeriod();
        for (int i = 0; i < Frames; i++)
        {
            pcm[i * 2] = (short)Predict(predicted + i, 0);
            pcm[i * 2 + 1] = (short)Predict(predicted + i, 1);
        }
        predicted = Math.Min(Horizon, predicted + Frames);
    }

    public void Received(Span<short> pcm)
    {
        if (predicted != 0)
        {
            for (int i = 0; i < Fade; i++)
                for (int ch = 0; ch < 2; ch++)
                {
                    int j = 2 * i + ch;
                    double mix = (i + 1) / (double)Fade;
                    pcm[j] = (short)(Predict(predicted + i, ch) * (1 - mix) + pcm[j] * mix);
                }
            Clear();
        }
        history.AsSpan(Frames * 2).CopyTo(history);
        pcm.CopyTo(history.AsSpan((History - Frames) * 2));
        available = Math.Min(History, available + Frames);
    }
}
