using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AskDroid.Services;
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

                // Replacing the answer FlowDocument while a selection gesture is
                // live crashed WPF's TextSelection on mouse-up (2026-11-22).
                var answer = hud.AnswerTextBlock;
                var initialDocument = answer.Document;
                answer.Selection.Select(answer.Document.ContentStart, answer.Document.ContentEnd);
                Assert.False(answer.Selection.IsEmpty);

                typeof(HudWindow)
                    .GetMethod("ApplySettledDocument", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(hud, new object[] { "## Settled" });
                Assert.Same(initialDocument, answer.Document);

                answer.Selection.Select(answer.Document.ContentStart, answer.Document.ContentStart);
                typeof(HudWindow)
                    .GetMethod("FlushDeferredAnswerDocument", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(hud, null);
                Assert.NotSame(initialDocument, answer.Document);

                hud.Composer.Text = "Keep this draft";

                // Clipboard contention and a failed shell open must land in the
                // status line rather than escape a click handler and terminate
                // the tray app (2026-11-30).
                var turn = new ConversationTurn
                {
                    Id = Guid.NewGuid(),
                    Question = "copy/open",
                    Images = Array.Empty<AttachedImage>(),
                    Answer = "Copy this answer",
                };
                typeof(HudWindow).GetField("_currentTurn", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(hud, turn);

                hud.ClipboardWriter = _ => throw new ExternalException("OpenClipboard failed");
                hud.CopyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.StartsWith("Could not copy:", hud.StatusTextBlock.Text);

                turn.ArchivePath = Path.Combine(
                    Path.GetTempPath(), $"askdroid-missing-{Guid.NewGuid():N}.md");
                hud.OpenFileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("That answer file is no longer on disk", hud.StatusTextBlock.Text);

                var archive = Path.GetTempFileName();
                try
                {
                    turn.ArchivePath = archive;
                    hud.FileOpener = _ => throw new Win32Exception(1155);
                    hud.OpenFileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.StartsWith("Could not open the file:", hud.StatusTextBlock.Text);
                }
                finally
                {
                    File.Delete(archive);
                }

                // Settings persistence failures must come back as a message
                // rather than escape the Save click handler (2026-11-30).
                var settingsWindow = new SettingsWindow();
                AppSettings? savedSettings = null;
                bool? launchAtLogin = null;
                settingsWindow.PersistSettings = saved => savedSettings = saved;
                settingsWindow.ApplyLaunchAtLogin = enabled => launchAtLogin = enabled;
                settingsWindow.EngineBox.SelectedIndex = 1; // droid
                settingsWindow.ModelBox.Text = "unit-test-model";

                // Only values droid accepts may be offered: --auto takes low,
                // medium and high, and Off means no flag (read-only).
                Assert.Equal(
                    new[] { "off", "low", "medium", "high" },
                    settingsWindow.AutonomyBox.Items
                        .OfType<System.Windows.Controls.ComboBoxItem>()
                        .Select(item => item.Tag as string)
                        .ToArray());

                Assert.Null(settingsWindow.TryPersist());
                Assert.NotNull(savedSettings);
                Assert.Equal("droid", savedSettings!.Engine);
                Assert.Equal("unit-test-model", savedSettings.Model);
                Assert.Equal(settingsWindow.LaunchAtLoginBox.IsChecked == true, launchAtLogin);

                settingsWindow.PersistSettings = _ => throw new IOException("settings.json is read-only");
                launchAtLogin = null;
                var saveError = settingsWindow.TryPersist();
                Assert.Contains("settings.json is read-only", saveError);
                Assert.Null(launchAtLogin);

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
