using System.Runtime.InteropServices;
using Concentus;
using NAudio.Wave;

namespace AudioBridge;

// One packet is 240 stereo sample pairs, or 5 ms. Only the playback callback advances next.
public sealed class AudioQueue : IWaveProvider, IDisposable
{
    public const int FrameSize = 960;
    const int Pairs = 240, MaxTarget = 20, HardLimit = 40;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    readonly SortedDictionary<long, byte[]> pending = new();
    readonly IOpusDecoder? decoder;
    readonly int floor;
    readonly short[] pcm = new short[Pairs * 2];
    readonly byte[] output = new byte[FrameSize + 4];
    long next, played, lost, late, resets, lastMiss, lastGrowth = -100;
    int target, offset, length, consecutiveMisses;
    bool primed, fadeIn;
    double depth, correction;
    public volatile float Gain = .7f;

    public AudioQueue(string mode)
    {
        floor = target = mode switch { "fast" => 5, "hifi" => 10, "opus" => 8, _ => throw new ArgumentException() };
        if (mode == "opus") decoder = OpusCodecFactory.CreateDecoder(48000, 2);
    }

    public (int Length, int Target, long Played, long Lost, long Late, long Resets) Stats
    {
        get { lock (pending) return (pending.Count * 5, target * 5, played, lost, late, resets); }
    }

    public bool Offer(long sequence, byte[] packet)
    {
        lock (pending)
        {
            if (sequence < next) { late++; return false; }
            if (!pending.TryAdd(sequence, packet)) return false;
            // A phone may send 4–5 packets in one burst. Only discard on a major stall.
            if (sequence - next >= HardLimit)
            {
                next = sequence - target + 1;
                while (pending.Count != 0 && pending.First().Key < next)
                    pending.Remove(pending.First().Key);
                primed = false;
                fadeIn = true;
                resets++;
            }
            return true;
        }
    }

    // Low-pass the queue depth to follow clock drift without following each radio burst.
    // Stretch or shorten by at most one stereo sample per packet (0.42%).
    int OutputPairs()
    {
        depth += (pending.Count - depth) / 100.0;
        double error = target + 1 - depth; // Reserve the next half of a 10 ms WASAPI read.
        if (Math.Abs(error) <= .6) return Pairs;
        correction += Math.Clamp((error - .6 * Math.Sign(error)) * .45, -1, 1);
        int extra = (int)correction;
        correction -= extra;
        return Pairs + extra;
    }

    void Fill()
    {
        offset = 0;
        length = FrameSize;
        if (!primed)
        {
            if (pending.Count < target) { output.AsSpan().Clear(); return; }
            primed = true;
            next = pending.First().Key;
            depth = target;
            correction = 0;
            consecutiveMisses = 0;
        }

        played++;
        bool present = pending.Remove(next++, out var data);
        if (!present)
        {
            lost++;
            lastMiss = played;
            if (pending.Count < floor && played - lastGrowth >= 20)
            {
                target = Math.Min(MaxTarget, target + 2);
                lastGrowth = played;
            }
            if (++consecutiveMisses >= 2 && pending.Count == 0)
            {
                primed = false;
                resets++;
            }
        }
        else
        {
            consecutiveMisses = 0;
            if (target > floor && played - lastMiss >= 4000)
            {
                target--;
                lastMiss = played;
            }
        }

        if (decoder != null)
        {
            try { decoder.Decode(data ?? Array.Empty<byte>(), pcm, Pairs, false); }
            catch (Exception) { pcm.AsSpan().Clear(); }
        }
        else if (present)
            data!.CopyTo(MemoryMarshal.AsBytes(pcm.AsSpan()));
        else
        {
            // Repeat the preceding PCM waveform with a short overlap and fade to zero.
            // A longer gap cannot be reconstructed, so do not loop stale audio.
            short left = pcm[^2], right = pcm[^1];
            for (int i = 0; i < Pairs; i++)
            {
                double mix = Math.Min(i / 48.0, 1);
                double gain = consecutiveMisses == 1 ? (Pairs - 1 - i) / (double)(Pairs - 1) : 0;
                pcm[2*i] = (short)((left + (pcm[2*i] - left) * mix) * gain);
                pcm[2*i+1] = (short)((right + (pcm[2*i+1] - right) * mix) * gain);
            }
            fadeIn = true;
        }

        int pairs = present ? OutputPairs() : Pairs;
        length = pairs * 4;
        var samples = MemoryMarshal.Cast<byte, short>(output);
        float volume = Gain;
        bool ramp = present && fadeIn;
        if (present) fadeIn = false;
        for (int i = 0; i < pairs; i++)
        {
            float gain = ramp && i < 48 ? volume * i / 48 : volume;
            if (pairs == Pairs)
            {
                samples[i*2] = (short)(pcm[i*2] * gain);
                samples[i*2+1] = (short)(pcm[i*2+1] * gain);
                continue;
            }
            // Interpolate both channels at the same position, preserving packet boundaries.
            double position = i * (Pairs - 1.0) / (pairs - 1);
            int index = Math.Min((int)position, Pairs - 2);
            double fraction = position - index;
            for (int ch = 0; ch < 2; ch++)
            {
                int j = index * 2 + ch;
                samples[i*2+ch] = (short)((pcm[j] + (pcm[j+2] - pcm[j]) * fraction) * gain);
            }
        }
    }

    public int Read(byte[] buffer, int start, int count)
    {
        lock (pending)
        {
            int written = 0;
            while (written < count)
            {
                if (offset == length) Fill();
                int n = Math.Min(count - written, length - offset);
                Buffer.BlockCopy(output, offset, buffer, start + written, n);
                offset += n;
                written += n;
            }
            return count;
        }
    }
    public void Dispose() => decoder?.Dispose();
}


