using NAudio.Wave;

namespace AudioBridge;

// Open the next WASAPI endpoint in the background. Only the selected endpoint
// may pull samples. During warm-up the candidate receives silence.
internal sealed class Playback : IDisposable
{
    readonly object gate = new();
    readonly AudioQueue audio;
    readonly Func<string, IWaveProvider, IDisposable> open;
    Feed? active;
    string? requested;
    bool stopped;
    string? error;

    sealed class Feed(Playback owner, string id) : IWaveProvider
    {
        public readonly string Id = id;
        public IDisposable? Player;
        public WaveFormat WaveFormat => owner.audio.WaveFormat;
        public int Read(byte[] buffer, int offset, int count)
        {
            lock (owner.gate)
                if (owner.active == this) return owner.audio.Read(buffer, offset, count);
            buffer.AsSpan(offset, count).Clear();
            return count;
        }
    }

    public Playback(string id, AudioQueue audio, Func<string, IWaveProvider, IDisposable>? factory)
    {
        this.audio = audio;
        open = factory ?? ((name, source) => new Speaker(name, source));
        // Keep the common case within one PING, but never hold the phone's
        // control connection hostage to a slow endpoint. Select polls readiness.
        requested = id;
        Task.Run(() => Replace(id)).Wait(150);
    }

    public RenderStats Stats
    {
        get { lock (gate) return (active?.Player as Speaker)?.Stats ?? default; }
    }

    public (bool Ready, string? Error) Select(string id)
    {
        lock (gate)
        {
            if (error != null) return (false, error);
            if (active?.Id == id && active.Player is not Speaker { Running: false })
            {
                requested = null;
                return (true, null);
            }
            if (requested != id)
            {
                requested = id;
                _ = Task.Run(() => Replace(id));
            }
            return (false, null);
        }
    }

    void Replace(string id)
    {
        var candidate = new Feed(this, id);
        try { candidate.Player = open(id, candidate); }
        catch (Exception ex)
        {
            lock (gate) if (!stopped && requested == id) error = ex.Message;
            return;
        }
        IDisposable? release;
        lock (gate)
        {
            if (stopped || requested != id) release = candidate.Player;
            else
            {
                release = active?.Player;
                active = candidate;
                requested = null;
            }
        }
        try { release?.Dispose(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public void Dispose()
    {
        IDisposable? release;
        lock (gate)
        {
            stopped = true;
            release = active?.Player;
            active = null;
        }
        try { release?.Dispose(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
