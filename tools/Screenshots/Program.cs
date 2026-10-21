using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AskDroid.Services;
using AskDroid.Views;

namespace AskDroid.Screenshots;

internal sealed class PerformanceReport
{
    public required string Markdown { get; init; }
}

internal static class Program
{
    private static readonly Color LightDesktop = Color.FromRgb(0xE9, 0xED, 0xF2);
    private static readonly Color DarkDesktop = Color.FromRgb(0x13, 0x15, 0x17);

    [STAThread]
    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");

        var repositoryRoot = FindRepositoryRoot();
        var outputDirectory = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.Combine(repositoryRoot, "artifacts", "ui-screens");
        Directory.CreateDirectory(outputDirectory);

        // Pumping the dispatcher must not run App.OnStartup (tray, hotkey,
        // single-instance signaling). Share only the production resources.
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            Resources = new ResourceDictionary
            {
                Source = new Uri("/AskDroid;component/AppResources.xaml", UriKind.Relative),
            },
        };
        AppTheme.ApplyTheme(app.Resources, useLightTheme: true);

        Console.WriteLine($"AskDroid screen capture → {outputDirectory}");
        Console.WriteLine();

        var results = new List<CaptureResult>();
        foreach (var screen in Screens.All())
        {
            foreach (var dark in screen.IncludeDark ? new[] { false, true } : new[] { false })
            {
                AppTheme.ApplyTheme(app.Resources, useLightTheme: !dark);
                var id = dark ? $"{screen.Id}-dark" : screen.Id;

                try
                {
                    var instance = screen.Build();
                    var options = DeriveOptions(screen.Options, instance.Window, dark);
                    var result = Capture.CaptureScreen(
                        id, screen.Title, screen.Group, screen.Notes, instance, outputDirectory, options);
                    results.Add(result);
                    Console.WriteLine(
                        $"{id,-28} {result.Width,6:0}×{result.Height,-6:0} " +
                        $"{result.CaptureMs,7:0.0} ms {result.Elements.Count,4} nodes");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{id,-28} FAILED: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        var performance = MeasurePerformance();
        Audit.Write(results, performance, outputDirectory);

        Console.WriteLine();
        foreach (var preview in new[] { "hud-idle", "hud-streaming", "hud-done-dark", "settings-pi", "history-list", "pill-done" })
        {
            var match = results.FirstOrDefault(item => item.Id == preview);
            if (match is not null)
            {
                Console.WriteLine($"── {match.Id} ──");
                Console.WriteLine(match.Ascii);
            }
        }

        Console.WriteLine($"Wrote {results.Count} captures + audit.md to {outputDirectory}");
        return results.Count == 0 ? 1 : 0;
    }

    /// <summary>Mirrors the window's own sizing rules so the crop matches what the user sees.</summary>
    private static CaptureOptions DeriveOptions(CaptureOptions declared, Window window, bool dark)
    {
        var fixedWidth = declared.FixedWidth;
        if (fixedWidth is null &&
            !double.IsNaN(window.Width) && window.Width > 0 &&
            window.SizeToContent is SizeToContent.Manual or SizeToContent.Height)
            fixedWidth = window.Width;

        var fixedHeight = declared.FixedHeight;
        var maxHeight = declared.MaxHeight;
        if (fixedHeight is null)
        {
            if (window.SizeToContent == SizeToContent.Manual &&
                !double.IsNaN(window.Height) && window.Height > 0)
                fixedHeight = window.Height;
            else if (!double.IsPositiveInfinity(window.MaxHeight))
                maxHeight = Math.Min(maxHeight, window.MaxHeight);
        }

        return new CaptureOptions
        {
            FixedWidth = fixedWidth,
            FixedHeight = fixedHeight,
            MaxHeight = maxHeight,
            Pad = declared.Pad,
            Scale = declared.Scale,
            Desktop = dark ? DarkDesktop : LightDesktop,
        };
    }

    private static PerformanceReport MeasurePerformance()
    {
        var markdown = new System.Text.StringBuilder();
        markdown.AppendLine("## Rendering cost (measured on this machine)");
        markdown.AppendLine();
        markdown.AppendLine("Markdown settle is the median of 5 runs. Transcript probes are single runs; " +
                            "streaming batches include dispatcher work and report total time and mean per append.");
        markdown.AppendLine();
        markdown.AppendLine("| Probe | Time |");
        markdown.AppendLine("| --- | ---: |");

        foreach (var (label, characters) in new (string, int)[]
                 {
                     ("Markdown settle — 1 KB answer", 1_024),
                     ("Markdown settle — 10 KB answer", 10_240),
                     ("Markdown settle — 50 KB answer", 51_200),
                 })
        {
            var text = BuildMarkdownAnswer(characters);
            var samples = new List<double>();
            for (var run = 0; run < 5; run++)
            {
                var stopwatch = Stopwatch.StartNew();
                var document = MarkdownRenderer.Render(text, null);
                stopwatch.Stop();
                samples.Add(stopwatch.Elapsed.TotalMilliseconds);
                GC.KeepAlive(document);
            }

            var median = Median(samples);
            markdown.AppendLine($"| {label} | {median:0.00} ms |");
        }

        var hud = new HudWindow();
        var root = (FrameworkElement)hud.Content;
        LayoutAt(root, 680);

        foreach (var turns in new[] { 1, 10, 30 })
        {
            var state = Reflect.Field<ConversationState>(hud, "_conversation");
            state.Clear();
            Reflect.Field<HashSet<Guid>>(hud, "_expandedTurns").Clear();
            for (var index = 0; index < turns; index++)
            {
                var turn = state.BeginTurn($"Question {index + 1}: how does the archive behave?", Array.Empty<AttachedImage>());
                turn.Status = ConversationTurnStatus.Completed;
                turn.Answer = BuildMarkdownAnswer(600);
                turn.DurationText = "1.2s";
            }

            var current = state.BeginTurn("Current question", Array.Empty<AttachedImage>());
            current.Answer = BuildMarkdownAnswer(900);
            current.Status = ConversationTurnStatus.Completed;
            Reflect.SetField(hud, "_currentTurn", current);

            var stopwatch = Stopwatch.StartNew();
            Reflect.Call(hud, "RenderTranscript");
            var build = stopwatch.Elapsed.TotalMilliseconds;
            stopwatch.Restart();
            LayoutAt(root, 680);
            var layout = stopwatch.Elapsed.TotalMilliseconds;

            markdown.AppendLine($"| Transcript rebuild — {turns} past turns (build) | {build:0.00} ms |");
            markdown.AppendLine($"| Transcript rebuild — {turns} past turns (+layout) | {build + layout:0.00} ms |");
        }

        // Every historical turn expanded is the expensive case: one RichTextBox per turn.
        var stateAll = Reflect.Field<ConversationState>(hud, "_conversation");
        foreach (var turn in stateAll.Turns)
            Reflect.Field<HashSet<Guid>>(hud, "_expandedTurns").Add(turn.Id);
        var expandedWatch = Stopwatch.StartNew();
        Reflect.Call(hud, "RenderTranscript");
        var expandedBuild = expandedWatch.Elapsed.TotalMilliseconds;
        expandedWatch.Restart();
        LayoutAt(root, 680);
        var expandedLayout = expandedWatch.Elapsed.TotalMilliseconds;
        markdown.AppendLine($"| Transcript rebuild — 30 turns, all expanded, first build | {expandedBuild:0.00} ms |");
        markdown.AppendLine($"| Transcript rebuild — 30 turns, all expanded, first build (+layout) | {expandedBuild + expandedLayout:0.00} ms |");

        // Second and later renders reuse cached turn visuals; only new turns are built.
        var cachedWatch = Stopwatch.StartNew();
        Reflect.Call(hud, "RenderTranscript");
        var cachedBuild = cachedWatch.Elapsed.TotalMilliseconds;
        cachedWatch.Restart();
        LayoutAt(root, 680);
        var cachedLayout = cachedWatch.Elapsed.TotalMilliseconds;
        markdown.AppendLine($"| Transcript rebuild — 30 turns expanded, cached rerender | {cachedBuild + cachedLayout:0.00} ms |");

        // Streaming: 300 flushes of a 24-character delta (10 seconds of updates at 30 fps).
        var streamingHud = new HudWindow();
        var streamingRoot = (FrameworkElement)streamingHud.Content;
        LayoutAt(streamingRoot, 680);
        var streamingState = Reflect.Field<ConversationState>(streamingHud, "_conversation");
        var running = streamingState.BeginTurn("Stream a long answer", Array.Empty<AttachedImage>());
        Reflect.SetField(streamingHud, "_currentTurn", running);
        Reflect.Call(streamingHud, "BeginStreamingDocument");
        LayoutAt(streamingRoot, 680);

        var chunk = new string('x', 24);
        for (var batch = 1; batch <= 3; batch++)
        {
            var streamWatch = Stopwatch.StartNew();
            for (var index = 0; index < 300; index++)
            {
                Reflect.Call(streamingHud, "AppendAnswerText", chunk, false);
                PumpBackgroundWork(streamingHud);
            }
            streamWatch.Stop();
            var batchMs = streamWatch.Elapsed.TotalMilliseconds;
            markdown.AppendLine(
                $"| Streaming append batch {batch}: 300 × 24 chars " +
                $"(answer now {batch * 7.2:0.0} KB) | {batchMs:0.0} ms ({batchMs / 300:0.00} ms each) |");
        }

        // Same growth with the reader scrolled away from the bottom: no auto-scroll
        // is requested, but dispatcher pumping still includes deferred layout.
        streamingHud.TranscriptScrollViewer.ScrollToTop();
        streamingHud.UpdateLayout();
        var noScrollWatch = Stopwatch.StartNew();
        for (var index = 0; index < 300; index++)
        {
            Reflect.Call(streamingHud, "AppendAnswerText", chunk, false);
            PumpBackgroundWork(streamingHud);
        }
        noScrollWatch.Stop();
        var noScrollMs = noScrollWatch.Elapsed.TotalMilliseconds;
        markdown.AppendLine(
            $"| Streaming append batch 4: reader scrolled away (control) | " +
            $"{noScrollMs:0.0} ms ({noScrollMs / 300:0.00} ms each) |");



        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var managed = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        var privateBytes = Process.GetCurrentProcess().PrivateMemorySize64 / (1024.0 * 1024.0);
        markdown.AppendLine();
        markdown.AppendLine($"Retained managed memory after all probes: **{managed:0.0} MB** " +
                            $"(process private bytes {privateBytes:0.0} MB).");

        return new PerformanceReport { Markdown = markdown.ToString() };
    }

    /// <summary>
    /// Drains queued dispatcher work — the coalesced ScrollToEnd and the layout
    /// pass it triggers — the way it would complete between real streamed flushes.
    /// Without this the first append queues the scroll and every later append
    /// short-circuits on the pending flag, so nothing is laid out or scrolled.
    /// </summary>
    private static void PumpBackgroundWork(Window window)
    {
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void LayoutAt(FrameworkElement root, double width)
    {
        root.Measure(new Size(width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
        root.UpdateLayout();
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values.Count % 2 == 1
            ? values[values.Count / 2]
            : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }

    private static string BuildMarkdownAnswer(int approximateCharacters)
    {
        var builder = new System.Text.StringBuilder();
        var index = 0;
        while (builder.Length < approximateCharacters)
        {
            index++;
            builder.AppendLine($"### Section {index}");
            builder.AppendLine();
            builder.AppendLine("Streaming text is appended to one paragraph so the answer grows mid-word, " +
                               "and each flush only scrolls when the reader was already at the bottom.");
            builder.AppendLine();
            builder.AppendLine("- **Engine**: persistent process reused across turns");
            builder.AppendLine("- **Archive**: one Markdown file per conversation");
            builder.AppendLine();
            builder.AppendLine("```csharp");
            builder.AppendLine("var result = await engine.SendAsync(request, turn.Id);");
            builder.AppendLine("```");
            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static string FindRepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, "AskDroid.csproj")))
                return directory;
            directory = Path.GetDirectoryName(directory);
        }

        return Directory.GetCurrentDirectory();
    }
}
