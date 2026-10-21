using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AskDroid.Views;

/// <summary>Visual severity of the collapsed-run pill.</summary>
public enum PillTone
{
    Running,
    Done,
    Interrupted,
    Failed,
}

public partial class PillWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private bool _autoHideWhenSettled;

    public event EventHandler? ReopenRequested;

    public PillWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        MouseLeftButtonDown += OnPillMouseLeftButtonDown;
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => RestartHideCountdown();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (_autoHideWhenSettled && !IsMouseOver)
            {
                _autoHideWhenSettled = false;
                Hide();
            }
        };
    }

    private void OnPillMouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
    {
        _hideTimer.Stop();
        _autoHideWhenSettled = false;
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
        Pill.BeginAnimation(OpacityProperty, null);
        Pill.Opacity = 1;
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

    private void StopPulse()
    {
        Pill.BeginAnimation(OpacityProperty, null);
        Pill.Opacity = 1;
    }

    public void SetRunning(string text)
    {
        _hideTimer.Stop();
        _autoHideWhenSettled = false;
        ApplyTone(PillTone.Running);
        PillText.Text = text;
        StartPulse();
    }

    public void SetSettled(string text, bool autoHide, PillTone tone = PillTone.Done)
    {
        StopPulse();
        ApplyTone(tone);
        PillText.Text = text;
        _hideTimer.Stop();
        _autoHideWhenSettled = autoHide;
        RestartHideCountdown();
    }

    private void ApplyTone(PillTone tone)
    {
        var dotBrush = tone switch
        {
            PillTone.Failed => "ErrorBrush",
            PillTone.Interrupted => "AskBrush",
            PillTone.Done => "DimBrush",
            _ => "StatusDotBrush",
        };
        PillDot.SetResourceReference(Shape.FillProperty, dotBrush);
        PillText.SetResourceReference(
            TextBlock.ForegroundProperty,
            tone == PillTone.Failed ? "ErrorBrush" : "TextBrush");
    }

    private void RestartHideCountdown()
    {
        if (!_autoHideWhenSettled || IsMouseOver)
            return;

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void SetText(string text) => PillText.Text = text;
}
