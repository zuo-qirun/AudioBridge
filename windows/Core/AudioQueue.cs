using System.Diagnostics;
using System.Runtime.InteropServices;
using Concentus;
using NAudio.Wave;

namespace AudioBridge;

// One packet is 240 stereo sample pairs, or 5 ms. Only forced backlog trims
// can advance the cursor outside the rendering callback.
public sealed class AudioQueue : IWaveProvider, IDisposable
{
    public const int FrameSize = 960;
    const int Pairs = 240, AutoLimit = 40, Capacity = 100;
    public const int MinTargetMs = 10, MaxTargetMs = 300;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    static readonly PacketResampler Shorter = new(Pairs - 1), Longer = new(Pairs + 1);
    static AudioQueue() { } // Precompute filters before starting WASAPI.
    readonly object gate = new();
    readonly byte[] packets = new byte[Capacity * 1275];
    readonly int[] sizes = new int[Capacity];
    readonly long[] arrivals = new long[Capacity];
    readonly IOpusDecoder? decoder;
    readonly PlayoutDelay delay;
    readonly bool fast;
    readonly double deadband;
    readonly PcmConcealer conceal = new();
    readonly short[] pcm = new short[Pairs * 2];
    readonly byte[] output = new byte[FrameSize + 4];
    long next, played, lost, late, resets, renderedBytes, waiting, trimmed, waitTicks;
    long firstArrival = -1;
    long firstPacketTick, firstReadTick, lastCallback;
    long lastResume = -400;
    long newest = -1, catchUpUntil;
    int stalled;
    int readSize;
    int count, offset, length, consecutiveMisses, held;
    bool primed, fadeIn, resuming, realign;
    int manual;
    int Target => manual == 0 ? delay.Target : manual;
    double depth, correction;
    public volatile float Gain = .7f;

    public AudioQueue(string mode)
    {
        delay = new(mode);
        fast = mode == "fast";
        deadband = fast ? .4 : .6;
        if (mode == "opus") decoder = OpusCodecFactory.CreateDecoder(48000, 2);
    }

    public (int Length, int Target, long Played, long Lost, long Late, long Resets) Stats
    {
        get { lock (gate) return (count * 5, Target * 5, played, lost, late, resets); }
    }

    public static int NormalizeTarget(int ms) => ms <= 0 ? 0 :
        (Math.Clamp(ms, MinTargetMs, MaxTargetMs) + 2) / 5 * 5;

    // Zero selects adaptive playout. Apply a new target on the audio thread:
    // waiting for oscillator correction alone would take tens of seconds.
    public void SetTargetMs(int ms)
    {
        int value = NormalizeTarget(ms) / 5;
        lock (gate)
        {
            if (manual == value) return;
            manual = value;
            realign = firstArrival >= 0;
        }
    }

    internal (long Packet, long Read) Startup
    {
        get { lock (gate) return (firstPacketTick, firstReadTick); }
    }

    public (long WaitingMs, long Trimmed, double MeanWaitMs) Recovery
    {
        get
        {
            lock (gate) return (waiting * 5, trimmed,
                waitTicks * 1000.0 / Stopwatch.Frequency / Math.Max(1, played - lost));
        }
    }

    // All live slots belong to [next, next + Capacity). Skip even very large
    // discontinuities in bounded time and never alias a stale ring slot.
    void Advance(long to)
    {
        for (long s = next; s < to && count != 0; s++)
        {
            int slot = (int)(s % Capacity);
            if (sizes[slot] != 0) { count--; trimmed++; sizes[slot] = 0; }
        }
        next = to;
    }

    public bool Offer(long sequence, ReadOnlySpan<byte> packet)
    {
        if (sequence < 0 || sequence >= long.MaxValue - 100 || packet.Length is < 1 or > 1275 ||
            (decoder == null && packet.Length != FrameSize)) return false;
        lock (gate)
        {
            if (sequence < next) { late++; return false; }
            int limit = manual == 0 ? AutoLimit : Capacity;
            if (sequence - next >= limit)
            {
                // During recovery the radio can deliver a long backlog all at
                // once. Slide the window instead of cutting it to a random
                // length depending on how many times it wrapped.
                bool contiguous = resuming && count == limit && sequence - next == limit;
                Advance(sequence - (contiguous ? limit : Target) + 1);
                if (!resuming) resets++;
                primed = false;
                resuming = fadeIn = true;
                conceal.Clear();
            }
            int slot = (int)(sequence % Capacity);
            if (sizes[slot] != 0) return false;
            packet.CopyTo(packets.AsSpan(slot * 1275));
            arrivals[slot] = Stopwatch.GetTimestamp();
            sizes[slot] = packet.Length;
            newest = Math.Max(newest, sequence);
            count++;
            if (firstArrival < 0)
            {
                firstArrival = renderedBytes / FrameSize;
                firstPacketTick = arrivals[slot];
            }
            delay.Arrival(sequence, renderedBytes / FrameSize - firstArrival);
            return true;
        }
    }

    // Low-pass the queue depth to follow clock drift without following each radio burst.
    // Stretch or shorten by at most one stereo sample per packet (0.42%).
    int OutputPairs()
    {
        depth += (count - depth) / 100.0;
        // Reserve a packet for the second half of a 10 ms WASAPI read. On
        // consistently quiet links the adaptive controller needs less headroom.
        double reserve = manual != 0 ? 0 : Target <= 5 && readSize <= 2 * FrameSize ? .25 : 1;
        double error = Target + reserve - depth;
        if (Math.Abs(error) <= deadband) return Pairs;
        correction += Math.Clamp((error - deadband * Math.Sign(error)) * .45, -1, 1);
        int extra = (int)correction;
        correction -= extra;
        return Pairs + extra;
    }

