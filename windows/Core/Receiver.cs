using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Makaretu.Dns;

namespace AudioBridge;

public sealed record Route(string Id, bool Active);
public sealed class Receiver(Identity identity, Func<string, NAudio.Wave.IWaveProvider, IDisposable>? playback = null, int port = Receiver.Port) : IDisposable
{
    public const int Port = 48372;
    public volatile Route Output = new("", false);
    public volatile float Gain = .7f;
    public volatile string State = "等待手机连接";
    public volatile string Discovery = "";
    public volatile string Metrics = "";
    public volatile string Counters = "";
    // Diagnostics can observe authenticated sequence numbers, never payloads.
    public volatile Action<long, long>? Arrival;
    long sessionId;
    public volatile string Peer = "";
    public volatile bool Streaming;
    readonly TcpListener listener = new(IPAddress.Any, port);
    readonly CancellationTokenSource shutdown = new();
    readonly SemaphoreSlim clients = new(6);
    readonly object gate = new();
    TcpClient? owner;
    IPAddress? peerAddress;
    StreamSession? current;
    UdpClient? udp;
    readonly object discoveryGate = new();
    ServiceDiscovery? mdns;
    IPAddress[] advertised = [];
    public static IPAddress[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
        .ThenByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        .ThenByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)
        .Distinct().ToArray();

    public void Announce(IPAddress[] addresses)
    {
        lock (discoveryGate)
        {
            if (!shutdown.IsCancellationRequested) Advertise(addresses);
        }
    }
    void Advertise(IPAddress[] addresses)
    {
        if (addresses.SequenceEqual(advertised)) return;
        try
        {
            mdns?.Dispose();
            mdns = null;
            if (addresses.Length != 0)
            {
                mdns = new ServiceDiscovery();
                mdns.Advertise(new ServiceProfile(Environment.MachineName + "-" + identity.Fingerprint[..6],
                    "_audiobridge._tcp", checked((ushort)port), addresses.Take(1)));
            }
            advertised = addresses;
            Discovery = "";
        }
        catch { Discovery = "自动发现不可用，请扫码或手动连接"; }
    }
    public void Start(bool advertise = true)
    {
        listener.Start();
        udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        udp.Client.ReceiveBufferSize = 256 * 1024;
        _ = Task.Run(AcceptClients);
        _ = Task.Run(AudioLoop);
        if (advertise) Announce(Addresses());
    }

