namespace AudioBridge;

// Time is in 5 ms packets. Count samples requested by the sound card instead of
// comparing phone and PC timestamps. A late WASAPI wake-up matters just like a
// late radio batch. Keep the peaks, not the packets, for the past minute.
internal sealed class PlayoutDelay
{
    const int History = 60, PerSecond = 200, Limit = 20;
    readonly int[] peaks = new int[History];
    readonly int floor, margin;
    long second, lastMiss = -10000, lastStep, lastGrowth = -100;
    double transit;
    bool started;
    int required;
    public int Target { get; private set; }

    public PlayoutDelay(string mode)
    {
        (Target, floor, margin) = mode switch
        {
            "fast" => (5, 3, 0),
            "hifi" => (10, 7, 1),
            "opus" => (8, 8, 1),
            _ => throw new ArgumentException(nameof(mode))
        };
        required = floor;
    }

    public void Arrival(long sequence, long rendered)
    {
        double sample = rendered - sequence;
        if (!started)
        {
            transit = sample;
            started = true;
        }
        double delta = sample - transit;
        // Follow oscillator drift. Do not let a burst of delayed packets move the baseline.
        transit += Math.Clamp(delta, -4, 4) / 100;
        int peak = (int)Math.Clamp(Math.Ceiling(delta - .4), 0, Limit);
        if (peak > 16) return;
        // Fast mode trims the reserve for moderate spikes which already recur
        // within the recent 18 s window (where the higher target would stay
        // set for a full minute). Rare isolated stalls and Hi-fi/Opus keep the
        // full peak so they remain lossless.
        if (margin == 0 && peak is >= 8 and <= 10)
        {
            int recent = 0;
            for (int i = 1; i <= 18; i++) recent = Math.Max(recent, peaks[(second + History - i) % History]);
            if (recent >= 7) peak--;
        }
        int slot = (int)(second % History);
        peaks[slot] = Math.Max(peaks[slot], peak);
    }

    public void Tick(long rendered)
    {
        long now = rendered / PerSecond;
        if (now == second) return;
        second = now;
        peaks[now % History] = 0;
        int high = 0, runnerUp = 0, recent = 0, shortPeak = 0;
        for (int i = 1; i <= 18; i++)
        {
            recent = Math.Max(recent, peaks[(now + History - i) % History]);
            if (i == 6) shortPeak = recent;
        }
        foreach (var peak in peaks)
        {
            if (peak > high) { runnerUp = high; high = peak; }
            else if (peak > runnerUp) runnerUp = peak;
        }
        // One long stall should not leave every subsequent packet 100 ms behind.
        // Recurrent spikes in distinct seconds justify a larger safety reserve.
        required = Math.Clamp(Math.Max(Math.Min(high, 11), Math.Min(recent, Math.Max(13, runnerUp))) + margin, floor, Limit);
        // One extreme delay on an otherwise quiet link need not inflate the
        // next minute. Keep the second-highest peak and at least 35 ms.
        bool isolated = margin == 0 && high >= 15 && runnerUp <= 9 && shortPeak < high;
        if (isolated) required = Math.Max(7, runnerUp);
        if (Target < required) Target = required;
        else if (margin > 0 && now < 16) return;
        else if (Target > required && rendered - lastMiss >= (isolated ? 1000 : 2000) &&
            rendered - lastStep >= (isolated ? 200 : 600))
        {
            Target--;
            lastStep = rendered;
        }
    }

    public void Miss(long rendered)
    {
        lastMiss = rendered;
        if (rendered - lastGrowth < 20) return;
        Target = Math.Min(Limit, Target + 2);
        lastGrowth = rendered;
    }
}