    void Fill()
    {
        offset = 0;
        length = FrameSize;
        // A ready device may render silence while the phone is starting up.
        // The jitter history and warm-up start at the first received packet.
        long rendered = firstArrival < 0 ? 0 : renderedBytes / FrameSize - firstArrival;
        delay.Tick(rendered);
        // After a long outage packets may arrive in several sparse bursts.
        // Counting only present slots can hide hundreds of ms of missing
        // audio. For 100 ms after resuming, bound the sequence span too.
        if (resuming && stalled >= 36 && count >= 2 && newest - next + 1 > count + 3)
            catchUpUntil = rendered + 20;
        if (fast && manual == 0 && rendered < catchUpUntil)
        {
            long live = newest + 1 - Math.Clamp(Target + 2, 10, 16);
            if (next < live)
            {
                Advance(live);
                fadeIn = true;
                held = consecutiveMisses = 0;
                conceal.Clear();
                depth = count;
            }
        }
        if (realign || (manual != 0 && count > Target + 6))
        {
            while (count > Target) Advance(next + 1);
            primed = resuming = realign = false;
            fadeIn = true;
            conceal.Clear();
        }
        if (!primed)
        {
            // A first 2048-pair HAL burst supplies only eight whole packets.
            // Leave room for the partial packet and callback quantization.
            bool largeFirstBatch = manual == 0 && !resuming && count >= Target + 3 &&
                rendered < Math.Clamp(1 + readSize / FrameSize, 3, 5);
            if (largeFirstBatch || count < (resuming && manual == 0 ? 2 : Target))
            {
                if (resuming) { waiting++; stalled++; }
                output.AsSpan().Clear();
                return;
            }
            if (resuming)
            {
                // Retain a little more of a burst if several stalls occur
                // within two seconds. After 350 ms of silence, skip stale
                // audio and return close to the live edge immediately.
                int keep = manual != 0 ? Target : stalled >= 70 ? Math.Clamp(Target, 14, 20) :
                    rendered - lastResume < 400 ? 35 : 26;
                while (count > keep) Advance(next + 1);
                lastResume = rendered;
                stalled = 0;
            }
            while (sizes[next % Capacity] == 0) next++;
            primed = true;
            resuming = false;
            depth = count;
            correction = 0;
            held = consecutiveMisses = 0;
        }

        if (held != 0 && count > 0)
        {
            // If a held packet really was lost, its time has already been
            // covered by concealment. Do not synthesize the same gap twice.
            while (held > 0 && sizes[next % Capacity] == 0) { next++; held--; }
            held = 0;
        }

        played++;
        int slot = (int)(next % Capacity);
        bool present = sizes[slot] != 0;
        var data = packets.AsSpan(slot * 1275, sizes[slot]);
        if (!present)
        {
            lost++;
            consecutiveMisses++;
            // Isolated loss with later data already queued does not imply
            // a slow link. Reordering is measured separately by Arrival().
            if (count == 0) delay.Miss(rendered);
            // An empty queue can mean that a whole batch is late. Hold its
            // sequence number so we can still play it when the batch arrives.
            if (count != 0) next++;
            else
            {
                held++;
                if (consecutiveMisses >= 3)
                {
                    primed = false;
                    resuming = true;
                    resets++;
                }
            }
        }
        else
        {
            long now = Stopwatch.GetTimestamp();
            if (firstReadTick == 0) firstReadTick = now;
            waitTicks += now - arrivals[slot];
            sizes[slot] = 0;
            count--;
            next++;
            consecutiveMisses = 0;
        }

        if (decoder != null)
        {
            try { decoder.Decode(data, pcm, Pairs, false); }
            catch (Exception) { pcm.AsSpan().Clear(); }
        }
        else if (present)
        {
            data.CopyTo(MemoryMarshal.AsBytes(pcm.AsSpan()));
            conceal.Received(pcm);
        }
        else conceal.Missing(pcm);

        int pairs = present ? OutputPairs() : Pairs;
        length = pairs * 4;
        var samples = MemoryMarshal.Cast<byte, short>(output);
        float volume = Gain;
        bool ramp = present && fadeIn;
        if (present) fadeIn = false;
        if (pairs != Pairs)
        {
            (pairs > Pairs ? Longer : Shorter).Write(pcm, samples, volume, ramp);
            return;
        }
        if (!ramp && volume == 1)
        {
            pcm.CopyTo(samples);
            return;
        }
        for (int i = 0; i < pairs; i++)
        {
            float gain = ramp && i < 48 ? volume * i / 48 : volume;
            samples[i*2] = (short)(pcm[i*2] * gain);
            samples[i*2+1] = (short)(pcm[i*2+1] * gain);
        }
    }

    public int Read(byte[] buffer, int start, int count)
    {
        lock (gate)
        {
            // A device switch can stall callbacks while UDP keeps arriving.
            // Do not mistake a radio outage (callbacks still run) for this:
            // its backlog may be needed to absorb more bursts.
            long now = Stopwatch.GetTimestamp();
            if (this.count > Target + 6 &&
                Stopwatch.GetElapsedTime(Math.Max(lastCallback, firstPacketTick), now).TotalMilliseconds > 50)
                realign = true;
            lastCallback = now;
            readSize = count;
            int written = 0;
            while (written < count)
            {
                if (offset == length) Fill();
                int n = Math.Min(count - written, length - offset);
                Buffer.BlockCopy(output, offset, buffer, start + written, n);
                offset += n;
                written += n;
                renderedBytes += n;
            }
            return count;
        }
    }
    public void Dispose() => decoder?.Dispose();
}
