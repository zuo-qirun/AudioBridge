using AudioBridge;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;

if (args is ["wifi", var serial, var phone, var pc, var dex, var apk, var duration, var profile, var trace, .. var options])
{
    WifiChecks.Run(serial, phone, pc, dex, apk, duration, profile, trace, options.Length == 0 ? 0 : int.Parse(options.Single()));
    return;
}

if (args is ["soak"])
{
    NetworkChecks.Soak();
    return;
}

if (args is ["network", ..])
{
    NetworkChecks.Run(args[1..]);
    return;
}

static void Expect(bool ok, string name)
{
    if (!ok) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
}
static byte[] Wrap(byte[] key, long seq, byte[] pcm)
{
    var packet = new byte[24 + pcm.Length];
    var iv = new byte[12];
    BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(4), seq);
    iv.AsSpan(4).CopyTo(packet);
    using var cipher = new AesGcm(key, 16);
    cipher.Encrypt(iv, pcm, packet.AsSpan(8, pcm.Length), packet.AsSpan(8 + pcm.Length));
    return packet;
}
var folder = Directory.CreateTempSubdirectory("bridge-check-");
try
{
    using var id = new Identity(folder.FullName);
    if (args is ["emulator", var path])
    {
        using var host = new Receiver(id, (_, q) => new Meter(q, true));
        host.Start(false);
        host.Output = new Route("meter", true);
        id.EnablePairing();
        File.WriteAllText(path, $"AB1|10.0.2.2|{id.Fingerprint}|{id.PairingCode}");
        for (int i = 0; i < 100 && Meter.Complete < 3; i++)
        {
            Thread.Sleep(500);
            Console.WriteLine($"{host.State} {host.Metrics}");
        }
        Expect(Meter.Complete == 3, "3 decoded streams with signal");
        return;
    }

    SignalChecks.Run();
    Expect(AudioQueue.NormalizeTarget(-1) == 0 && AudioQueue.NormalizeTarget(1) == 10 &&
        AudioQueue.NormalizeTarget(18) == 20 && AudioQueue.NormalizeTarget(int.MaxValue) == 300,
        "manual playout bounds and 5 ms steps");
    foreach (string mode in new[] { "fast", "hifi", "opus" })
    {
        var delay = new PlayoutDelay(mode);
        delay.Arrival(0, 0);
        delay.Arrival(10, 26);
        delay.Tick(200);
        Expect(delay.Target >= 13, $"{mode} initially cushions a large delay");
        for (int i = 2; i <= 14; i++) delay.Tick(i * 200);
        Expect(mode == "fast" ? delay.Target == 7 : delay.Target >= 13, $"{mode} isolated peak recovery");
    }
    using (var sparse = new AudioQueue("fast") { Gain = 1 })
    {
        var blank = new byte[960];
        var liveBlock = new byte[960];
        var result = new byte[960];
        MemoryMarshal.Cast<byte, short>(liveBlock).Fill(1024);
        for (int i = 0; i < 5; i++) sparse.Offer(i, blank);
        for (int i = 0; i < 45; i++) sparse.Read(result, 0, result.Length);
        sparse.Offer(5, blank);
        for (int i = 25; i < 35; i++) sparse.Offer(i, liveBlock);
        sparse.Read(result, 0, result.Length);
        Expect(sparse.Recovery.Trimmed == 1 && BinaryPrimitives.ReadInt16LittleEndian(result.AsSpan(400)) == 1024,
            "skip sparse stale packets after an outage");
    }
    using (var adjustable = new AudioQueue("fast") { Gain = 1 })
    {
        var marker = new byte[960];
        var rendered = new byte[960];
        void AddMarker(int i)
        {
            MemoryMarshal.Cast<byte, short>(marker).Fill((short)(1000 + i));
            if (!adjustable.Offer(i, marker)) throw new Exception("manual queue rejected packet");
        }
        adjustable.SetTargetMs(300);
        for (int i = 0; i < 59; i++) AddMarker(i);
        adjustable.Read(rendered, 0, 960);
        Expect(adjustable.Stats is { Played: 0, Target: 300, Length: 295 }, "wait for 300 ms");
        AddMarker(59);
        adjustable.Read(rendered, 0, 960);
        Expect(BinaryPrimitives.ReadInt16LittleEndian(rendered) == 1000, "manual start");
        adjustable.SetTargetMs(10);
        adjustable.Read(rendered, 0, 960);
        Expect(adjustable.Stats is { Target: 10, Length: 5 } && adjustable.Recovery.Trimmed == 57 &&
            BinaryPrimitives.ReadInt16LittleEndian(rendered.AsSpan(400)) == 1058, "shrink to live audio with fade");
        adjustable.SetTargetMs(25);
        adjustable.Read(rendered, 0, 960);
        Expect(rendered.All(b => b == 0), "grow without replaying old samples");
        for (int i = 60; i < 64; i++) AddMarker(i);
        for (int i = 0; i < 9; i++) adjustable.Read(rendered, 0, 960);
        Expect(adjustable.Stats is { Target: 25, Resets: 1 }, "underrun preserves manual target");
        adjustable.SetTargetMs(0);
        Expect(adjustable.Stats.Target > 25, "adaptive playout resumes");
    }
    using (var paused = new AudioQueue("fast"))
    {
        var block = new byte[960];
        for (int i = 0; i < 30; i++) paused.Offer(i, block);
        Thread.Sleep(65);
        paused.Read(block, 0, block.Length);
        Expect(paused.Stats.Length == 20 && paused.Recovery.Trimmed == 25, "device startup skips stale frames");
    }
    Expect(Receiver.SenderGain(-1) == 0f && Receiver.SenderGain(0) == 0f &&
        Receiver.SenderGain(50) == .5f && Receiver.SenderGain(100) == 1f &&
        Receiver.SenderGain(101) == 1f && Receiver.SenderGain(300) == 1f,
        "computer volume 0-100%, old boosts capped at unity");
    using var session = new StreamSession("fast");
    session.Audio.Gain = 1;
    byte[] data = new byte[960];
    data[0] = 23;
    var second = Wrap(session.Key, 1, data);
    Expect(session.Accept(second) && !session.Accept(second), "duplicate");
    second[^1] ^= 1;
    Expect(!session.Accept(second) && !session.Accept([]), "tampered and truncated");
    Expect(session.Accept(Wrap(session.Key, 0, new byte[960])), "out of order");
    for (int i = 2; i < 5; i++) session.Accept(Wrap(session.Key, i, data));
    byte[] read = new byte[1920];
    session.Audio.Read(read, 0, 721);
    session.Audio.Read(read, 721, 1199);
    Expect(read[960] == 23 && read[0] == 0, "ordered partial reads");
    session.Audio.Read(read, 0, 1920);
    session.Audio.Read(read, 0, 960);
    session.Audio.Read(read, 0, 960);
    Expect(session.Audio.Stats is { Lost: 1, Target: 35 } && !session.Accept(second), "underflow");
    for (var i = 3; i < 200; i++) session.Audio.Offer(i, data);
    Expect(session.Audio.Stats is { Length: <= 200, Resets: > 0 }, "bounded queue");
    using (var burst = new AudioQueue("hifi"))
    {
        for (int i = 0; i < 18; i++) burst.Offer(i, data);
        Expect(burst.Stats is { Length: 90, Target: 50, Resets: 0 }, "retain temporary backlog");
    }
    using (var conceal = new AudioQueue("fast") { Gain = 1 })
    {
        var constant = new byte[960];
        for (int i = 0; i < constant.Length; i += 2) BinaryPrimitives.WriteInt16LittleEndian(constant.AsSpan(i), 1000);
        for (int i = 0; i < 7; i++) if (i != 3) conceal.Offer(i, constant);
        for (int i = 0; i < 4; i++) conceal.Read(read, 0, 960);
        Expect(BinaryPrimitives.ReadInt16LittleEndian(read) > 0 &&
            BinaryPrimitives.ReadInt16LittleEndian(read.AsSpan(958)) > 990 && conceal.Stats is { Lost: 1, Resets: 0 }, "conceal isolated PCM gap");
        for (int i = 7; i < 4020; i++)
        {
            conceal.Offer(i, constant);
            conceal.Read(read, 0, 960);
            if (i == 1900) Expect(conceal.Stats.Target == 15, "isolated packet loss does not inflate the jitter buffer");
        }
        Expect(conceal.Stats.Target == 15, "recover gradually after an isolated gap");
    }
    foreach (double speed in new[] { 1.0, .999, 1.001 })
    {
        // 1024 stereo pairs per HAL read, 240 per packet. Include periodic Wi-Fi bursts.
        using var clock = new AudioQueue("hifi");
        var schedule = new PriorityQueue<int, double>();
        int sequence = 0;
        for (int batch = 1; batch <= 5700; batch++)
        {
            double t = batch * 1024.0 / (48 * speed);
            double arrival = t + 4 + 2 * Math.Sin(batch * .77) + (t % 12000 < 24 ? 32 : 0);
            while ((sequence + 1) * 240 <= batch * 1024) schedule.Enqueue(sequence++, arrival);
        }
        for (int t = 4; t <= 120000; t += 10)
        {
            while (schedule.TryPeek(out _, out double arrival) && arrival <= t)
                clock.Offer(schedule.Dequeue(), data);
            clock.Read(read, 0, read.Length);
        }
        var s = clock.Stats;
        Console.WriteLine($"clock={speed} depth={s.Length} lost={s.Lost} late={s.Late} resets={s.Resets}");
        Expect(s.Played > 23900 && s.Resets == 0 && s.Lost == 0 && s.Length is >= 10 and <= 85, "120s burst and drift");
    }
    using var enc = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
    using var opus = new StreamSession("opus");
    var encoded = new byte[1275];
    for (var i = 0; i < 8; i++)
    {
        short[] samples = Enumerable.Range(0, 480).Select(t => (short)(2000 * Math.Sin(t / 12.0))).ToArray();
        int length = enc.Encode(samples, 240, encoded, encoded.Length);
        if (!opus.Accept(Wrap(opus.Key, i, encoded[..length]))) throw new Exception();
    }
    opus.Audio.Read(read, 0, 1920);
    Expect(read.Any(v => v > 0), "5 ms Opus");
    var snapshot = OutputSnapshot.Scan();
    var devices = snapshot.Devices.ToList();
    var simulated = new OutputSnapshot([new Endpoint("a", "A"), new Endpoint("b", "B")], "b");
    Expect(simulated.Resolve("")?.Id == "b" && simulated.Resolve("a")?.Id == "a" &&
        simulated.Resolve("gone") == null && (simulated with { DefaultId = "a" }).Resolve("")?.Id == "a", "follow default and pin output");
    Console.WriteLine("System default: " + snapshot.Resolve("")?.Name);
    Console.WriteLine("Render endpoints: " + devices.Count);
    if (devices.Count > 0)
    {
        using var silence = new AudioQueue("fast");
        Expect(SharedRenderer.FillTarget(1056, 480, true, 0) == 576 &&
            SharedRenderer.FillTarget(1056, 480, true, 1) == 1056 &&
            SharedRenderer.FillTarget(1056, 480, false, 0) == 1056, "render margin and safe fallback");
        using var speaker = new Speaker(snapshot.Resolve("")?.Id ?? devices[0].Id, silence);
        Thread.Sleep(250);
        var render = speaker.Stats;
        Console.WriteLine($"WASAPI: {render}");
        Expect(speaker.Running && (render.Capacity == 0 || render is { Reads: > 1, Fill: > 0 }),
            "WASAPI shared playback / silence");
    }

    const int checkPort = 48373;
    using var switched = new ManualResetEventSlim();
    using var opening = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    int attempts = 0;
    using var receiver = new Receiver(id, (name, q) =>
    {
        if (name == "other") { Thread.Sleep(100); switched.Set(); }
        if (name == "slow")
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("test open failure");
            opening.Set();
            if (!release.Wait(8000)) throw new TimeoutException();
        }
        return new Meter(q);
    }, checkPort);
    receiver.Arrival = (_, _) => { };
    receiver.Start(false);
    id.EnablePairing();
    string code = id.PairingCode!;
    using var tcp = new TcpClient("127.0.0.1", checkPort);
    tcp.ReceiveTimeout = 4000;
    using var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
        cert?.GetCertHashString(HashAlgorithmName.SHA256) == id.Fingerprint);
    tls.AuthenticateAsClient("AudioBridge");
    using var reader = new StreamReader(tls, Encoding.ASCII);
    string Exchange(string request)
    {
        tls.Write(Encoding.ASCII.GetBytes(request + "\n"));
        return reader.ReadLine() ?? throw new IOException("No reply");
    }
    static string AwaitPlay(Func<string, string> exchange)
    {
        for (int i = 0; i < 60; i++)
        {
            var result = exchange("PING 1");
            if (result != "WAIT") return result;
            Thread.Sleep(50);
        }
        throw new TimeoutException("No PLAY after device was ready");
    }
    string token = Exchange($"AB1 {code} fast")[3..];
    Expect(token.Length == 64 && id.Login(code) == null, "single use");
    Expect(Exchange("PING 0") == "WAIT", "wait for device");
    receiver.Output = new("sink", true);
    var play = AwaitPlay(Exchange);
    Expect(play.StartsWith("PLAY "), "start on connect");
    var k = Convert.FromHexString(play[5..]);
    using var udp = new UdpClient();
    for (int i = 0; i < 12; i++)
    {
        var packet = Wrap(k, i, data);
        udp.Send(packet, packet.Length, "127.0.0.1", checkPort);
        Thread.Sleep(5);
    }
    Expect(Exchange("PING 2") == "LIVE" && receiver.Streaming, "TCP TLS + UDP");
    receiver.ReceiveTargetMs = 70;
    Expect(Exchange("PING 2") == "LIVE" && receiver.Metrics.Contains("/ 70 ms"), "adjust delay while connected");
    receiver.ReceiveTargetMs = 0;
    receiver.Output = new("other", true);
    Expect(Exchange("PING 2") == "LIVE" && switched.Wait(2000) && Exchange("PING 2") == "LIVE",
        "hot swap preserves control and capture");
    receiver.Output = new("sink", false);
    Expect(Exchange("PING 2") == "WAIT" && !receiver.Streaming, "release on disconnect");
    receiver.Output = new("sink", true);
    var resumed = AwaitPlay(Exchange);
    Expect(resumed.StartsWith("PLAY ") && resumed != play, "fresh key after resume");
    Thread.Sleep(3150);
    Expect(Exchange("PING 2") == "NOAUDIO", "UDP timeout");
    Expect(SpinWait.SpinUntil(() => receiver.Peer == "", 2000), "release owner after audio timeout");
    using var reconnect = new TcpClient("127.0.0.1", checkPort);
    reconnect.ReceiveTimeout = 3500;
    using var secure = new SslStream(reconnect.GetStream(), false, (_, cert, _, _) =>
        cert?.GetCertHashString(HashAlgorithmName.SHA256) == id.Fingerprint);
    secure.AuthenticateAsClient("AudioBridge");
    using var replies = new StreamReader(secure, Encoding.ASCII);
    string Retry(string request)
    {
        secure.Write(Encoding.ASCII.GetBytes(request + "\n"));
        return replies.ReadLine() ?? throw new IOException("Reconnection failed");
    }
    receiver.Output = new("slow", true);
    Expect(Retry($"AB1 {token} fast") == "OK " + token, "reconnect without pairing");
    Expect(Retry("PING 0") == "WAIT" &&
        SpinWait.SpinUntil(() => attempts >= 1, 1000), "failed initial open keeps phone playing locally");
    for (int i = 0; i < 3 && !opening.IsSet; i++) Expect(Retry("PING 0") == "WAIT", "retry device startup");
    Expect(opening.Wait(1000), "second endpoint attempt started");
    for (int i = 0; i < 8; i++)
    {
        Thread.Sleep(500);
        if (Retry("PING 1") != "WAIT" || receiver.Streaming) throw new Exception("early PLAY or disconnected");
    }
    Expect(attempts == 2, "slow open > 3.5 seconds keeps heartbeats and single pending device");
    release.Set();
    var recovered = AwaitPlay(Retry);
    Expect(recovered.StartsWith("PLAY ") && recovered != resumed, "new audio session after slow open");
    var fresh = Convert.FromHexString(recovered[5..]);
    for (int i = 0; i < 12; i++)
    {
        var packet = Wrap(fresh, i, data);
        udp.Send(packet, packet.Length, "127.0.0.1", checkPort);
        Thread.Sleep(5);
    }
    Expect(SpinWait.SpinUntil(() => Retry("PING 1") == "LIVE" && receiver.Streaming, 2000),
        "real queue read after reconnect");
    var times = receiver.Counters.Split(',').TakeLast(3).Select(long.Parse).ToArray();
    Expect(times[0] >= 3500 && times[1] >= times[0] && times[2] >= times[1],
        "PLAY, authenticated packet and first playout tracked independently");
    {
        const int reversePort = 48374;
        var sources = new List<FakeCapture>();
        Func<string, FrameSink, ICaptureSource> factory = (name, sink) =>
        {
            if (name == "broken") return new BrokenCapture();
            var source = new FakeCapture(sink, name);
            lock (sources) sources.Add(source);
            return source;
        };
        FakeCapture Last() { lock (sources) return sources[^1]; }
        using var reverse = new Receiver(id, playback: null, port: reversePort, capture: factory)
            { Gain = .25f, ComputerVolume = 200 };
        reverse.Start(false);
        using var reverseUdp = new UdpClient(0);
        int reversePortPhone = ((IPEndPoint)reverseUdp.Client.LocalEndPoint!).Port;
        reverseUdp.Client.ReceiveTimeout = 2000;
        FakeCapture? final;
        {
            using var rtcp = new TcpClient("127.0.0.1", reversePort);
            rtcp.ReceiveTimeout = 4000;
            using var rtls = new SslStream(rtcp.GetStream(), false, (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == id.Fingerprint);
            rtls.AuthenticateAsClient("AudioBridge");
            using var rreader = new StreamReader(rtls, Encoding.ASCII);
            string Ask(string request)
            {
                rtls.Write(Encoding.ASCII.GetBytes(request + "\n"));
                return rreader.ReadLine() ?? throw new IOException("No reply");
            }
            Expect(Ask($"AB1 {token} fast") == "OK " + token, "reverse login");
            Expect(Ask($"RECV {reversePortPhone} 1 0") == "WAIT", "reverse waits for computer source");
            reverse.Capture = new("pc", true);
            string send = "";
            for (int i = 0; i < 80 && !send.StartsWith("SEND "); i++)
            {
                send = Ask($"RECV {reversePortPhone} {i} 0");
                if (!send.StartsWith("SEND ")) Thread.Sleep(25);
            }
            Expect(send.StartsWith("SEND "), "reverse starts computer capture");
            using var decode = new PacketCodec("fast", Convert.FromHexString(send[5..]));
            var plain = new byte[1275];
            int verified = 0;
            long previous = -1;
            while (verified < 12)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                var datagram = reverseUdp.Receive(ref from);
                Expect(from.Port == reversePort && from.Address.Equals(IPAddress.Loopback), "reverse UDP from computer port");
                bool ok = decode.TryOpen(datagram, plain, out long seq, out int length);
                Expect(ok && length == 960 && seq > previous, "reverse packet authenticates and is fresh");
                var samples = MemoryMarshal.Cast<byte, short>(plain.AsSpan(0, length));
                Expect(samples.IndexOfAnyExcept((short)1234) < 0 && samples.Length == 480, "reverse PCM preserves original samples");
                previous = seq;
                verified++;
            }
            foreach (var (percent, expected) in new[] { (0, 0), (50, 617), (100, 1234), (20, 247), (300, 1234) })
            {
                reverse.ComputerVolume = percent;
                bool matched = false;
                for (int i = 0; i < 100 && !matched; i++)
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    var datagram = reverseUdp.Receive(ref from);
                    matched = decode.TryOpen(datagram, plain, out _, out int length) && length == 960 &&
                        MemoryMarshal.Cast<byte, short>(plain.AsSpan(0, length)).IndexOfAnyExcept((short)expected) < 0;
                }
                Expect(matched && reverse.Gain == .25f, $"live computer volume {percent}% independent of phone");
            }
            Expect(Ask($"RECV {reversePortPhone} 2 1") == "LIVE" && reverse.Streaming && reverse.State.Contains("未收到音频"),
                "reverse live and starved diagnosis");
            Expect(Ask($"RECV {reversePortPhone} 2 0") == "LIVE" && !reverse.State.Contains("未收到音频"), "reverse resumes reporting");
            var first = Last();
            reverse.Capture = new("pc2", true);
            string switchedResult = "";
            for (int i = 0; i < 80 && !switchedResult.StartsWith("SEND "); i++)
            {
                switchedResult = Ask($"RECV {reversePortPhone} {i} 0");
                if (!switchedResult.StartsWith("SEND ")) Thread.Sleep(25);
            }
            Expect(switchedResult.StartsWith("SEND ") && switchedResult != send && first.WaitDisposed(1500),
                "switch computer source with fresh session key");
            reverse.Capture = new("broken", true);
            Expect(SpinWait.SpinUntil(() => { Ask($"RECV {reversePortPhone} 1 0"); return reverse.State.Contains("无法采集电脑声音"); }, 3000),
                "capture failure returns to waiting");
            Expect(!reverse.Streaming, "capture failure stops stream");
            reverse.Capture = new("pc3", true);
            string again = "";
            for (int i = 0; i < 80 && !again.StartsWith("SEND "); i++)
            {
                again = Ask($"RECV {reversePortPhone} {i} 0");
                if (!again.StartsWith("SEND ")) Thread.Sleep(25);
            }
            Expect(again.StartsWith("SEND "), "capture recovers");
            final = Last();
        }
        Expect(final != null && final.WaitDisposed(2000), "disconnect stops computer capture");
        Expect(SpinWait.SpinUntil(() => reverse.Peer == "", 2000), "reverse releases owner on disconnect");
    }
    {
        const int opusPort = 48375;
        using var reverse = new Receiver(id, playback: null, port: opusPort,
            capture: (name, sink) => new FakeCapture(sink, name)) { ComputerVolume = 100 };
        reverse.Capture = new("pc", true);
        reverse.Start(false);
        using var opusUdp = new UdpClient(0);
        int opusUdpPort = ((IPEndPoint)opusUdp.Client.LocalEndPoint!).Port;
        opusUdp.Client.ReceiveTimeout = 2000;
        using var opusTcp = new TcpClient("127.0.0.1", opusPort);
        opusTcp.ReceiveTimeout = 4000;
        using var opusTls = new SslStream(opusTcp.GetStream(), false, (_, cert, _, _) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == id.Fingerprint);
        opusTls.AuthenticateAsClient("AudioBridge");
        using var opusReader = new StreamReader(opusTls, Encoding.ASCII);
        string AskOpus(string request)
        {
            opusTls.Write(Encoding.ASCII.GetBytes(request + "\n"));
            return opusReader.ReadLine() ?? throw new IOException("No reply");
        }
        Expect(AskOpus($"AB1 {token} opus") == "OK " + token, "reverse opus login");
        string send = "";
        for (int i = 0; i < 80 && !send.StartsWith("SEND "); i++)
        {
            send = AskOpus($"RECV {opusUdpPort} {i} 0");
            if (!send.StartsWith("SEND ")) Thread.Sleep(25);
        }
        Expect(send.StartsWith("SEND "), "reverse opus starts computer capture");
        using var decode = new PacketCodec("opus", Convert.FromHexString(send[5..]));
        using var decoder = OpusCodecFactory.CreateDecoder(48000, 2);
        var plain = new byte[1275];
        var pcm = new short[480];
        bool audible = false;
        for (int i = 0; i < 12; i++)
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            var datagram = opusUdp.Receive(ref from);
            Expect(decode.TryOpen(datagram, plain, out _, out int length), "reverse opus packet authenticates");
            Expect(decoder.Decode(plain.AsSpan(0, length), pcm, 240, false) == 240, "reverse opus packet decodes");
            if (pcm.Any(s => s != 0)) audible = true;
        }
        Expect(audible, "reverse opus carries captured signal");
        Expect(AskOpus($"RECV {opusUdpPort} 1 0") == "LIVE" && reverse.Streaming, "reverse opus live");
    }
    using (var loopFrame = new ManualResetEventSlim())
    {
        long loopFrames = 0;
        if (devices.Count > 0 && snapshot.Resolve("") is { } defaultDevice)
        {
            int rawPeriods = 0, rawAttempted = 0, rawCompleted = 0;
            foreach (var endpoint in devices)
            {
                if (LowLatencyClient.TryOpen(endpoint.Id) is not { } raw) continue;
                using (raw)
                {
                    var mix = raw.GetMixFormat();
                    var periods = raw.GetSharedPeriods(mix);
                    Console.WriteLine($"LowLatency device={endpoint.Name} mix={mix.SampleRate}/{mix.BitsPerSample}/{mix.Channels}/{mix.Encoding} periods={periods}");
                    if (periods is not { } p || p.Min < 1 || p.Min > p.Default || p.Default > p.Max) continue;
                    rawPeriods++;
                    if (mix.SampleRate != 48000 || mix.Channels != 2) continue;
                    if (!raw.InitializeShared(p.Min, mix, 0x00040000)) continue;
                    rawAttempted++;
                    using var rawSignal = new AutoResetEvent(false);
                    raw.SetEventHandle(rawSignal.SafeWaitHandle.DangerousGetHandle());
                    int rawCapacity = checked((int)raw.GetBufferSize());
                    if (rawCapacity > 0 && raw.RenderBuffer(rawCapacity) != nint.Zero)
                    {
                        raw.RenderRelease(rawCapacity, true);
                        raw.Start();
                        raw.Stop();
                        rawCompleted++;
                    }
                }
            }
            Expect(rawPeriods > 0, "IAudioClient3 shared period query");
            Console.WriteLine($"LowLatency render attempts={rawAttempted} completed={rawCompleted}");
            Expect(rawCompleted == rawAttempted, "IAudioClient3 low-period render buffer");
            using var loop = new LoopbackCapture(defaultDevice.Id, _ => { if (Interlocked.Increment(ref loopFrames) == 20) loopFrame.Set(); });
            Expect(loopFrame.Wait(3000) && loop.Running, "WASAPI loopback idle clock");
            Expect(loop.Error == null, "WASAPI loopback reports no error");
            Console.WriteLine($"Loopback: {loop.Stats}");
        }
    }
    using var reloaded = new Identity(folder.FullName);
    Expect(reloaded.Login(token) != null && reloaded.Fingerprint == id.Fingerprint, "persistent identity");
    reloaded.Forget();
    Expect(reloaded.Login(token) == null, "revocation");
}
finally { folder.Delete(true); }

