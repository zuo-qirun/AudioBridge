using System.Buffers.Binary;
using System.Security.Cryptography;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace AudioBridge;

public sealed class StreamSession(string mode) : IDisposable
{
    internal Action<long>? OnArrival { get; init; }
    public readonly AudioQueue Audio = new(mode);
    public readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    public long LastPacket = Environment.TickCount64;
    AesGcm? cipher;
    public bool Accept(ReadOnlySpan<byte> packet)
    {
        int length = packet.Length - 24;
        if (length is < 1 or > 1275 || (mode != "opus" && length != AudioQueue.FrameSize)) return false;
        long sequence = BinaryPrimitives.ReadInt64BigEndian(packet);
        if (sequence < 0 || sequence >= long.MaxValue - 100) return false;
        Span<byte> iv = stackalloc byte[12];
        iv.Clear();
        packet[..8].CopyTo(iv[4..]);
        Span<byte> data = stackalloc byte[length];
        try
        {
            cipher ??= new AesGcm(Key, 16);
            cipher.Decrypt(iv, packet[8..^16], packet[^16..], data);
        }
        catch (CryptographicException) { return false; }
        OnArrival?.Invoke(sequence);
        if (!Audio.Offer(sequence, data)) return false;
        LastPacket = Environment.TickCount64;
        return true;
    }
    public void Dispose() { cipher?.Dispose(); Audio.Dispose(); }
}

public record Endpoint(string Id, string Name)
{
    public override string ToString() => Name;
    public static List<Endpoint> Enumerate() => OutputSnapshot.Scan().Devices.ToList();
}

public sealed class Speaker : IDisposable
{
    readonly SharedRenderer? renderer;
    readonly MMDeviceEnumerator? devices;
    readonly MMDevice? device;
    readonly WasapiOut? output;
    internal RenderStats Stats => renderer?.Stats ?? default;
    public bool Running => renderer?.Running ?? output?.PlaybackState == PlaybackState.Playing;
    public Speaker(string id, IWaveProvider source)
    {
        try { renderer = new SharedRenderer(id, source); return; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        devices = new();
        try
        {
            device = devices.GetDevice(id);
            output = new WasapiOut(device, AudioClientShareMode.Shared, true, 20);
            output.Init(source);
            output.Play();
        }
        catch
        {
            output?.Dispose();
            device?.Dispose();
            devices.Dispose();
            throw;
        }
    }
    public void Dispose() { renderer?.Dispose(); output?.Dispose(); device?.Dispose(); devices?.Dispose(); }
}
