using Microsoft.UI.Xaml;
using Forms = System.Windows.Forms;
using System.Drawing;

namespace AudioBridge;

public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
    private readonly Forms.NotifyIcon tray;
    private bool exiting;
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(System.IO.Path.Combine(System.AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        RootFrame.Navigate(typeof(MainPage));
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new((int)(556 * scale), (int)(680 * scale)));
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 AudioBridge", null, (_, _) => Restore());
        menu.Items.Add("退出", null, (_, _) => DispatcherQueue.TryEnqueue(() => { exiting = true; Close(); }));
        tray = new Forms.NotifyIcon {
            Icon = Icon.ExtractAssociatedIcon(System.Environment.ProcessPath!),
            Text = "AudioBridge · 手机音频", ContextMenuStrip = menu, Visible = true
        };
        tray.DoubleClick += (_, _) => Restore();
        AppWindow.Closing += (_, args) =>
        {
            if (exiting) return;
            args.Cancel = true;
            AppWindow.Hide();
            ((MainPage)RootFrame.Content).SetVisible(false);
        };
        Closed += (_, _) =>
        {
            tray.Dispose();
            menu.Dispose();
            ((MainPage)RootFrame.Content).Dispose();
        };
    }
    internal void Restore() => DispatcherQueue.TryEnqueue(() =>
    {
        ((MainPage)RootFrame.Content).SetVisible(true);
        AppWindow.Show();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Restore();
        Activate();
    });
}
