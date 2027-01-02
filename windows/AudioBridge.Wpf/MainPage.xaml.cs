using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace AudioBridge;

public sealed partial class MainPage : UserControl, IDisposable
{
    private record Settings(string Id = "", string Name = "", int Volume = 70, bool Enabled = true,
        string CaptureId = "", string CaptureName = "", int ReceiveTargetMs = 0, int? ComputerVolume = null);
    private readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioBridge");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Settings settings = new(ComputerVolume: 100);
    private Identity? identity;
    private Receiver? receiver;
    private bool updating;
    private string[] addresses = [];
    private OutputSnapshot? outputs;
    private OutputMonitor? monitor;
    private readonly CancellationTokenSource lifetime = new();
    private Task saveTask = Task.CompletedTask;
    private int revision;
    private volatile bool saveFailed;
    private string config => Path.Combine(folder, "settings.json");

    public MainPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Keyboard.ClearFocus();
        try
        {
            if (File.Exists(config)) settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config)) ?? new();
            identity = new Identity(folder);
            receiver = new Receiver(identity);
            receiver.Start(false);
            var dispatcher = Dispatcher;
            monitor = new OutputMonitor(snapshot => { dispatcher.InvokeAsync(() => UpdateDevices(snapshot)); });
            _ = WatchNetwork(receiver, lifetime.Token);
            if (Environment.GetEnvironmentVariable("AUDIOBRIDGE_DIAGNOSTICS") == "1")
                _ = Task.Run(() => RecordCounters(receiver, lifetime.Token));
            Volume.Value = Math.Clamp(settings.Volume, 0, 100);
            // The old shared 0–100 slider applied twice its displayed gain to PC audio.
            ComputerVolume.Value = Math.Clamp(settings.ComputerVolume ?? 2 * (int)Volume.Value, 0, Receiver.MaxComputerVolume);
            EnabledSwitch.IsOn = settings.Enabled;
            int target = AudioQueue.NormalizeTarget(settings.ReceiveTargetMs);
            AutoBuffer.IsOn = target == 0;
            BufferMs.Value = target == 0 ? 20 : target;
            AutoBuffer.Toggled += (_, _) => Change();
            BufferMs.ValueChanged += (_, args) =>
            {
                int ms = double.IsFinite(args.NewValue) ? AudioQueue.NormalizeTarget((int)Math.Round(args.NewValue)) : 20;
                if (BufferMs.Value != ms) BufferMs.Value = ms;
                else Change();
            };
            Volume.ValueChanged += (_, _) => Change();
            ComputerVolume.ValueChanged += (_, _) => Change();
            EnabledSwitch.Toggled += (_, _) => Change();
            Change(false);
            timer.Tick += (_, _) => Refresh();
            Refresh();
            timer.Start();
        }
        catch (Exception e)
        {
            State.Text = "无法启动接收端";
            Detail.Text = e.Message;
            Pair.IsEnabled = EnabledSwitch.IsEnabled = false;
            Dispose();
        }
    }

    // Explicitly enabled for local tests only. No audio, addresses or pairing data.
    private async Task RecordCounters(Receiver server, CancellationToken token)
    {
        try
        {
            string file = Path.Combine(folder, $"timing-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
            using var writer = new StreamWriter(file + ".csv") { AutoFlush = true };
            writer.WriteLine("utc,mode,rttMs,queueMs,targetMs,meanWaitMs,played,missing,late,resets,waitingMs,trimmed,wlan,session,capacityFrames,fillFrames,paddingFrames,emptyCallbacks,callbacks,acceptedUtc,playMs,firstPacketMs,firstReadMs");
            using var packets = new StreamWriter(file + ".tsv");
            var arrivals = new ConcurrentQueue<(long Session, long Sequence, long Time)>();
            server.Arrival = (session, seq) =>
            {
                if (arrivals.Count < 4096) arrivals.Enqueue((session, seq, Stopwatch.GetTimestamp()));
            };
            long current = -1, origin = 0;
            using var tick = new PeriodicTimer(TimeSpan.FromSeconds(1));
            for (int i = 0; i < 3600 && await tick.WaitForNextTickAsync(token); i++)
            {
                string sample = server.Counters;
                if (sample.Length > 0) writer.WriteLine($"{DateTime.UtcNow:O},{sample}");
                while (arrivals.TryDequeue(out var p))
                {
                    if (p.Session != current) { current = p.Session; origin = p.Time; }
                    double ms = (p.Time - origin) * 1000.0 / Stopwatch.Frequency;
                    packets.WriteLine(FormattableString.Invariant($"{p.Sequence} {ms:F4} {p.Session}"));
                }
                packets.Flush();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { server.Arrival = null; }
    }

    private void Change(bool persist = true)
    {
        if (receiver == null) return;
        receiver.Gain = (float)Volume.Value / 100;
        receiver.ComputerVolume = (int)ComputerVolume.Value;
        Percent.Text = $"{Volume.Value:0}%";
        ComputerPercent.Text = $"{ComputerVolume.Value:0}%";
        int target = AutoBuffer.IsOn ? 0 : (int)BufferMs.Value;
        receiver.ReceiveTargetMs = target;
        BufferMs.Visibility = AutoBuffer.IsOn ? Visibility.Collapsed : Visibility.Visible;
        BufferHint.Text = AutoBuffer.IsOn ? "根据网络抖动调整。电脑声音送到手机时，请在手机上调节。" :
            "10–300 ms，每次 5 ms。声音慢就调小，断续或声音过早就调大。";
        settings = settings with { Volume = (int)Volume.Value, ComputerVolume = (int)ComputerVolume.Value,
            Enabled = EnabledSwitch.IsOn, ReceiveTargetMs = target };
        SetRoute();
        if (!persist) return;
        var copy = settings;
        int version = Interlocked.Increment(ref revision);
        string path = config;
        saveTask = saveTask.ContinueWith(_ =>
        {
            if (Volatile.Read(ref revision) != version) return;
            try
            {
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(copy));
                File.Move(path + ".tmp", path, true);
                saveFailed = false;
            }
            catch (Exception) { saveFailed = true; }
        }, TaskScheduler.Default);
    }

    private async Task WatchNetwork(Receiver server, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var ips = await Task.Run(() =>
                {
                    var network = Receiver.Addresses();
                    server.Announce(network);
                    return network.Select(a => a.ToString()).ToArray();
                }, token);
                if (token.IsCancellationRequested) break;
                if (!ips.SequenceEqual(addresses))
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        addresses = ips;
                        Addresses.ItemsSource = ips;
                        Addresses.SelectedIndex = ips.Length > 0 ? 0 : -1;
                    });
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { await Task.Delay(10000, token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void UpdateDevices(OutputSnapshot snapshot)
    {
        if (receiver == null) return;
        outputs = snapshot;
        var choices = snapshot.Devices.Prepend(new Endpoint("", "跟随系统默认输出")).ToList();
        if (settings.Id != "" && snapshot.Resolve(settings.Id) == null)
            choices.Add(new Endpoint(settings.Id, settings.Name + "（未连接）"));
        var sources = snapshot.Devices.Prepend(new Endpoint("", "跟随系统默认输出")).ToList();
        if (settings.CaptureId != "" && snapshot.Resolve(settings.CaptureId) == null)
            sources.Add(new Endpoint(settings.CaptureId, settings.CaptureName + "（未连接）"));
        updating = true;
        try
        {
            Devices.ItemsSource = choices;
            Devices.SelectedItem = choices.First(d => d.Id == settings.Id);
            Sources.ItemsSource = sources;
            Sources.SelectedItem = sources.First(d => d.Id == settings.CaptureId);
        }
        finally { updating = false; }
        SetRoute();
        Refresh();
    }

    private void SetRoute()
    {
        if (receiver == null) return;
        var chosen = outputs?.Resolve(settings.Id);
        receiver.Output = new(chosen?.Id ?? "", settings.Enabled && chosen != null);
        var source = outputs?.Resolve(settings.CaptureId);
        receiver.Capture = new(source?.Id ?? "", settings.Enabled && source != null);
        string hint = settings.Id == ""
            ? $"当前输出 · {chosen?.Name ?? "暂无设备"}。耳机断开时可能切到电脑扬声器。"
            : "固定到所选设备，断开时手机恢复本地播放，重连后自动流转。";
        if (Hint.Text != hint) Hint.Text = hint;
        string capture = settings.CaptureId == ""
            ? $"当前音源 · {source?.Name ?? "暂无设备"}。采集该设备上所有应用的系统声音。"
            : "固定采集所选设备，断开时手机停止播放，重连后自动恢复。";
        if (CaptureHint.Text != capture) CaptureHint.Text = capture;
    }

    private void SelectDevice(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Devices.SelectedItem is not Endpoint device || device.Id == settings.Id) return;
        settings = settings with { Id = device.Id, Name = device.Name };
        Change();
        Refresh();
    }

    private void SelectSource(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Sources.SelectedItem is not Endpoint source || source.Id == settings.CaptureId) return;
        settings = settings with { CaptureId = source.Id, CaptureName = source.Name };
        Change();
        Refresh();
    }

    public void SetVisible(bool visible)
    {
        if (!visible)
        {
            timer.Stop();
            if (PairPanel.Visibility == Visibility.Visible) HidePair();
            return;
        }
        Refresh();
        timer.Start();
    }

    private void Refresh()
    {
        if (receiver == null || identity == null) return;
        State.Text = !settings.Enabled ? "已暂停流转" : receiver.State;
        Detail.Text = outputs == null ? "正在读取播放设备…" :
            !settings.Enabled ? "电脑音频与手机音频均已暂停。手机音频送电脑和电脑音频送手机不能同时进行。" :
            receiver.Peer.Length > 0 ? "已连接 · " + receiver.Peer :
            identity.Paired ? "已配对，请在手机上开始流转并选择方向。" : "请在手机上打开 AudioBridge，扫描配对码。";
        Stats.Text = receiver.Metrics;
        StatsPanel.Visibility = Stats.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Forget.IsEnabled = identity.Paired;
        Pair.IsEnabled = receiver.Peer.Length == 0;
        if (identity.PairingCode == null && PairPanel.Visibility == Visibility.Visible) HidePair();
        Footer.Text = saveFailed ? "偏好设置未保存" : receiver.Discovery.Length > 0 ? receiver.Discovery :
            "关闭窗口后在托盘运行  ·  " + (addresses.FirstOrDefault() ?? "未连接局域网");
    }

    private void ShowPair(object sender, RoutedEventArgs e)
    {
        if (identity == null) return;
        if (PairPanel.Visibility == Visibility.Visible) { HidePair(); return; }
        identity.EnablePairing();
        PairPanel.Visibility = Visibility.Visible;
        Pair.Content = "收起配对码";
        Draw();
        PairPanel.UpdateLayout();
        PairPanel.BringIntoView();
    }

    public void HidePair()
    {
        identity?.CancelPairing();
        PairPanel.Visibility = Visibility.Collapsed;
        Code.Source = null;
        Manual.Text = "";
        Pair.Content = "配对手机";
    }

    private void RefreshCode(object sender, SelectionChangedEventArgs e) => Draw();

    private void Draw()
    {
        Code.Source = null;
        if (identity?.PairingCode is not string pin || Addresses.SelectedItem is not string ip) return;
        var hash = identity.Fingerprint;
        Manual.Text = $"手动配对码   {pin}   ·   指纹   " + string.Join(" ", Enumerable.Range(0, 6).Select(i => hash.Substring(4 * i, 4)));
        var bytes = PngByteQRCodeHelper.GetQRCode($"AB1|{ip}|{hash}|{pin}", QRCodeGenerator.ECCLevel.M, 7);
        var bitmap = new BitmapImage();
        using (var stream = new MemoryStream(bytes))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
        }
        bitmap.Freeze();
        Code.Source = bitmap;
    }

    private void RemovePhone(object sender, RoutedEventArgs e)
    {
        var confirm = new ConfirmDialog("取消与手机的配对？", "当前流转将停止，手机可能恢复外放。下次连接需要重新扫码。");
        var owner = Window.GetWindow(this);
        if (owner != null) confirm.Owner = owner;
        if (confirm.ShowDialog() == true)
        {
            receiver?.Revoke();
            HidePair();
            Refresh();
        }
    }

    public void Dispose()
    {
        timer.Stop();
        lifetime.Cancel();
        monitor?.Dispose();
        saveTask.Wait(500);
        receiver?.Dispose();
        identity?.Dispose();
        receiver = null;
        identity = null;
    }
}
