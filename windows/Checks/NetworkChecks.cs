using System.Globalization;
using System.Runtime.InteropServices;
using AudioBridge;

// Deterministic virtual time. Use exactly the same Offer/Read path as the WASAPI feed.
// Nonzero PCM markers let us measure actual gaps, including time spent waiting to re-prime.
internal static class NetworkChecks
{
    internal readonly record struct Arrival(int Sequence, double Time);
    internal record Result(double Queue, double Wait, double Tail, long Lost, long Late,
        long Resets, int QuietMs, int LongestMs, int Target, int End, int Peak, int Start);

    static readonly byte[][] Markers = Enumerable.Range(0, 1000).Select(i =>
    {
        var bytes = new byte[AudioQueue.FrameSize];
        MemoryMarshal.Cast<byte, short>(bytes).Fill((short)(16000 + i));
        return bytes;
    }).ToArray();

    internal static Arrival[] Simulate(string profile, double speed, int seconds, int batchSize = 1024)
    {
        int sequence = 0;
        var schedule = new List<Arrival>(seconds * 201);
        for (int batch = 1; ; batch++)
        {
            double t = batch * batchSize / (48 * speed);
            if (t > seconds * 1000) break;
            // Delayed batches can either overtake one another, or stay in
            // order and flush together after the link returns.
            double phase = t % 37000;
            double extra = profile switch
            {
                "steady" or "scheduler" => 0,
                "spike32" => t % 12000 < 24 ? 32 : 0,
                "rare55" => t % 47000 < 60 ? 55 : 0,
                "burst60" => t % 15000 < 70 ? 60 : 0,
                "recovery" => t < 20000 && t % 2500 < 160 ? 125 : 0,
                "outage" => t % 37000 < 310 ? 310 - t % 37000 : 0,
                "loss" or "loss3" => 0,
                "ordered" when t % 12000 >= 6000 => Math.Max(0, 6055 - t % 12000),
                "ordered" => 0,
                "train" when phase >= 10000 && phase < 10284 => 10284 - phase,
                "train" when phase >= 10380 && phase < 10590 => 10590 - phase,
                "train" when phase >= 10680 && phase < 10940 => 10940 - phase,
                "train" when phase >= 11000 && phase < 11673 => 11673 - phase,
                "train" => 0,
                _ => throw new ArgumentException(profile)
            };
            double time = t + 4 + 2 * Math.Sin(batch * .77) + extra;
            if (profile is "ordered" or "train" && schedule.Count > 0)
                time = Math.Max(time, schedule[^1].Time);
            while ((sequence + 1) * 240 <= batch * batchSize)
            {
                int index = sequence++;
                if (profile == "loss" && index % 3023 == 289) continue;
                if (profile == "loss3" && index % 3023 is >= 289 and <= 291) continue;
                schedule.Add(new(index, time));
            }
        }
        return schedule.OrderBy(a => a.Time).ToArray();
    }

    internal static Result Replay(string mode, Arrival[] schedule, int phase, int period = 10, bool lateCallback = false)
    {
        using var q = new AudioQueue(mode) { Gain = 1 };
        var output = new byte[period * 192];
        int received = 0, start = -1, quiet = 0, gap = 0, longest = 0, peak = 0, samples = 0;
        double queue = 0, wait = 0;
        var histogram = new int[501];
        var arrivals = new double[Markers.Length];
        int measured = 0;
        for (int due = phase; due <= schedule[^1].Time; due += period)
        {
            // Delay an occasional 10 ms read by 6 ms, then catch up on the
            // next engine event. The sender clock and packet arrival times stay fixed.
            int t = due + (lateCallback && due % 3700 < period ? 6 : 0);
            while (received < schedule.Length && schedule[received].Time <= t)
            {
                var a = schedule[received++];
                int marker = a.Sequence % Markers.Length;
                arrivals[marker] = a.Time;
                q.Offer(a.Sequence, Markers[marker]);
            }
            q.Read(output, 0, output.Length);
            var stats = q.Stats;
            peak = Math.Max(peak, stats.Target);
            if (stats.Length > 200 || stats.Target > 100) throw new Exception("unbounded queue");
            if (stats.Played == 0) continue;
            samples++;
            queue += stats.Length;
            var pcm = MemoryMarshal.Cast<byte, short>(output);
            for (int ms = 0; ms < period; ms++)
            {
                short sample = pcm[ms * 96 + 48];
                if (sample < 8000)
                {
                    if (start >= 0) { quiet++; longest = Math.Max(longest, ++gap); }
                    continue;
                }
                gap = 0;
                if (start < 0) start = t + ms;
                int marker = sample - 16000;
                if ((uint)marker >= Markers.Length) continue; // fade or concealment
                double age = t - arrivals[marker];
                if (age < 0 || age > 500) continue;
                wait += age;
                histogram[(int)age]++;
                measured++;
            }
        }
        if (measured <= 0) throw new Exception("empty replay");
        int p95 = 0, n = histogram[0];
        while (n < measured * .95) n += histogram[++p95];
        var end = q.Stats;
        return new(queue / samples, wait / measured, p95, end.Lost, end.Late, end.Resets, quiet,
            longest, end.Target, end.Length, peak, start);
    }

