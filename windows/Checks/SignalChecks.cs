using System.Diagnostics;
using AudioBridge;

internal static class SignalChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("FAIL " + message);
        Console.WriteLine("PASS " + message);
    }

    // Synthetic sinusoids exercise both stereo channels with independent phases.
    static double Value(double frame, int channel, double hz) =>
        24000 * Math.Sin(2 * Math.PI * hz * frame / 48000 + channel * 1.37);

    static short[] Block(int index, double hz)
    {
        var block = new short[480];
        for (int i = 0; i < block.Length; i++)
            block[i] = (short)Math.Round(Value(index * 240 + i / 2, i % 2, hz));
        return block;
    }

    static void Resample(int count)
    {
        var resampler = new PacketResampler(count);
        var actual = new short[count * 2];
        foreach (int hz in new[] { 1000, 10000, 16000, 19000 })
        {
            double signal = 0, error = 0, baseline = 0;
            for (int b = 0; b < 4; b++)
            {
                var data = Block(b, hz);
                resampler.Write(data, actual, 1, false);
                for (int i = 0; i < actual.Length; i++)
                {
                    int ch = i % 2;
                    double position = i / 2 * 239.0 / (count - 1);
                    double ideal = Value(b * 240 + position, ch, hz);
                    int first = Math.Min((int)position, 238);
                    int j = first * 2 + ch;
                    double linear = data[j] + (data[j + 2] - data[j]) * (position - first);
                    signal += ideal * ideal;
                    error += Math.Pow(actual[i] - ideal, 2);
                    baseline += Math.Pow(linear - ideal, 2);
                }
            }
            double snr = 10 * Math.Log10(signal / error);
            double old = 10 * Math.Log10(signal / baseline);
            Check(snr > 35 && snr > old + 10,
                $"{count} stereo frames {hz} Hz resampling SNR {snr:F1} dB (linear {old:F1} dB)");
        }
        var extreme = Enumerable.Range(0, 480).Select(i => i % 2 == 0 ? short.MaxValue : short.MinValue).ToArray();
        resampler.Write(extreme, actual, 1, false);
        Check(actual.Select((v, i) => v == extreme[i % 2]).All(x => x), "no wrap or channel bleed at full scale");
    }

    public static void Run()
    {
        Resample(239);
        Resample(241);
        using var queue = new AudioQueue("fast") { Gain = 1 };
        var random = new Random(4242);
        var bytes = new byte[960];
        random.NextBytes(bytes);
        byte[] output = new byte[960];
        for (int i = 0; i < 7; i++) queue.Offer(i, bytes);
        queue.Read(output, 0, 960);
        Check(output.SequenceEqual(bytes), "unity PCM bit-exact without correction or loss");
        Check(!queue.Offer(0, bytes) && !queue.Offer(-1, bytes) &&
            !queue.Offer(long.MaxValue, bytes) && !queue.Offer(7, bytes.AsSpan(0, 959)), "reject stale or invalid PCM");
        long jump = long.MaxValue - 200;
        Array.Fill(bytes, (byte)0x37);
        Check(queue.Offer(jump, bytes) && queue.Offer(jump + 1, bytes) && !queue.Offer(jump + 1, bytes),
            "large discontinuity and duplicate");
        queue.Read(output, 0, 960);
        Check(queue.Stats.Length == 5 && queue.Recovery.Trimmed == 6 &&
            output.AsSpan(192).SequenceEqual(bytes.AsSpan(192)), "ring cannot replay stale data");

        foreach (bool permanentlyLost in new[] { true, false })
        {
            using var gap = new AudioQueue("fast") { Gain = 1 };
            for (int i = 0; i < 5; i++) gap.Offer(i, bytes);
            for (int i = 0; i < 6; i++) gap.Read(output, 0, 960);
            if (!permanentlyLost) gap.Offer(5, bytes);
            gap.Offer(6, bytes);
            gap.Read(output, 0, 960);
            Check(gap.Stats is { Lost: 1, Resets: 0 } && gap.Stats.Length == (permanentlyLost ? 0 : 5),
                permanentlyLost ? "do not conceal a lost packet twice" : "recover a late batch without skipping it");
        }

        var plc = new PcmConcealer();
        for (int b = 0; b < 4; b++) plc.Received(Block(b, 440));
        var scratch = new short[480];
        plc.Missing(scratch);
        var expected = Block(4, 440);
        double snr = 10 * Math.Log10(expected.Sum(s => (double)s * s) /
            expected.Zip(scratch, (a,b) => Math.Pow(a - b, 2)).Sum());
        Check(snr > 18, $"5 ms isolated 440 Hz gap SNR {snr:F1} dB");
        for (int i = 0; i < 3; i++) plc.Missing(scratch);
        Check(scratch.All(v => v == 0), "PCM prediction stops after 15 ms");
        var clean = Block(8, 440);
        var recovered = clean.ToArray();
        plc.Received(recovered);
        Check(Math.Abs((int)recovered[0]) < 600 && recovered.AsSpan(96).SequenceEqual(clean.AsSpan(96)),
            "1 ms crossfade back to unmodified PCM");

        // Report time per corrected block, without making CI depend on CPU speed.
        var resampler = new PacketResampler(239);
        for (int i = 0; i < 500; i++) resampler.Write(clean, scratch, 1, false);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 10000; i++) resampler.Write(clean, scratch, 1, false);
        double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 10000;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(allocated == 0, $"resampler {us:F2} us per corrected 5 ms block, zero managed allocation");
    }
}
