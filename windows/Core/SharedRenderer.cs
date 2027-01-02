using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioBridge;

// Shared-mode WASAPI can allocate more than two periods even if a shorter
// buffer is requested. Limit the *occupancy*, without changing the engine's
// period, sample rate, default device or other applications' audio sessions.
// On endpoints which expose a shorter IAudioClient3 shared-mode period, use
// that period directly; otherwise fall back to the standard shared client.
internal sealed class SharedRenderer : IDisposable
{
    const uint EventCallback = 0x00040000;

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    static extern nint AvSetMmThreadCharacteristics(string name, ref uint task);
    [DllImport("avrt.dll")]
    static extern bool AvRevertMmThreadCharacteristics(nint handle);

    readonly Thread thread;
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool stopping, running;
    int capacity, fill, padding, empty, reads;
    public bool Running => running;
    public RenderStats Stats => new(capacity, Volatile.Read(ref fill), Volatile.Read(ref padding),
        Volatile.Read(ref empty), Volatile.Read(ref reads));

    public SharedRenderer(string id, IWaveProvider source)
    {
        thread = new(() => Run(id, source)) { IsBackground = true, Name = "AudioBridge WASAPI" };
        thread.Start();
        try { ready.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
        catch { Dispose(); throw; }
    }

    internal static nint RegisterAudioThread()
    {
        try
        {
            uint task = 0;
            return AvSetMmThreadCharacteristics("Audio", ref task);
        }
        catch (DllNotFoundException) { return 0; }
    }

    internal static void RevertAudioThread(nint handle)
    {
        if (handle != 0) AvRevertMmThreadCharacteristics(handle);
    }

    // Keep two milliseconds beyond one engine pass. A device that runs dry
    // once, or cannot use multimedia scheduling, gets its full buffer back.
    internal static int FillTarget(int buffer, int period, bool scheduled, int emptyCount) =>
        scheduled && emptyCount == 0 ? Math.Min(buffer, period + 96) : buffer;

    void Run(string id, IWaveProvider source)
    {
        try
        {
            if (RunLowLatency(id, source)) return;
            RunShared(id, source);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            ready.TrySetException(ex);
        }
        finally { running = false; }
    }

    // Uses IAudioClient3 when the endpoint has a shorter shared-mode engine
    // period than the default 10 ms. Returns false before any audio has been
    // started so the caller can use the standard shared-mode path instead.
    bool RunLowLatency(string id, IWaveProvider source)
    {
        using var raw = LowLatencyClient.TryOpen(id);
        if (raw == null) return false;
        var format = source.WaveFormat;
        if (format.SampleRate != 48000 || format.Channels != 2 || format.BitsPerSample != 16)
            return false;

        WaveFormat mix;
        EnginePeriods periods;
        uint period;
        int bufferSize;
        bool floatMix;
        using var signal = new AutoResetEvent(false);
        try
        {
            mix = raw.GetMixFormat();
            if (mix.SampleRate != 48000 || mix.Channels != 2) return false;
            bool float32 = mix.BitsPerSample == 32 &&
                mix.Encoding is WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible;
            bool pcm16 = mix.BitsPerSample == 16 &&
                mix.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.Extensible;
            if (!(float32 || pcm16)) return false;
            floatMix = float32;
            if (raw.GetSharedPeriods(mix) is not { } queried) return false;
            periods = queried;
            if (periods.Min < 1 || periods.Default < 1 || periods.Min >= periods.Default) return false;
            period = periods.Min;
            if (!raw.InitializeShared(period, mix, EventCallback)) return false;
            bufferSize = checked((int)raw.GetBufferSize());
            if (bufferSize <= 0 || bufferSize <= period) return false;
            raw.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
        capacity = bufferSize;

        var pcmSource = floatMix ? new byte[bufferSize * 4] : null;
        var data = floatMix ? null : new byte[bufferSize * mix.BlockAlign];
        float[] floats = floatMix ? new float[bufferSize * 2] : [];
        nint task = RegisterAudioThread();
        try
        {
            try
            {
                fill = FillTarget(capacity, (int)period, task != 0, 0);
                if (raw.RenderBuffer(fill) == nint.Zero) return false;
                raw.RenderRelease(fill, true);
                raw.Start();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return false;
            }

            long lastWrite = Stopwatch.GetTimestamp();
            while (!stopping)
            {
                if (!signal.WaitOne(250)) throw new TimeoutException("No WASAPI callback");
                if (stopping) break;
                if (Stopwatch.GetElapsedTime(lastWrite).TotalMilliseconds > 500)
                    throw new TimeoutException("WASAPI is not consuming audio");
                padding = (int)raw.GetPadding();
                if (padding == 0) fill = FillTarget(capacity, (int)period, task != 0, ++empty);
                int frames = fill - padding;
                if (frames <= 0) continue;
                int bytes = frames * mix.BlockAlign;
                if (floatMix)
                {
                    int samples = frames * 2;
                    int sourceBytes = samples * 2;
                    int received = source.Read(pcmSource!, 0, sourceBytes);
                    if (received < sourceBytes) pcmSource.AsSpan(received, sourceBytes - received).Clear();
                    var input = MemoryMarshal.Cast<byte, short>(pcmSource.AsSpan(0, sourceBytes));
                    for (int i = 0; i < samples; i++) floats[i] = input[i] / 32768f;
                    nint target = raw.RenderBuffer(frames);
                    Marshal.Copy(floats, 0, target, samples);
                }
                else
                {
                    int received = source.Read(data!, 0, bytes);
                    if (received < bytes) data.AsSpan(received, bytes - received).Clear();
                    nint target = raw.RenderBuffer(frames);
                    Marshal.Copy(data!, 0, target, bytes);
                }
                raw.RenderRelease(frames, false);
                lastWrite = Stopwatch.GetTimestamp();
                if (++reads == 1)
                {
                    running = true;
                    ready.TrySetResult();
                }
            }
            raw.Stop();
            return true;
        }
        finally
        {
            if (task != 0) RevertAudioThread(task);
        }
    }

    void RunShared(string id, IWaveProvider source)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(id);
        using var signal = new AutoResetEvent(false);
        using var client = device.AudioClient;
        var format = source.WaveFormat;
        if (format.SampleRate != 48000 || format.Channels != 2 || format.BitsPerSample != 16 ||
            client.MixFormat.SampleRate != format.SampleRate)
            throw new NotSupportedException("Use the standard shared renderer on this device.");
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.EventCallback |
            AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
            0, 0, format, Guid.Empty);
        client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
        var writer = client.AudioRenderClient;
        capacity = client.BufferSize;
        int period = (int)Math.Ceiling(client.DefaultDevicePeriod * format.SampleRate / 10_000_000.0);
        if (period < 1 || capacity <= period) throw new NotSupportedException("Unknown render period");
        var data = new byte[capacity * format.BlockAlign];
        nint task = RegisterAudioThread();
        try
        {
            fill = FillTarget(capacity, period, task != 0, 0);
            writer.GetBuffer(fill);
            writer.ReleaseBuffer(fill, AudioClientBufferFlags.Silent);
            client.Start();
            long lastWrite = Stopwatch.GetTimestamp();
            while (!stopping)
            {
                if (!signal.WaitOne(250)) throw new TimeoutException("No WASAPI callback");
                if (stopping) break;
                if (Stopwatch.GetElapsedTime(lastWrite).TotalMilliseconds > 500)
                    throw new TimeoutException("WASAPI is not consuming audio");
                padding = client.CurrentPadding;
                if (padding == 0) fill = FillTarget(capacity, period, task != 0, ++empty);
                int frames = fill - padding;
                if (frames <= 0) continue;
                int bytes = frames * format.BlockAlign;
                int received = source.Read(data, 0, bytes);
                if (received < bytes) data.AsSpan(received, bytes - received).Clear();
                nint target = writer.GetBuffer(frames);
                Marshal.Copy(data, 0, target, bytes);
                writer.ReleaseBuffer(frames, AudioClientBufferFlags.None);
                lastWrite = Stopwatch.GetTimestamp();
                if (++reads == 1)
                {
                    running = true;
                    ready.TrySetResult();
                }
            }
            client.Stop();
        }
        finally
        {
            if (task != 0) AvRevertMmThreadCharacteristics(task);
        }
    }

    public void Dispose()
    {
        stopping = true;
        // A driver call can hang even before the first event. The worker owns
        // all COM objects and releases them itself when control returns.
        if (!thread.Join(500)) Debug.WriteLine("WASAPI driver still shutting down");
    }
}

internal readonly record struct RenderStats(int Capacity, int Fill, int Padding, int Empty, int Reads);
