using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AudioBridge;

public sealed class NumberBoxValueChangedEventArgs : EventArgs
{
    public NumberBoxValueChangedEventArgs(double newValue) => NewValue = newValue;
    public double NewValue { get; }
}

public partial class NumberBox : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(NumberBox),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    private string header = "";

    public NumberBox()
    {
        InitializeComponent();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum { get; set; } = 0;
    public double Maximum { get; set; } = 100;
    public double SmallChange { get; set; } = 1;

    public string Header
    {
        get => header;
        set
        {
            header = value ?? "";
            HeaderText.Text = header;
            HeaderText.Visibility = header.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public event EventHandler<NumberBoxValueChangedEventArgs>? ValueChanged;

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (NumberBox)d;
        box.UpdateText();
        box.ValueChanged?.Invoke(box, new NumberBoxValueChangedEventArgs((double)e.NewValue));
    }

    private void UpdateText()
    {
        Input.Text = Value.ToString("0.###", CultureInfo.CurrentCulture);
    }

    private bool TryCommit()
    {
        if (double.TryParse(Input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double parsed) ||
            double.TryParse(Input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            if (double.IsFinite(parsed))
            {
                double clamped = Math.Clamp(parsed, Minimum, Maximum);
                if (clamped != Value) SetCurrentValue(ValueProperty, clamped);
                else UpdateText();
                return true;
            }
        }
        UpdateText();
        return false;
    }

    private void InputLostFocus(object sender, RoutedEventArgs e) => TryCommit();

    private void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TryCommit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            UpdateText();
            e.Handled = true;
        }
    }

    private void Step(double delta)
    {
        TryCommit();
        double next = Math.Round(Math.Clamp(Value + delta, Minimum, Maximum), 3);
        if (next != Value) SetCurrentValue(ValueProperty, next);
    }

    private void Decrement(object sender, RoutedEventArgs e) => Step(-SmallChange);

    private void Increment(object sender, RoutedEventArgs e) => Step(SmallChange);
}
