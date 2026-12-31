using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AudioBridge;
using NAudio.Wave;

internal static class WifiChecks
{
    // All test samples are cleared before the WASAPI buffer is submitted.
    sealed class SilentMeter(AudioQueue audio) : IWaveProvider
    {
        public WaveFormat WaveFormat => audio.WaveFormat;
        public int Active, Unbalanced;
        public int Read(byte[] buffer, int offset, int count)
        {
            audio.Read(buffer, offset, count);
            var data = buffer.AsSpan(offset, count);
            var stereo = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(data);
            int signal = 0, errors = 0;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                if (stereo[i] > 0) signal++;
                if (Math.Abs(stereo[i] + stereo[i + 1]) > 1) errors++;
            }
            data.Clear();
            Interlocked.Add(ref Active, signal);
            Interlocked.Add(ref Unbalanced, errors);
            return count;
        }
    }

    public static void Run(string serial, string phone, string pc, string dex, string apk, string duration,
        string profile, string trace)
    {
        var remote = IPAddress.Parse(phone);
        var local = IPAddress.Parse(pc);
        int seconds = int.Parse(duration, CultureInfo.InvariantCulture);
        if (remote.AddressFamily != AddressFamily.InterNetwork || local.AddressFamily != AddressFamily.InterNetwork ||
            !Regex.IsMatch(dex, @"^/data/local/tmp/audiobridge-[a-f0-9]{32}\.dex\z") ||
            !Regex.IsMatch(apk, @"^/data/app/(?:[A-Za-z0-9_~=-]+/)?dev\.audiobridge-[A-Za-z0-9_~=-]+/base\.apk\z") ||
            seconds is < 5 or > 900 || profile is not ("steady" or "spikes" or "stalls")) throw new ArgumentException();

        var initialization = Stopwatch.StartNew();
        using var file = new StreamWriter(new FileStream(trace, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        using var session = new StreamSession("fast");
        session.Audio.Gain = 1;
        var meter = new SilentMeter(session.Audio);
        var output = OutputSnapshot.Scan().Resolve("") ?? throw new Exception("No default output");
        long scanned = initialization.ElapsedMilliseconds;
        using var speaker = new Speaker(output.Id, meter);
        long opened = initialization.ElapsedMilliseconds;
        using var wlan = WifiStreaming.TryStart(local);
        Console.WriteLine($"setup={scanned}ms speaker={opened - scanned}ms wlan={initialization.ElapsedMilliseconds - opened}ms");
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(local, 0));
        socket.ReceiveBufferSize = 524288;
        socket.ReceiveTimeout = 3000;
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var info = new ProcessStartInfo("adb")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            CreateNoWindow = true, StandardInputEncoding = Encoding.ASCII
        };
        foreach (string arg in new[] { "-s", serial, "shell", "-T", "CLASSPATH=" + dex + ":" + apk, "app_process",
            "/system/bin", "WifiProbe", remote.ToString(), local.ToString(), seconds.ToString(), nonce, profile })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("adb unavailable");
        try
        {
            // This is a new test-only session. No application credentials or audio are read.
            process.StandardInput.NewLine = "\n";
            process.StandardInput.WriteLine(Convert.ToHexString(session.Key));
            process.StandardInput.Flush();
            string? hello = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            if (hello == null || !hello.StartsWith("PORT ") || !int.TryParse(hello[5..], out int port))
                throw new Exception("Phone test did not start");
            socket.Connect(remote, port);
            using var verify = new AesGcm(session.Key, 16);
            byte[] packet = new byte[2048], iv = new byte[12], plain = new byte[960];
            var seen = new bool[seconds * 200];
            int skippedByDesign = profile == "spikes" && seen.Length > 1189 ? 1 + (seen.Length - 1190) / 3023 : 0;
            int received = 0, accepted = 0, slow = 0, signalFrames = 0;
            long start = Stopwatch.GetTimestamp();
            double last = 0, max = 0;
            var stats = session.Audio.Stats;
            var recovery = session.Audio.Recovery;
            var rendering = speaker.Stats;
            socket.Send(Encoding.ASCII.GetBytes(nonce));
            while (Stopwatch.GetElapsedTime(start).TotalSeconds < seconds + 5)
            {
                int length;
                try { length = socket.Receive(packet); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut) { break; }
                double time = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (length != 984) throw new Exception("Wrong packet size");
                long seq = BinaryPrimitives.ReadInt64BigEndian(packet);
                if (seq < 0 || seq >= seen.Length) throw new Exception("Unexpected sequence");
                if (session.Accept(packet.AsSpan(0, length))) accepted++;
                packet.AsSpan(0, 8).CopyTo(iv.AsSpan(4));
                verify.Decrypt(iv, packet.AsSpan(8, 960), packet.AsSpan(968, 16), plain);
                for (int i = 0; i < 240; i++)
                {
                    int expected = 10000 + (int)((seq * 240 + i) & 8191);
                    if (BinaryPrimitives.ReadInt16LittleEndian(plain.AsSpan(i * 4)) != expected ||
                        BinaryPrimitives.ReadInt16LittleEndian(plain.AsSpan(i * 4 + 2)) != -expected)
                        throw new Exception($"PCM mismatch in packet {seq} at frame {i}");
                }
                if (!seen[seq]) { seen[seq] = true; received++; }
                if (last != 0)
                {
                    max = Math.Max(max, time - last);
                    if (time - last > 40) slow++;
                }
                last = time;
                file.WriteLine(FormattableString.Invariant($"{seq} {time:F4}"));
                // Snapshot before any final receive timeout to exclude the end of the test.
                signalFrames = Volatile.Read(ref meter.Active);
                stats = session.Audio.Stats;
                recovery = session.Audio.Recovery;
                rendering = speaker.Stats;
                if (received % 6000 == 0 || seq == seen.Length - 1)
                {
                    Console.WriteLine($"received={received} elapsed={time:F0}ms wait={recovery.MeanWaitMs:F1}ms resets={stats.Resets} missing={stats.Lost}");
                    file.Flush();
                }
                if (received == seen.Length - skippedByDesign) break;
                // The final sequence number can overtake an earlier packet.
                // Keep draining reordered data without counting the trailing silence.
                if (seq == seen.Length - 1) socket.ReceiveTimeout = 1000;
            }
            if (!process.WaitForExit(5000) || process.ExitCode != 0) throw new Exception("Phone test failed");
            var response = process.StandardOutput.ReadLine()?.Split(' ');
            if (response is not ["SENT", var sent, "SKIPPED", var skipped]) throw new Exception("Missing sender report");
            if (int.Parse(sent) + int.Parse(skipped) != seen.Length || int.Parse(skipped) != skippedByDesign)
                throw new Exception("Incomplete sender run");
            Console.WriteLine($"sent={sent} skipped={skipped} received={received} accepted={accepted} " +
                $"network loss={int.Parse(sent) - received} longest={max:F1}ms gaps>40ms={slow} " +
                $"wait={recovery.MeanWaitMs:F1}ms resets={stats.Resets} missing={stats.Lost} late={stats.Late} " +
                $"waiting={recovery.WaitingMs}ms trimmed={recovery.Trimmed} signal={signalFrames} unbalanced={meter.Unbalanced} render={rendering}");
            if (received < int.Parse(sent) * .95 || signalFrames < seconds * 48000 * .9 ||
                meter.Unbalanced != 0 || !speaker.Running) throw new Exception("Unstable test or broken stereo path");
            Console.WriteLine("PASS authenticated Wi-Fi PCM, sample values and silent WASAPI playback");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(2000)) process.Kill();
            }
        }
    }
}
