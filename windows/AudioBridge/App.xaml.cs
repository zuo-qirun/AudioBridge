using System.Threading;
using Microsoft.UI.Xaml;

namespace AudioBridge;

public partial class App : Application
{
    private MainWindow? window;
    private readonly EventWaitHandle show = new(false, EventResetMode.AutoReset, @"Local\AudioBridge.Show");
    private readonly Mutex instance = new(false, @"Local\AudioBridge.Instance");
    private RegisteredWaitHandle? activation;

    public App() { InitializeComponent(); }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool first;
        try { first = instance.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first) { show.Set(); Exit(); return; }
        window = new MainWindow();
        window.Activate();
        activation = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => window.Restore(), null, -1, false);
        window.Closed += (_, _) => { activation.Unregister(null); instance.ReleaseMutex(); };
    }
}
