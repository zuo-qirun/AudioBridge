using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioBridge;

public readonly record struct CaptureStats(long Captured, long Silent);

// Invoked on the capture thread with one 5 ms (960-byte) frame. The span is
// reused after the call returns.
public delegate void FrameSink(ReadOnlySpan<byte> frame);

public interface ICaptureSource : IDisposable
{
    CaptureStats Stats { get; }
    string? Error { get; }
}

// Shared-mode WASAPI loopback of one render endpoint. A silent helper render
// stream keeps the endpoint engine running, so an idle computer still produces
// a continuous, device-clocked stream of zero samples instead of stalling.
public sealed class LoopbackCapture : ICaptureSource
{
    public const int FrameSize = 960; // 240 stereo pairs, 5 ms at 48 kHz
    const int SampleRate = 48000, Channels = 2;
    readonly Thread thread;
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool stopping, running;
    volatile string? error;
    long captured, silent;

    public bool Running => running;
    public CaptureStats Stats => new(Interlocked.Read(ref captured), Interlocked.Read(ref silent));
    public string? Error => error;

    public LoopbackCapture(string id, FrameSink sink)
    {
        thread = new(() => Run(id, sink)) { IsBackground = true, Name = "AudioBridge loopback" };
        thread.Start();
        try { ready.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
        catch { Dispose(); throw; }
    }

    static short ToPcm(float value)
    {
        float sample = value * 32768f;
        return sample >= 32767f ? short.MaxValue :
            sample <= -32768f ? short.MinValue : (short)MathF.Round(sample);
    }

    void Run(string id, FrameSink sink)
    {
        IDisposable? keepAlive = null;
        AudioClient? client = null;
        bool registered = false;
        nint task = 0;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDevice(id);
            client = device.AudioClient;
            WaveFormat format;
            try
            {
                client.Initialize(AudioClientShareMode.Shared,
                    AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback |
                    AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                    0, 0, new WaveFormat(SampleRate, 16, Channels), Guid.Empty);
                format = new WaveFormat(SampleRate, 16, Channels);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                client.Dispose();
                client = device.AudioClient;
                format = client.MixFormat;
                bool float32 = format.BitsPerSample == 32 &&
                    format.Encoding is WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible;
                bool pcm16 = format.BitsPerSample == 16 &&
                    format.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.Extensible;
                if (format.SampleRate != SampleRate || format.Channels != Channels || !(float32 || pcm16))
                    throw new NotSupportedException($"电脑音源格式不受支持（{format}）");
                client.Initialize(AudioClientShareMode.Shared,
                    AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback, 0, 0, format, Guid.Empty);
            }
            using var signal = new AutoResetEvent(false);
            client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
            var capture = client.AudioCaptureClient;
            client.Start();
            registered = true;
            task = SharedRenderer.RegisterAudioThread();
            running = true;
            ready.TrySetResult();
            try { keepAlive = new Speaker(id, new Silence()); }
            catch (Exception ex) { Debug.WriteLine(ex); keepAlive = null; }

            bool float32Format = format.BitsPerSample == 32;
            var frame = new byte[FrameSize];
            int have = 0;
            float[] floats = [];
            var shorts = MemoryMarshal.Cast<byte, short>(frame.AsSpan());

            void Emit(bool silentFrame)
            {
                sink(frame);
                Interlocked.Increment(ref captured);
                if (silentFrame) Interlocked.Increment(ref silent);
                have = 0;
            }

            void Silence(int bytes)
            {
                while (bytes > 0)
                {
                    int take = Math.Min(FrameSize - have, bytes);
                    frame.AsSpan(have, take).Clear();
                    have += take;
                    bytes -= take;
                    if (have == FrameSize) Emit(true);
                }
            }

            while (!stopping)
            {
                if (!signal.WaitOne(250)) throw new TimeoutException("电脑音源没有数据");
                if (stopping) break;
                while (capture.GetNextPacketSize() > 0)
                {
                    nint data = capture.GetBuffer(out int framesRead, out AudioClientBufferFlags flags);
                    int bytes = framesRead * format.BlockAlign;
                    bool isSilent = (flags & AudioClientBufferFlags.Silent) != 0;
                    if (isSilent)
                    {
                        // Emit 16-bit stereo even when the mix format is float.
                        Silence(framesRead * Channels * sizeof(short));
                    }
                    else if (float32Format)
                    {
                        if (floats.Length < framesRead * Channels) floats = new float[Math.Max(framesRead * Channels, 960)];
                        Marshal.Copy(data, floats, 0, framesRead * Channels);
                        for (int i = 0; i < framesRead * Channels; i++)
                        {
                            shorts[have / 2] = ToPcm(floats[i]);
                            have += 2;
                            if (have == FrameSize) Emit(false);
                        }
                    }
                    else
                    {
                        int copied = 0;
                        while (copied < bytes)
                        {
                            int take = Math.Min(FrameSize - have, bytes - copied);
                            Marshal.Copy(data + copied, frame, have, take);
                            copied += take;
                            have += take;
                            if (have == FrameSize) Emit(false);
                        }
                    }
                    capture.ReleaseBuffer(framesRead);
                }
            }
            client.Stop();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (!ready.Task.IsCompleted) ready.TrySetException(ex);
            else if (!stopping) error = ex.Message;
        }
        finally
        {
            running = false;
            if (registered && task != 0) SharedRenderer.RevertAudioThread(task);
            try { keepAlive?.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { client?.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }

    public void Dispose()
    {
        stopping = true;
        if (!thread.Join(500)) Debug.WriteLine("Loopback driver still shutting down");
    }
}

sealed class Silence : IWaveProvider
{
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    public int Read(byte[] buffer, int offset, int count)
    {
        buffer.AsSpan(offset, count).Clear();
        return count;
    }
}