sealed class FakeCapture : ICaptureSource
{
    readonly Thread thread;
    readonly FrameSink sink;
    readonly ManualResetEventSlim disposed = new();
    volatile bool stopping;
    long captured;
    public FakeCapture(FrameSink sink, string name)
    {
        this.sink = sink;
        thread = new(() => Run()) { IsBackground = true, Name = "FakeCapture " + name };
        thread.Start();
    }
    void Run()
    {
        var frame = new byte[960];
        MemoryMarshal.Cast<byte, short>(frame.AsSpan()).Fill(1234);
        while (!stopping)
        {
            sink(frame);
            Interlocked.Increment(ref captured);
            Thread.Sleep(5);
        }
    }
    public CaptureStats Stats => new(Interlocked.Read(ref captured), 0);
    public string? Error => null;
    public bool WaitDisposed(int ms) => disposed.Wait(ms);
    public void Dispose()
    {
        stopping = true;
        thread.Join(1000);
        disposed.Set();
    }
}

sealed class BrokenCapture : ICaptureSource
{
    public CaptureStats Stats => default;
    public string? Error => "测试电脑音源不可用";
    public void Dispose() { }
}

sealed class Meter : IDisposable, IWaveProvider
{
    public static int Complete;
    readonly IDisposable sink;
    readonly IWaveProvider queue;
    public WaveFormat WaveFormat => queue.WaveFormat;
    int signal;
    public Meter(IWaveProvider q, bool useSpeaker = false)
    {
        queue = q;
        if (useSpeaker)
        {
            sink = new Speaker(Endpoint.Enumerate().First().Id, this);
            return;
        }
        var data = new byte[1920];
        sink = new Timer(_ => {
            lock (data) Read(data, 0, data.Length);
        }, null, 30, 10);
    }
    public int Read(byte[] data, int offset, int count)
    {
        queue.Read(data, offset, count);
        var samples = data.AsSpan(offset, count);
        if (samples.ContainsAnyExcept((byte)0)) Interlocked.Add(ref signal, count);
        samples.Clear(); // Exercise WASAPI without playing a test tone to the user.
        return count;
    }
    public void Dispose()
    {
        sink.Dispose();
        Console.WriteLine($"non-silent buffer bytes: {signal}");
        if (signal > 192000) Interlocked.Increment(ref Complete);
    }
}