    async Task AudioLoop()
    {
        var packet = new byte[65536];
        var remote = new IPEndPoint(IPAddress.Any, 0);
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                var result = await udp!.Client.ReceiveFromAsync(packet.AsMemory(), SocketFlags.None, remote, shutdown.Token);
                lock (gate)
                    if (current != null && ((IPEndPoint)result.RemoteEndPoint).Address.Equals(peerAddress))
                        current.Accept(packet.AsSpan(0, result.ReceivedBytes));
            }
            catch (SocketException) { await Task.Delay(50); }
            catch (Exception) when (shutdown.IsCancellationRequested) { break; }
        }
    }
    async Task AcceptClients()
    {
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(shutdown.Token);
                if (!clients.Wait(0)) { client.Dispose(); continue; }
                long accepted = Stopwatch.GetTimestamp();
                var utc = DateTime.UtcNow;
                _ = Task.Run(() => Serve(client, accepted, utc));
            }
            catch (Exception) when (shutdown.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(300); }
        }
    }
    static string ReadLine(Stream stream)
    {
        Span<byte> line = stackalloc byte[128];
        for (int i = 0; i < line.Length; i++)
        {
            int c = stream.ReadByte();
            if (c == 10) return Encoding.ASCII.GetString(line[..i]);
            if (c < 32 || c > 126) break;
            line[i] = (byte)c;
        }
        throw new IOException("控制连接中断");
    }

    void Serve(TcpClient client, long accepted, DateTime acceptedUtc)
    {
        long ElapsedMs(long tick) => tick == 0 ? -1 : (long)Stopwatch.GetElapsedTime(accepted, tick).TotalMilliseconds;
        long playMs = -1;
        Playback? player = null;
        StreamSession? session = null;
        Task<WifiStreaming?>? wifi = null;
        void StopAudio()
        {
            lock (gate)
            {
                if (owner != client) return;
                current = null;
                Streaming = false;
                Metrics = "";
                Counters = "";
            }
            try { player?.Dispose(); } catch { }
            player = null;
            if (wifi != null)
                _ = wifi.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            wifi = null;
            session?.Dispose();
            session = null;
        }
        string exitState = "等待手机重连";
        try
        {
            client.NoDelay = true;
            client.ReceiveTimeout = 4000;
            client.SendTimeout = 2500;
            using var tls = new SslStream(client.GetStream());
            using var timeout = new CancellationTokenSource(5000);
            tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = identity.Certificate }, timeout.Token).GetAwaiter().GetResult();
            void Send(string s) => tls.Write(Encoding.ASCII.GetBytes(s + "\n"));
            var hello = ReadLine(tls).Split(' ');
            if (hello.Length != 3 || hello[0] != "AB1" || hello[2] is not ("fast" or "hifi" or "opus")) return;
            string? token;
            lock (gate)
            {
                if (owner != null) { Send("BUSY"); return; }
                token = identity.Login(hello[1]);
                if (token != null)
                {
                    owner = client;
                    peerAddress = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                    Peer = peerAddress.ToString();
                }
            }
            if (token == null) { Send("DENIED"); return; }
            Send("OK " + token);
            while (!shutdown.IsCancellationRequested)
            {
                var command = ReadLine(tls);
                if (!command.StartsWith("PING ", StringComparison.Ordinal) ||
                    !int.TryParse(command[5..], out int rtt) || rtt < 0) break;
                var route = Output;
                if (!route.Active)
                {
                    Streaming = false;
                    Send("WAIT");
                    if (session != null) StopAudio();
                    State = "手机已连接，等待输出设备";
                    continue;
                }
                if (session == null)
                {
                    long id = ++sessionId;
                    session = new StreamSession(hello[2]) { OnArrival = seq => Arrival?.Invoke(id, seq) };
                    session.Audio.Gain = Gain;
                    var local = ((IPEndPoint)client.Client.LocalEndPoint!).Address;
                    wifi = Task.Run(() => WifiStreaming.TryStart(local));
                    player = new Playback(route.Id, session.Audio, playback);
                }
                var (ready, failure) = player!.Select(route.Id);
                if (failure != null)
                {
                    State = (current == null ? "无法启动播放 · " : "切换失败 · ") + failure;
                    Send("WAIT");
                    StopAudio();
                    continue;
                }
                if (current == null)
                {
                    if (!ready || Output != route)
                    {
                        State = "正在准备输出设备";
                        Send("WAIT");
                        continue;
                    }
                    // The UDP timeout starts when the phone can actually send,
                    // even if opening the device took multiple heartbeats.
                    session.Audio.Gain = Gain;
                    session.LastPacket = Environment.TickCount64;
                    lock (gate) current = session;
                    State = "等待音频数据";
                    playMs = ElapsedMs(Stopwatch.GetTimestamp());
                    Send("PLAY " + Convert.ToHexString(session.Key));
                    continue;
                }
                var active = session;
                if (Environment.TickCount64 - active.LastPacket > 3000)
                {
                    exitState = "未收到音频，请检查 UDP 48372 和防火墙";
                    Send("NOAUDIO");
                    break;
                }
                active.Audio.Gain = Gain;
                var s = active.Audio.Stats;
                var recovery = active.Audio.Recovery;
                var render = player.Stats;
                Streaming = s.Played > 0;
                if (!ready) State = "正在切换输出";
                else if (Streaming) State = "正在播放 · " + (hello[2] == "opus" ? "Opus" : "PCM") + " 48 kHz · 自适应";
                Metrics = $"往返 {rtt} ms    队列 {s.Length} / {s.Target} ms    平均排队 {recovery.MeanWaitMs:F1} ms\n" +
                    $"缺帧 {(s.Played == 0 ? 0 : (double)s.Lost / s.Played):P2}    迟到 {s.Late}    重缓冲 {s.Resets}    等待恢复 {recovery.WaitingMs} ms";
                if (Arrival != null)
                {
                    var startup = active.Audio.Startup;
                    bool streamingMode = wifi is { IsCompletedSuccessfully: true, Result: not null };
                    Counters = FormattableString.Invariant($"{hello[2]},{rtt},{s.Length},{s.Target},{recovery.MeanWaitMs:F2},{s.Played},{s.Lost},{s.Late},{s.Resets},{recovery.WaitingMs},{recovery.Trimmed},{streamingMode},{sessionId},{render.Capacity},{render.Fill},{render.Padding},{render.Empty},{render.Reads},{acceptedUtc:O},{playMs},{ElapsedMs(startup.Packet)},{ElapsedMs(startup.Read)}");
                }
                Send("LIVE");
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally
        {
            StopAudio();
            lock (gate)
                if (owner == client) { owner = null; peerAddress = null; Peer = ""; State = exitState; }
            client.Dispose();
            clients.Release();
        }
    }
    public void Revoke()
    {
        lock (gate) { identity.Forget(); owner?.Dispose(); }
    }
    public void Dispose()
    {
        shutdown.Cancel();
        listener.Stop();
        udp?.Dispose();
        lock (gate) owner?.Dispose();
        lock (discoveryGate) mdns?.Dispose();
    }
}
