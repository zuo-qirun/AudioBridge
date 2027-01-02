using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Concentus;
using Concentus.Enums;

namespace AudioBridge;

public readonly record struct SendStats(long Sent, long Captured, long Silent);

// Captures the computer's playback audio and seals 5 ms packets for the phone.
// Opening the endpoint happens off the control connection, like Playback.
public sealed class Sender : IDisposable
{
    public readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    readonly Func<ReadOnlyMemory<byte>, bool> transmit;
    readonly Func<string, FrameSink, ICaptureSource> open;
    readonly PacketCodec codec;
    readonly IOpusEncoder? encoder;
    readonly object gate = new();
    readonly Task opening;
    readonly short[] pcm = new short[480];
    readonly byte[] encoded = new byte[PacketCodec.MaxPayload];
    readonly byte[] packet = new byte[PacketCodec.MaxPayload + 24];
    ICaptureSource? capture;
    string? error;
    volatile bool stopped, started;
    readonly Func<float> getGain;
    long sequence, sent;

    public Sender(string id, string mode, Func<ReadOnlyMemory<byte>, bool> transmit,
        Func<string, FrameSink, ICaptureSource>? open = null, Func<float>? getGain = null)
    {
        this.transmit = transmit;
        this.getGain = getGain ?? (() => 1f);
        this.open = open ?? ((name, sink) => new LoopbackCapture(name, sink));
        codec = new PacketCodec(mode, Key);
        if (mode == "opus")
        {
            encoder = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            encoder.Bitrate = 128000;
            encoder.Complexity = 5;
        }
        opening = Task.Run(() =>
        {
            ICaptureSource? source = null;
            try
            {
                source = this.open(id, OnFrame);
                lock (gate)
                {
                    if (stopped) { source.Dispose(); return; }
                    capture = source;
                    source = null;
                }
            }
            catch (Exception ex)
            {
                source?.Dispose();
                lock (gate) if (!stopped) error = ex.Message;
            }
        });
    }

    public (bool Ready, string? Error) Poll()
    {
        ICaptureSource? source;
        lock (gate)
        {
            if (error != null) return (false, error);
            source = capture;
        }
        if (source == null) return (false, null);
        return source.Error is string failure ? (false, failure) : (true, null);
    }

    // Call only after Poll reports Ready, and only once.
    public void Start() => started = true;

    public SendStats Stats
    {
        get
        {
            var stats = capture?.Stats ?? default;
            return new(Interlocked.Read(ref sent), stats.Captured, stats.Silent);
        }
    }

    void OnFrame(ReadOnlySpan<byte> frame)
    {
        if (stopped || !started) return;
        try
        {
            // Read each block, independently of the phone's 500 ms control heartbeat.
            float gain = Math.Clamp(getGain(), 0f, 1f);
            var source = MemoryMarshal.Cast<byte, short>(frame);
            if (gain == 1f) source.CopyTo(pcm);
            else for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)MathF.Round(source[i] * gain);
            ReadOnlySpan<byte> payload;
            if (encoder != null)
            {
                int bytes = encoder.Encode(pcm, 240, encoded, encoded.Length);
                if (bytes < 1) return;
                payload = encoded.AsSpan(0, bytes);
            }
            else payload = MemoryMarshal.AsBytes(pcm.AsSpan());
            int length = codec.Seal(sequence, payload, packet);
            if (transmit(packet.AsMemory(0, length))) Interlocked.Increment(ref sent);
            sequence++;
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    public void Dispose()
    {
        stopped = true;
        ICaptureSource? source;
        lock (gate)
        {
            source = capture;
            capture = null;
        }
        try { source?.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
        try { encoder?.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
        codec.Dispose();
    }
}
