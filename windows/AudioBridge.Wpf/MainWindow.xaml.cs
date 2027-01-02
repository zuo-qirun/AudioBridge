using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using DrawingIcon = System.Drawing.Icon;
using Forms = System.Windows.Forms;

namespace AudioBridge;

public sealed partial class MainWindow : Window
{
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ContextMenuStrip menu;
    private bool exiting;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyTitleBarTheme();

        menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 AudioBridge", null, (_, _) => Restore());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            exiting = true;
            Close();
        })));

        DrawingIcon? trayIcon = DrawingIcon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon ?? System.Drawing.SystemIcons.Application,
            Text = "AudioBridge · 手机音频",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => Restore();

        Closing += (_, args) =>
        {
            if (exiting) return;
            args.Cancel = true;
            Hide();
            Page.SetVisible(false);
        };
        Closed += (_, _) =>
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            Page.Dispose();
            Application.Current.Shutdown();
        };
    }

    internal void Restore()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(Restore));
            return;
        }
        Page.SetVisible(true);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ApplyTitleBarTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = App.IsDarkTheme ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        if (App.IsDarkTheme)
        {
            // COLORREF (0x00BBGGRR) matching the dark WindowBackgroundBrush #181C22.
            int caption = 0x00221C18;
            _ = DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