    internal static void Soak()
    {
        // Change capture granularity, callback cadence and clock direction.
        // Every row is a full virtual hour on the production read path.
        foreach (var (batch, period, speed) in new[] {
            (240, 5, .999), (480, 10, 1.001), (960, 10, 1.0),
            (1024, 10, .999), (1024, 10, 1.001), (1024, 5, 1.0),
            (1024, 20, 1.0), (2048, 10, 1.0), (2048, 20, .999) })
        {
            var schedule = Simulate("steady", speed, 3600, batch);
            var result = Replay("fast", schedule, period == 20 ? 12 : 2, period);
            Console.WriteLine($"1h batch={batch} callback={period}ms speed={speed} {result}");
            if (result.Resets != 0 || result.QuietMs != 0 || result.Lost != 0 ||
                result.Wait >= Math.Max(45, batch / 48.0 + period + 20) || result.End > 100)
                throw new Exception("Unstable long run");
        }
    }

    internal static Arrival[][] ParseTrace(IEnumerable<string> lines)
    {
        var sessions = new Dictionary<long, List<Arrival>>();
        int lineNumber = 0;
        foreach (string line in lines)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            long session = 0;
            if (p.Length is not (2 or 3) ||
                !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out int sequence) ||
                !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double time) ||
                !double.IsFinite(time) || time < 0 || time > 86400000 ||
                p.Length == 3 && !long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out session))
                throw new InvalidDataException($"Invalid arrival at line {lineNumber}");
            if (!sessions.TryGetValue(session, out var packets)) sessions[session] = packets = [];
            if (packets.Count > 0 && time < packets[^1].Time)
                throw new InvalidDataException($"Time moved backwards within session at line {lineNumber}");
            packets.Add(new(sequence, time));
        }
        // A short abandoned handshake may never contain a complete startup buffer.
        var traces = sessions.Values.Where(s => s.Count >= 10 && s[^1].Time - s[0].Time >= 50)
            .Select(s => s.ToArray()).ToArray();
        if (traces.Length == 0) throw new InvalidDataException("No complete stream in trace");
        if (traces.Length < sessions.Count)
            Console.WriteLine($"Skipped {sessions.Count - traces.Length} short sessions before playout");
        return traces;
    }

    internal static void Run(string[] args)
    {
        var names = new[] { "steady", "scheduler", "spike32", "rare55", "burst60", "recovery", "outage", "loss", "ordered", "train", "loss3" };
        var profiles = args.Length == 0 ? names : args;
        Console.WriteLine("mode trace runs avgQueue avgWait p95Wait lost late resets quietMs longestMs endTarget peakTarget");
        foreach (string profile in profiles)
        {
            bool synthetic = names.Contains(profile);
            var schedules = synthetic ? new[] { 1.0, .999, 1.001 }.Select(speed =>
                Simulate(profile, speed, 180)).ToArray() : ParseTrace(File.ReadLines(profile));
            foreach (string mode in new[] { "fast", "hifi" })
            {
                var runs = schedules.SelectMany(s => new[] { 0, 2, 4, 6, 8 }.Select(phase =>
                    Replay(mode, s, phase, lateCallback: profile == "scheduler"))).ToArray();
                if (synthetic)
                {
                    foreach (var r in runs)
                    {
                        bool ok = profile switch
                        {
                            "steady" => r.Lost == 0 && r.Resets == 0 && r.Wait < (mode == "fast" ? 35 : 55),
                            "scheduler" => r.Lost == 0 && r.Resets == 0 && r.QuietMs == 0 && r.Wait < 55,
                            "spike32" => mode == "hifi" ? r.Lost == 0 : r.Resets <= 1 && r.LongestMs <= 10,
                            "rare55" => r.Resets <= 2 && r.LongestMs <= 15,
                            "burst60" => r.Resets <= 2 && r.LongestMs <= 55,
                            "recovery" => r.Target <= 40 && r.End < 75 && r.LongestMs < 25,
                            "outage" => r.Resets <= 5 && r.LongestMs <= 320 && r.End <= 130,
                            "loss" => r.Lost > 0 && r.Resets == 0 && r.QuietMs == 0,
                            "ordered" => r.Resets <= 2 && r.LongestMs <= 45 && r.Wait < 85,
                            "train" => r.Resets <= 28 && r.LongestMs <= 650 && r.End <= 130 && r.Wait < 112,
                            "loss3" => r.Lost == 36 && r.Resets == 0 && r.LongestMs <= 10,
                            _ => false
                        };
                        if (!ok) throw new Exception($"{profile} {mode}: {r}");
                    }
                }
                Console.WriteLine($"{mode} {Path.GetFileName(profile)} {runs.Length} {runs.Average(r => r.Queue):F1} {runs.Average(r => r.Wait):F1} {runs.Average(r => r.Tail):F1} {runs.Sum(r => r.Lost)} {runs.Sum(r => r.Late)} {runs.Sum(r => r.Resets)} {runs.Sum(r => r.QuietMs)} {runs.Max(r => r.LongestMs)} {runs.Average(r => r.Target):F1} {runs.Max(r => r.Peak)}");
            }
        }
    }
}
