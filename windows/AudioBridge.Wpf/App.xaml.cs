using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace AudioBridge;

public partial class App : Application
{
    public static bool IsDarkTheme { get; private set; }

    private MainWindow? window;
    private readonly EventWaitHandle show = new(false, EventResetMode.AutoReset, @"Local\AudioBridge.Show");
    private readonly Mutex instance = new(false, @"Local\AudioBridge.Instance");
    private RegisteredWaitHandle? activation;

    public App()
    {
        InitializeComponent();
        ApplySystemTheme();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool first;
        try { first = instance.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            show.Set();
            Shutdown();
            return;
        }

        window = new MainWindow();
        MainWindow = window;
        window.Show();
        activation = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => window?.Restore(), null, -1, false);
        window.Closed += (_, _) =>
        {
            activation?.Unregister(null);
            try { instance.ReleaseMutex(); } catch { }
        };
    }

    private void ApplySystemTheme()
    {
        bool light = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int i) light = i != 0;
        }
        catch { }
        string? forced = Environment.GetEnvironmentVariable("AUDIOBRIDGE_THEME");
        if (string.Equals(forced, "dark", StringComparison.OrdinalIgnoreCase)) light = false;
        else if (string.Equals(forced, "light", StringComparison.OrdinalIgnoreCase)) light = true;
        IsDarkTheme = !light;

        if (light)
        {
            SetBrush("WindowBackgroundBrush", "#F4F6FA");
            Resources["WindowBackdropBrush"] = Gradient("#FAFBFD", "#EDF2F8");
            SetBrush("CardBackgroundBrush", "#FFFFFF");
            SetBrush("CardStrokeBrush", "#E4E9F1");
            SetBrush("SurfaceMutedBrush", "#F2F5F9");
            SetBrush("DividerBrush", "#E8EDF4");
            SetBrush("TextPrimaryBrush", "#19212B");
            SetBrush("TextSecondaryBrush", "#5D6878");
            SetBrush("AccentBrush", "#0F6CBD");
            SetBrush("AccentHoverBrush", "#115EA3");
            SetBrush("AccentPressedBrush", "#0C3E63");
            SetBrush("AccentForegroundBrush", "#FFFFFF");
            SetBrush("AccentSoftBrush", "#E8F2FC");
            SetBrush("AccentSoftHoverBrush", "#D9EAF9");
            SetBrush("ControlBackgroundBrush", "#FFFFFF");
            SetBrush("ControlStrokeBrush", "#D6DEE9");
            SetBrush("ControlStrokeHoverBrush", "#B4C0D0");
            SetBrush("ControlHoverBrush", "#F3F6FB");
            SetBrush("ControlPressedBrush", "#E7EEF7");
            SetBrush("ControlDisabledBrush", "#F1F3F7");
            SetBrush("ToggleOffBrush", "#9CA8B8");
            SetBrush("ToggleOffHoverBrush", "#7F8C9E");
            SetBrush("ToggleKnobBrush", "#FFFFFF");
            SetBrush("ToggleOnKnobBrush", "#FFFFFF");
            SetBrush("SliderTrackBrush", "#DDE3EC");
            SetBrush("ScrollBarThumbBrush", "#B8C3D2");
            SetBrush("ScrollBarThumbHoverBrush", "#8B9AAF");
            SetBrush("ScrollBarTrackBrush", "#00000000");
            SetEffect("CardShadow", 18, 2, "#1D3557", 0.08);
            SetEffect("PopupShadow", 18, 4, "#0B1B32", 0.18);
            SetEffect("ButtonShadow", 10, 2, "#095A9E", 0.22);
            SetEffect("ThumbShadow", 5, 1, "#001A33", 0.22);
        }
        else
        {
            SetBrush("WindowBackgroundBrush", "#181C22");
            Resources["WindowBackdropBrush"] = Gradient("#202630", "#15191F");
            SetBrush("CardBackgroundBrush", "#222934");
            SetBrush("CardStrokeBrush", "#354152");
            SetBrush("SurfaceMutedBrush", "#1A212B");
            SetBrush("DividerBrush", "#323C4B");
            SetBrush("TextPrimaryBrush", "#F2F5F9");
            SetBrush("TextSecondaryBrush", "#A7B3C5");
            SetBrush("AccentBrush", "#4CC2FF");
            SetBrush("AccentHoverBrush", "#6BCEFF");
            SetBrush("AccentPressedBrush", "#39B0EA");
            SetBrush("AccentForegroundBrush", "#002438");
            SetBrush("AccentSoftBrush", "#193548");
            SetBrush("AccentSoftHoverBrush", "#23485F");
            SetBrush("ControlBackgroundBrush", "#2A3441");
            SetBrush("ControlStrokeBrush", "#3D4A5D");
            SetBrush("ControlStrokeHoverBrush", "#52647C");
            SetBrush("ControlHoverBrush", "#313D4D");
            SetBrush("ControlPressedBrush", "#39485B");
            SetBrush("ControlDisabledBrush", "#232B36");
            SetBrush("ToggleOffBrush", "#6E7C8E");
            SetBrush("ToggleOffHoverBrush", "#8B99AB");
            SetBrush("ToggleKnobBrush", "#F2F5F9");
            SetBrush("ToggleOnKnobBrush", "#002438");
            SetBrush("SliderTrackBrush", "#3B4758");
            SetBrush("ScrollBarThumbBrush", "#536379");
            SetBrush("ScrollBarThumbHoverBrush", "#7488A2");
            SetBrush("ScrollBarTrackBrush", "#00000000");
            SetEffect("CardShadow", 18, 2, "#000000", 0.35);
            SetEffect("PopupShadow", 18, 4, "#000000", 0.5);
            SetEffect("ButtonShadow", 10, 2, "#000000", 0.35);
            SetEffect("ThumbShadow", 5, 1, "#000000", 0.4);
        }
    }

    private void SetBrush(string key, string color) =>
        Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static LinearGradientBrush Gradient(string start, string end) =>
        new(ColorOf(start), ColorOf(end), new Point(0, 0), new Point(0.7, 1));

    private void SetEffect(string key, double blur, double depth, string color, double opacity) =>
        Resources[key] = new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Direction = 270, Color = ColorOf(color), Opacity = opacity };
}
