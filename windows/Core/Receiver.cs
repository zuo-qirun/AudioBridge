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
    public volatile string Peer = "";
    public volatile bool Streaming;
    readonly TcpListener listener = new(IPAddress.Any, port);
    readonly CancellationTokenSource shutdown = new();
    readonly SemaphoreSlim clients = new(6);
    readonly object gate = new();
    TcpClient? owner;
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
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                var result = await udp!.ReceiveAsync(shutdown.Token);
                lock (gate)
                    if (current != null && result.RemoteEndPoint.Address.ToString() == Peer)
                        current.Accept(result.Buffer);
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
                _ = Task.Run(() => Serve(client));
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

    void Serve(TcpClient client)
    {
        Playback? player = null;
        void StopAudio()
        {
            StreamSession? old;
            lock (gate)
            {
                if (owner != client) return;
                old = current;
                current = null;
                Streaming = false;
                Metrics = "";
            }
            try { player?.Dispose(); } catch { }
            player = null;
            old?.Dispose();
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
                    Peer = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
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
                    if (current != null) StopAudio();
                    State = "手机已连接，等待输出设备";
                    continue;
                }
                if (current == null)
                {
                    var session = new StreamSession(hello[2]);
                    session.Audio.Gain = Gain;
                    try
                    {
                        player = new Playback(route.Id, session.Audio, playback);
                    }
                    catch (Exception ex)
                    {
                        session.Dispose();
                        State = "无法启动播放 · " + ex.Message;
                        Send("WAIT");
                        continue;
                    }
                    session.LastPacket = Environment.TickCount64;
                    lock (gate) current = session;
                    State = "等待音频数据";
                    Send("PLAY " + Convert.ToHexString(session.Key));
                    continue;
                }
                var (ready, failure) = player!.Select(route.Id);
                if (failure != null)
                {
                    State = "切换失败 · " + failure;
                    Send("WAIT");
                    StopAudio();
                    continue;
                }
                var active = current;
                if (Environment.TickCount64 - active.LastPacket > 3000)
                {
                    exitState = "未收到音频，请检查 UDP 48372 和防火墙";
                    Send("NOAUDIO");
                    break;
                }
                active.Audio.Gain = Gain;
                var s = active.Audio.Stats;
                Streaming = s.Played > 0;
                if (!ready) State = "正在切换输出";
                else if (Streaming) State = "正在播放 · " + (hello[2] == "opus" ? "Opus" : "PCM") + " 48 kHz · 自适应";
                Metrics = $"往返 {rtt} ms     队列 {s.Length} / {s.Target} ms     缺帧 {(s.Played == 0 ? 0 : (double)s.Lost / s.Played):P2}     迟到 {s.Late}     重缓冲 {s.Resets}";
                Send("LIVE");
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally
        {
            StopAudio();
            lock (gate)
                if (owner == client) { owner = null; Peer = ""; State = exitState; }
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

