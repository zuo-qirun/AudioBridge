using System.Windows;
using System.Windows.Controls.Primitives;

namespace AudioBridge;

/// <summary>A small ToggleButton that keeps the WinUI-style IsOn/OnContent/OffContent API.</summary>
public sealed class ToggleSwitch : ToggleButton
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(ToggleSwitch),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOnChanged));

    private string onContent = "";
    private string offContent = "";

    public ToggleSwitch()
    {
        SetResourceReference(StyleProperty, "ToggleSwitchStyle");
    }

    static ToggleSwitch()
    {
        IsCheckedProperty.OverrideMetadata(typeof(ToggleSwitch),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsCheckedChanged));
    }

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    public string OnContent
    {
        get => onContent;
        set { onContent = value ?? ""; UpdateLabel(); }
    }

    public string OffContent
    {
        get => offContent;
        set { offContent = value ?? ""; UpdateLabel(); }
    }

    public event RoutedEventHandler? Toggled;

    private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var toggle = (ToggleSwitch)d;
        var value = (bool)e.NewValue;
        if (toggle.IsChecked != value) toggle.SetCurrentValue(IsCheckedProperty, value);
        toggle.UpdateLabel();
    }

    private static void OnIsCheckedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var toggle = (ToggleSwitch)d;
        bool value = toggle.IsChecked == true;
        if (toggle.IsOn != value) toggle.SetCurrentValue(IsOnProperty, value);
        else toggle.UpdateLabel();
        toggle.Toggled?.Invoke(toggle, new RoutedEventArgs());
    }

    private void UpdateLabel()
    {
        Content = IsOn ? OnContent : OffContent;
    }
}
