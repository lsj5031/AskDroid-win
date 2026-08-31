using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace AskDroid.Views;

public partial class PillWindow : Window
{
    public event EventHandler? ReopenRequested;

    public PillWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        MouseLeftButtonDown += OnPillMouseLeftButtonDown;
        StartPulse();
    }

    private void OnPillMouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
    {
        ReopenRequested?.Invoke(this, EventArgs.Empty);

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove throws if the button was released before the drag started.
        }
    }

    private void StartPulse()
    {
        if (!SystemParameters.ClientAreaAnimation)
            return; // respect reduced-motion

        var pulse = new DoubleAnimation
        {
            From = 1.0,
            To = 0.55,
            Duration = TimeSpan.FromMilliseconds(600),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };

        Pill.BeginAnimation(OpacityProperty, pulse);
    }

    public void SetText(string text) => PillText.Text = text;
}
