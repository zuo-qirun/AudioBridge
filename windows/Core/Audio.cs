using System.Buffers.Binary;
using System.Security.Cryptography;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace AudioBridge;

public sealed class PacketCodec(string mode, byte[] key) : IDisposable
{
    public const int MaxPayload = 1275;
    const int Header = 8, Tag = 16;
    readonly bool opus = mode == "opus";
    AesGcm? cipher;
    public int Seal(long sequence, ReadOnlySpan<byte> payload, Span<byte> packet)
    {
        if (sequence < 0 || sequence >= long.MaxValue - 100 || payload.Length is < 1 or > MaxPayload ||
            (!opus && payload.Length != AudioQueue.FrameSize) || packet.Length < payload.Length + Header + Tag)
            throw new ArgumentException("Invalid audio packet");
        BinaryPrimitives.WriteInt64BigEndian(packet, sequence);
        Span<byte> iv = stackalloc byte[12];
        iv.Clear();
        packet[..Header].CopyTo(iv[4..]);
        cipher ??= new AesGcm(key, Tag);
        cipher.Encrypt(iv, payload, packet.Slice(Header, payload.Length), packet.Slice(Header + payload.Length, Tag));
        return payload.Length + Header + Tag;
    }
    public bool TryOpen(ReadOnlySpan<byte> packet, Span<byte> plain, out long sequence, out int length)
    {
        sequence = 0;
        length = 0;
        int size = packet.Length - Header - Tag;
        if (size is < 1 or > MaxPayload || (!opus && size != AudioQueue.FrameSize) || plain.Length < size) return false;
        long seq = BinaryPrimitives.ReadInt64BigEndian(packet);
        if (seq < 0 || seq >= long.MaxValue - 100) return false;
        Span<byte> iv = stackalloc byte[12];
        iv.Clear();
        packet[..Header].CopyTo(iv[4..]);
        try
        {
            cipher ??= new AesGcm(key, Tag);
            cipher.Decrypt(iv, packet[Header..^Tag], packet[^Tag..], plain[..size]);
        }
        catch (CryptographicException) { return false; }
        sequence = seq;
        length = size;
        return true;
    }
    public void Dispose() { cipher?.Dispose(); }
}

public sealed class StreamSession : IDisposable
{
    public StreamSession(string mode)
    {
        Audio = new(mode);
        Key = RandomNumberGenerator.GetBytes(32);
        codec = new PacketCodec(mode, Key);
    }
    internal Action<long>? OnArrival { get; init; }
    public readonly AudioQueue Audio;
    public readonly byte[] Key;
    readonly PacketCodec codec;
    public long LastPacket = Environment.TickCount64;
    public bool Accept(ReadOnlySpan<byte> packet)
    {
        Span<byte> data = stackalloc byte[PacketCodec.MaxPayload];
        if (!codec.TryOpen(packet, data, out long sequence, out int length)) return false;
        OnArrival?.Invoke(sequence);
        if (!Audio.Offer(sequence, data[..length])) return false;
        LastPacket = Environment.TickCount64;
        return true;
    }
    public void Dispose() { codec.Dispose(); Audio.Dispose(); }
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
