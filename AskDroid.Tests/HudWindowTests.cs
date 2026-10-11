using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AskDroid.Views;
using Xunit;

namespace AskDroid.Tests;

public sealed class HudWindowTests
{
    [Fact]
    public void Close_HidesHudAndAllowsTrayToggleToReopenUntilApplicationShutdown()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            App? app = null;
            HudWindow? hud = null;
            try
            {
                app = new App();
                app.InitializeComponent();
                hud = new HudWindow();
                var closed = false;
                hud.Closed += (_, _) => closed = true;
                hud.Show();
                hud.Composer.Text = "Keep this draft";

                hud.Close();

                Assert.False(closed);
                Assert.False(hud.IsVisible);
                hud.ToggleFromHotkey();
                Assert.True(hud.IsVisible);
                Assert.Equal("Keep this draft", hud.Composer.Text);
                hud.ToggleFromHotkey();
                Assert.False(hud.IsVisible);
                hud.ToggleFromHotkey();
                Assert.True(hud.IsVisible);

                // Closing during a run must retain the live HUD and show its pill.
                typeof(HudWindow).GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(hud, true);
                hud.Close();
                Assert.False(closed);
                Assert.False(hud.IsVisible);
                var pill = Assert.Single(app.Windows.OfType<PillWindow>());
                Assert.True(pill.IsVisible);
                hud.ToggleFromHotkey();
                Assert.True(hud.IsVisible);
                Assert.False(pill.IsVisible);

                // Explicit tray Quit must still close the HUD despite cancellation.
                app.Exit += (_, _) => app.Dispatcher.BeginInvokeShutdown(
                    System.Windows.Threading.DispatcherPriority.Background);
                app.Shutdown();
                System.Windows.Threading.Dispatcher.Run();
                Assert.True(closed);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                hud?.Shutdown();
                if (app is not null && !app.Dispatcher.HasShutdownStarted)
                    app.Shutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "HUD lifecycle test did not finish.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void AppendStreamingRun_CoalescesOnlyAdjacentTextWithTheSameBrush()
    {
        var paragraph = new Paragraph();
        var normal = new SolidColorBrush(Colors.Black);
        var dim = new SolidColorBrush(Colors.Gray);

        HudWindow.AppendStreamingRun(paragraph, "first", normal);
        HudWindow.AppendStreamingRun(paragraph, " second", normal);
        HudWindow.AppendStreamingRun(paragraph, " aside", dim);
        HudWindow.AppendStreamingRun(paragraph, " resumed", normal);

        var runs = paragraph.Inlines.Cast<Run>().ToArray();
        Assert.Equal(3, runs.Length);
        Assert.Equal("first second", runs[0].Text);
        Assert.Same(normal, runs[0].Foreground);
        Assert.Equal(" aside", runs[1].Text);
        Assert.Same(dim, runs[1].Foreground);
        Assert.Equal(" resumed", runs[2].Text);
        Assert.Same(normal, runs[2].Foreground);
    }
}
