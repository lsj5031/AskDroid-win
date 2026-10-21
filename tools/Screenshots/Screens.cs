using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AskDroid.Services;
using AskDroid.Views;

namespace AskDroid.Screenshots;

internal sealed class ScreenDefinition
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Title { get; init; }
    public required Func<ScreenInstance> Build { get; init; }
    public string Notes { get; init; } = string.Empty;
    public CaptureOptions Options { get; init; } = new();
    public bool IncludeDark { get; init; } = true;
}

/// <summary>
/// Builds every reachable surface of AskDroid. States that normally require a
/// live engine are reconstructed by calling the same private render methods the
/// window calls at runtime, so the pixels match what a real run paints.
/// </summary>
internal static class Screens
{
    public static IReadOnlyList<ScreenDefinition> All()
    {
        var definitions = new List<ScreenDefinition>
        {
            new()
            {
                Id = "hud-idle",
                Group = "HUD",
                Title = "HUD · first launch, empty composer",
                Build = () => Hud(NewHud(), hud => { }),
                Notes = "Window opens with placeholder answer, Ready status and the composer watermark.",
            },
            new()
            {
                Id = "hud-typed",
                Group = "HUD",
                Title = "HUD · question typed, watermark cleared",
                Build = () => Hud(NewHud(), hud =>
                {
                    hud.Composer.Text = "Summarize why the session list is empty after switching workspaces, and suggest a fix.";
                }),
            },
            new()
            {
                Id = "hud-image",
                Group = "HUD",
                Title = "HUD · image attached with preview",
                Build = () => Hud(NewHud(), AttachPreview),
                Notes = "Preview card, filename caption and removal affordance above the composer.",
            },
            new()
            {
                Id = "hud-streaming",
                Group = "HUD",
                Title = "HUD · turn streaming with activity and a queued follow-up",
                Build = () => Hud(NewHud(), hud =>
                {
                    BeginRunning(hud,
                        "Explain how the persistent Droid process handles a mid-turn interrupt.",
                        "When the engine reports an interrupt, AskDroid stops accepting text deltas for the current turn and",
                        "Thinking…", 4.2);
                    AddActivity(hud, "Thinking…", "Reading Services/EngineClient.cs", "Writing answer");
                    Reflect.Call(hud, "AppendThinking", "The interrupt is delivered as a JSON-RPC notification; the turn stays open.");
                    Reflect.Call(hud, "AppendToolOutput", "Read Services/EngineClient.cs (676 lines)");
                    Queue(hud, "Also mention how queued messages drain.", "And whether steering survives a reconnect.");
                }),
                Notes = "Status dot, elapsed timer, Cancel/Queue/Steer, context usage and the Pending tray.",
            },
            new()
            {
                Id = "hud-done",
                Group = "HUD",
                Title = "HUD · completed turn with Markdown answer",
                Build = () => Hud(NewHud(), hud =>
                {
                    FinishTurn(hud,
                        "Why does the persistence layer reuse the same .md file?",
                        DoneAnswer,
                        statusText: "Done in 6.4s · 812 in · 214 out · Saved");
                }),
                Notes = "RichText answer with headings, list, code block and table; Copy / Open file actions.",
            },
            new()
            {
                Id = "hud-transcript",
                Group = "HUD",
                Title = "HUD · multi-turn transcript with one expanded turn",
                Build = () => Hud(NewHud(), hud =>
                {
                    var state = State(hud);
                    state.Title = "Persistent Droid engine";

                    var first = state.BeginTurn("How does AskDroid keep the Droid process alive between turns?", Array.Empty<AttachedImage>());
                    first.Answer = "It holds one `PersistentDroidEngine` for the conversation and sends each turn over the same JSON-RPC session.";
                    first.DurationText = "4.1s";
                    first.Status = ConversationTurnStatus.Completed;
                    first.Thinking = "The engine process is started once, then reused until an idle timeout or a quit.";
                    first.Log.Add("Start droid exec --output-format stream-json");
                    first.Log.Add("initialize_session ok (session abc-123)");

                    var second = state.BeginTurn("What happens when the process dies?", Array.Empty<AttachedImage>());
                    second.Answer = "The next send attempts a restart and surfaces a recovery message if it cannot reconnect.";
                    second.DurationText = "3.7s";
                    second.Status = ConversationTurnStatus.Completed;

                    var current = state.BeginTurn("Does the archive survive a restart?", Array.Empty<AttachedImage>());
                    current.Answer = "Yes. Every completed turn rewrites one title-derived Markdown file atomically, so a restart only loses the in-flight turn.";
                    current.DurationText = "2.9s";
                    current.TokenSummary = "612 in · 96 out";
                    current.Status = ConversationTurnStatus.Completed;

                    Reflect.SetField(hud, "_currentTurn", current);
                    Reflect.SetField(hud, "_running", false);
                    Expand(hud, first.Id);
                    Reflect.Call(hud, "RenderTranscript");
                    Reflect.Call(hud, "SettleAnswerDocument", current.Answer);
                    hud.CurrentQuestionBorder.Visibility = Visibility.Collapsed;
                    hud.CopyButton.Visibility = Visibility.Visible;
                    hud.OpenFileButton.Visibility = Visibility.Visible;
                    hud.ContextTextBlock.Text = "ctx 31.8k / 200k";
                    Reflect.Call(hud, "SetStatus", "Done in 2.9s · 612 in · 96 out · Saved", true, false);
                }),
                Notes = "Collapsed history rows, chevrons, per-turn duration, expanded answer + Activity.",
            },
            new()
            {
                Id = "hud-failed",
                Group = "HUD",
                Title = "HUD · failed turn with retry",
                Build = () => Hud(NewHud("droid"), hud =>
                {
                    var state = State(hud);
                    state.Title = "Tray icon crash on reopen";

                    var earlier = state.BeginTurn("Reproduce the tray toggle crash.", Array.Empty<AttachedImage>());
                    earlier.Answer = "The HUD was closed with its handle released, then toggled from the tray.";
                    earlier.DurationText = "5.2s";
                    earlier.Status = ConversationTurnStatus.Completed;

                    var failed = state.BeginTurn("Now fix it and rerun the tests.", Array.Empty<AttachedImage>());
                    failed.Answer = "I will update the toggle guard so a closed window is recreated.";
                    failed.DurationText = "1.8s";
                    failed.Status = ConversationTurnStatus.Failed;
                    failed.Error = "Droid exited before the turn completed (exit code 1). Check that FACTORY_API_KEY is set and the CLI is signed in.";

                    Reflect.SetField(hud, "_currentTurn", failed);
                    Reflect.SetField(hud, "_running", false);
                    Reflect.Call(hud, "RenderTranscript");
                    Reflect.Call(hud, "SettleAnswerDocument", failed.Answer);
                    Reflect.Call(hud, "ShowCurrentTurnError", failed.Error);
                    Reflect.Call(hud, "SetStatus", "Droid exited before the turn completed (exit code 1).", false, true);
                    hud.CurrentQuestionTextBlock.Text = failed.Question;
                    hud.CurrentQuestionBorder.Visibility = Visibility.Visible;
                    hud.RetryButton.Visibility = Visibility.Visible;
                    hud.CopyButton.Visibility = Visibility.Visible;
                }),
                Notes = "Error banner inside the answer area, error status chip and Try again action.",
            },
            new()
            {
                Id = "hud-interrupted",
                Group = "HUD",
                Title = "HUD · interrupted turn kept in the transcript",
                Build = () => Hud(NewHud(), hud =>
                {
                    var state = State(hud);
                    state.Title = "Cancel a long answer";

                    var stopped = state.BeginTurn("Explain quicksort in detail", Array.Empty<AttachedImage>());
                    stopped.Answer = "Quicksort partitions the array around a pivot, then sorts each side";
                    stopped.DurationText = "2.2s";
                    stopped.Status = ConversationTurnStatus.Interrupted;

                    var current = state.BeginTurn("Good enough, thanks.", Array.Empty<AttachedImage>());
                    current.Answer = "You're welcome. The session stays open, so the next question keeps the same context.";
                    current.DurationText = "1.1s";
                    current.Status = ConversationTurnStatus.Completed;

                    Reflect.SetField(hud, "_currentTurn", current);
                    Expand(hud, stopped.Id);
                    Reflect.Call(hud, "RenderTranscript");
                    Reflect.Call(hud, "SettleAnswerDocument", current.Answer);
                    hud.CurrentQuestionBorder.Visibility = Visibility.Collapsed;
                    hud.CopyButton.Visibility = Visibility.Visible;
                    Reflect.Call(hud, "SetStatus", "Interrupted · session kept open", true, false);
                }),
            },
            new()
            {
                Id = "hud-not-saved",
                Group = "HUD",
                Title = "HUD · answer completed but archive failed",
                Build = () => Hud(NewHud(), hud =>
                {
                    FinishTurn(hud,
                        "Draft a release note for 0.3.0.",
                        "## AskDroid 0.3.0\n\n- Resumable sessions\n- Queued and steered turns\n- Screen-capture shield\n- Light and dark themes",
                        statusText: "Done · could not save: Access to the path 'C:\\Users\\dev\\answers' is denied.");
                    hud.OpenFileButton.Visibility = Visibility.Collapsed;
                    SetErrorStatus(hud, "Done · could not save: Access to the path 'C:\\Users\\dev\\answers' is denied.");
                }),
                Notes = "Failure of the archive path promotes the status line to an error chip.",
            },
            new()
            {
                Id = "hud-long-answer",
                Group = "HUD",
                Title = "HUD · long answer scrolled to the newest text",
                Build = () => Hud(NewHud(), hud =>
                {
                    FinishTurn(hud, "Walk me through the streaming renderer.", LongAnswer, statusText: "Done in 22.7s · 3.1k in · 1.8k out · Saved");
                    return;
                }, afterLayout: hud =>
                {
                    hud.TranscriptScrollViewer.ScrollToEnd();
                    hud.UpdateLayout();
                }),
                Notes = "Answer area stops at 420 DIP and scrolls; status bar gains Copy, Open file and New.",
            },
            new()
            {
                Id = "hud-resumed-empty",
                Group = "HUD",
                Title = "HUD · resumed session with no replayable messages",
                Build = () => Hud(NewHud(), hud =>
                {
                    var state = State(hud);
                    state.Resume(new SessionSummary(
                        EngineKind.Pi,
                        Path.Combine(Path.GetTempPath(), "askdroid-session.jsonl"),
                        "Refactor the tray icon",
                        "First engine prompt",
                        DateTimeOffset.Now.AddHours(-3),
                        Path.GetTempPath(),
                        12),
                        Array.Empty<ConversationTurn>());
                    Reflect.Call(hud, "RenderTranscript");
                    Reflect.Call(hud, "SetStatus", "Ready · Ctrl+Enter to ask", true, false);
                }),
                Notes = "Empty-transcript copy that explains loaded engine context.",
            },
            new()
            {
                Id = "hud-session-break",
                Group = "HUD",
                Title = "HUD · session break separator after idle expiry",
                Build = () => Hud(NewHud(), hud =>
                {
                    var state = State(hud);
                    state.NeedsSessionBreak = true;

                    var before = state.BeginTurn("Old session question", Array.Empty<AttachedImage>());
                    before.Answer = "Answer from the expired session.";
                    before.DurationText = "3.3s";
                    before.Status = ConversationTurnStatus.Completed;

                    // The break row is inserted by BeginTurn when the session expired.
                    var current = state.BeginTurn("Start again from the top.", Array.Empty<AttachedImage>());
                    current.Answer = "Fresh session started. Previous context has been dropped.";
                    current.DurationText = "1.4s";
                    current.Status = ConversationTurnStatus.Completed;

                    Reflect.SetField(hud, "_currentTurn", current);
                    Reflect.Call(hud, "RenderTranscript");
                    Reflect.Call(hud, "SettleAnswerDocument", current.Answer);
                    hud.CurrentQuestionBorder.Visibility = Visibility.Collapsed;
                    hud.CopyButton.Visibility = Visibility.Visible;
                    Reflect.Call(hud, "SetStatus", "Done in 1.4s · Saved", true, false);
                }),
            },
            new()
            {
                Id = "hud-stress",
                Group = "HUD",
                Title = "HUD · long title, long error, three pending messages",
                Build = () => Hud(NewHud("droid"), hud =>
                {
                    BeginRunning(hud,
                        "Compare the two approaches for caching engine sessions across workspaces and explain which one keeps the transcript stable when the working directory changes mid-conversation.",
                        "The first approach keeps one persistent process per workspace, which means",
                        "Reading Services/SessionHistory.cs", 128.4);
                    var state = State(hud);
                    state.Title = "Compare engine session caching across workspace changes and transcript stability";
                    Reflect.Call(hud, "RenderTranscript");
                    Queue(hud,
                        "Also cover what happens when the workspace folder is deleted while a session is open, including the recovery path shown to the user.",
                        "Second queued message",
                        "Third queued message with a much longer body that should be trimmed at the panel edge instead of wrapping.");
                    SetErrorStatus(hud,
                        "Done in 128.4s · 212.4k in · 18.2k out · could not save: Access to the path 'C:\\Users\\dev\\AppData\\Roaming\\AskDroid\\answers\\droid-compare.md' is denied.");
                    hud.ContextTextBlock.Text = "ctx 182.4k / 200k";
                    hud.Composer.Text = "Follow-up text stays in the composer while the turn runs.";
                }),
                Notes = "Deliberate overflow test: ellipsis, trimming and the 420-DIP answer cap.",
            },
            new()
            {
                Id = "pill-running",
                Group = "Pill",
                Title = "Pill · live turn countdown",
                Build = () => Pill("Thinking… · 12.4s", PillTone.Running, running: true),
                Options = new CaptureOptions { Desktop = Color.FromRgb(0xE9, 0xED, 0xF2) },
            },
            new()
            {
                Id = "pill-done",
                Group = "Pill",
                Title = "Pill · settled run",
                Build = () => Pill("Done · 4.2s", PillTone.Done),
            },
            new()
            {
                Id = "pill-interrupted",
                Group = "Pill",
                Title = "Pill · interrupted run",
                Build = () => Pill("Interrupted · 3.1s", PillTone.Interrupted),
            },
            new()
            {
                Id = "pill-failed",
                Group = "Pill",
                Title = "Pill · failed run",
                Build = () => Pill("Failed · open for details", PillTone.Failed),
            },
            new()
            {
                Id = "settings-pi",
                Group = "Settings",
                Title = "Settings · Pi defaults",
                Build = () => Settings(s =>
                {
                    s.EngineBox.SelectedIndex = 0;
                    s.ReasoningBox.SelectedIndex = 0;
                }),
                // Width and MaxHeight are read from the window itself by the harness.
            },
            new()
            {
                Id = "settings-droid",
                Group = "Settings",
                Title = "Settings · Droid engine with autonomy",
                Build = () => Settings(s =>
                {
                    s.EngineBox.SelectedIndex = 1;
                    s.ReasoningBox.SelectedIndex = 4;
                    s.AutonomyBox.SelectedIndex = 4;
                    s.ModelBox.Text = "gpt-5.2";
                    s.DroidPathBox.Text = @"C:\Users\dev\AppData\Roaming\npm\droid.cmd";
                }),
                // Width and MaxHeight are read from the window itself by the harness.
            },
            new()
            {
                Id = "settings-hotkey-error",
                Group = "Settings",
                Title = "Settings · hotkey validation error",
                Build = () => Settings(s =>
                {
                    s.HotkeyBox.Text = "Ctrl+Alt+D";
                    Reflect.Call(s, "ShowHotkeyError", "Ctrl+Alt+D is already in use. Choose another combination.");
                }),
                // Width and MaxHeight are read from the window itself by the harness.
            },
            new()
            {
                Id = "settings-scrolled",
                Group = "Settings",
                Title = "Settings · Droid paths scrolled under the pinned footer",
                Build = () => Settings(s => s.EngineBox.SelectedIndex = 1, afterLayout: s =>
                {
                    var viewer = Capture.FindDescendant<ScrollViewer>(s.Content as DependencyObject ?? s);
                    viewer?.ScrollToEnd();
                    s.UpdateLayout();
                }),
                // Width and MaxHeight are read from the window itself by the harness.
                Notes = "Shows whether the pinned footer and the scroll region coexist cleanly.",
            },
            new()
            {
                Id = "history-loading",
                Group = "History",
                Title = "Session history · loading",
                Build = () => History(w => Reflect.Call(w, "ShowState", "Loading sessions…", "\uE895", false, false)),

            },
            new()
            {
                Id = "history-empty",
                Group = "History",
                Title = "Session history · no sessions in this workspace",
                Build = () => History(w => Reflect.Call(w, "ShowState",
                    "No saved Pi sessions in this workspace.", "\uE81C", false, true)),

            },
            new()
            {
                Id = "history-list",
                Group = "History",
                Title = "Session history · populated list with a selection",
                Build = () => History(w => PopulateHistory(w, selectFirst: true)),

            },
            new()
            {
                Id = "history-unavailable",
                Group = "History",
                Title = "Session history · unavailable workspaces",
                Build = () => History(w => PopulateHistory(w, selectFirst: false)),

                Notes = "Rows for missing workspaces are dimmed and cannot be continued.",
            },
            new()
            {
                Id = "history-error",
                Group = "History",
                Title = "Session history · discovery failed",
                Build = () => History(w => Reflect.Call(w, "ShowState",
                    "Sessions could not be loaded.\nAccess to the path 'C:\\Users\\dev\\.pi\\agent\\sessions' is denied.",
                    "\uEA39", true, false)),

            },
            new()
            {
                Id = "hud-short-screen",
                Group = "HUD",
                Title = "HUD · completed answer on a 464 DIP work area",
                Build = () => Hud(NewHud(), hud =>
                {
                    FinishTurn(hud,
                        "Why does the persistence layer reuse the same .md file?",
                        DoneAnswer,
                        statusText: "Done in 6.4s · 812 in · 214 out · Saved");
                    hud.MaxHeight = 464;
                }),
                IncludeDark = false,
                Notes = "Height cap: the answer region shrinks so status and actions stay reachable.",
            },
            new()
            {
                Id = "hud-done-150pct",
                Group = "HUD",
                Title = "HUD · completed turn at 150% display scale",
                Build = () => Hud(NewHud(), hud =>
                {
                    FinishTurn(hud,
                        "Why does the persistence layer reuse the same .md file?",
                        DoneAnswer,
                        statusText: "Done in 6.4s · 812 in · 214 out · Saved");
                }),
                Options = new CaptureOptions { Scale = 1.5 },
                IncludeDark = false,
                Notes = "Raster crispness check; WPF layout is DPI-independent, so geometry is identical.",
            },
        };

        return definitions;
    }

    // ── HUD helpers ─────────────────────────────────────────────────────

    private static HudWindow NewHud(string engine = "pi")
    {
        var hud = new HudWindow();
        var settings = Reflect.Field<AppSettings>(hud, "_settings");
        settings.Engine = engine;
        settings.Autonomy = "high";
        Reflect.Call(hud, "UpdateEngineLabel");
        return hud;
    }

    private static ScreenInstance Hud(HudWindow hud, Action<HudWindow> configure, Action<HudWindow>? afterLayout = null)
    {
        configure(hud);
        return new ScreenInstance(hud, (FrameworkElement)hud.Content, afterLayout is null ? null : () => afterLayout(hud));
    }

    private static ConversationState State(HudWindow hud) => Reflect.Field<ConversationState>(hud, "_conversation");

    private static void Expand(HudWindow hud, Guid turnId) =>
        Reflect.Field<HashSet<Guid>>(hud, "_expandedTurns").Add(turnId);

    private static void BeginRunning(HudWindow hud, string prompt, string partialAnswer, string activity, double seconds)
    {
        var state = State(hud);
        var turn = state.BeginTurn(prompt, Array.Empty<AttachedImage>());
        Reflect.SetField(hud, "_currentTurn", turn);
        Reflect.SetField(hud, "_running", true);
        Reflect.SetField(hud, "_activityLabel", activity);
        Reflect.SetField(hud, "_lastTokenSummary", null);

        hud.CurrentQuestionTextBlock.Text = prompt;
        hud.CurrentQuestionBorder.Visibility = Visibility.Visible;
        hud.Composer.Text = string.Empty;
        hud.GearButton.IsEnabled = false;
        hud.RetryButton.Visibility = Visibility.Collapsed;
        hud.CopyButton.Visibility = Visibility.Collapsed;
        hud.OpenFileButton.Visibility = Visibility.Collapsed;
        hud.TurnErrorBorder.Visibility = Visibility.Collapsed;
        hud.CancelButton.Visibility = Visibility.Visible;
        hud.CancelButton.IsEnabled = true;
        hud.AskButton.Content = "Queue";
        hud.AskButton.IsEnabled = true;
        hud.SteerButton.Visibility = Visibility.Visible;
        hud.NewButton.IsEnabled = false;
        hud.HistoryButton.IsEnabled = false;
        hud.StatusDot.Visibility = Visibility.Visible;

        Reflect.Call(hud, "RenderTranscript");
        Reflect.Call(hud, "BeginStreamingDocument");
        Reflect.Call(hud, "AppendAnswerText", partialAnswer, false);
        Reflect.Call(hud, "SetStatus", $"{activity} · {seconds:F1}s", true, false);
        hud.ContextTextBlock.Text = "ctx 12.4k / 200k";
    }

    private static void AddActivity(HudWindow hud, params string[] labels)
    {
        foreach (var label in labels)
            Reflect.Call(hud, "AddActivity", label);
    }

    private static void Queue(HudWindow hud, params string[] messages)
    {
        var state = State(hud);
        foreach (var message in messages)
            state.AddPending(message, Array.Empty<AttachedImage>(), PendingDelivery.Queued);
        state.AddPending("Steering note injected into the live turn", Array.Empty<AttachedImage>(), PendingDelivery.Steering);
        Reflect.Call(hud, "RenderPending");
    }

    private static void FinishTurn(HudWindow hud, string prompt, string answer, string statusText)
    {
        var state = State(hud);
        var turn = state.BeginTurn(prompt, Array.Empty<AttachedImage>());
        turn.Answer = answer;
        turn.DurationText = "6.4s";
        turn.TokenSummary = "812 in · 214 out";
        turn.Status = ConversationTurnStatus.Completed;
        state.Title = ConversationState.DerivedTitle(prompt);

        Reflect.SetField(hud, "_currentTurn", turn);
        Reflect.SetField(hud, "_running", false);
        Reflect.SetField(hud, "_activityLabel", "Done");

        hud.CurrentQuestionTextBlock.Text = prompt;
        hud.CurrentQuestionBorder.Visibility = Visibility.Visible;
        Reflect.Call(hud, "RenderTranscript");
        Reflect.Call(hud, "SettleAnswerDocument", answer);
        Reflect.Call(hud, "SetStatus", statusText, true, false);
        hud.CopyButton.Visibility = Visibility.Visible;
        hud.OpenFileButton.Visibility = Visibility.Visible;
        hud.CancelButton.Visibility = Visibility.Collapsed;
        hud.AskButton.Content = "Ask";
        hud.NewButton.IsEnabled = true;
        hud.HistoryButton.IsEnabled = true;
    }

    private static void SetErrorStatus(HudWindow hud, string message) =>
        Reflect.Call(hud, "SetStatus", message, false, true);

    private static void AttachPreview(HudWindow hud)
    {
        var bitmap = FakeScreenshot(880, 510);
        var image = AttachedImage.FromBitmapSource(bitmap);
        if (image is null)
            return;

        Reflect.SetField(hud, "_attachedImage", image);
        Reflect.Call(hud, "SetImagePreview", bitmap);
        hud.PreviewInfoTextBlock.Text = "dialog-screenshot.png";
        hud.Composer.Text = "What is wrong with this dialog's spacing?";
        Reflect.Call(hud, "SetStatus", "Ready · Ctrl+Enter to ask", true, false);
    }

    private static ScreenInstance Pill(string text, PillTone tone, bool running = false)
    {
        var pill = new PillWindow();
        if (running)
        {
            pill.SetRunning(text);
            // The pulse is an opacity animation; freeze it at full strength.
            pill.Pill.BeginAnimation(UIElement.OpacityProperty, null);
            pill.Pill.Opacity = 1;
        }
        else
        {
            pill.SetSettled(text, autoHide: false, tone: tone);
        }

        return new ScreenInstance(pill, (FrameworkElement)pill.Content);
    }

    private static ScreenInstance Settings(Action<SettingsWindow> configure, Action<SettingsWindow>? afterLayout = null)
    {
        var window = new SettingsWindow();
        window.HotkeyBox.Text = "Ctrl+Alt+D";
        // The window loads the host's %APPDATA%\AskDroid\settings.json, so every
        // control the captures depend on is reset to its default first.
        window.EngineBox.SelectedIndex = 0;
        window.ReasoningBox.SelectedIndex = 0;
        window.AutonomyBox.SelectedIndex = 0;
        window.ModelBox.Text = string.Empty;
        window.PiPathBox.Text = string.Empty;
        window.DroidPathBox.Text = string.Empty;
        window.WorkingDirBox.Text = string.Empty;
        window.ArchiveBox.Text = string.Empty;
        window.ShieldBox.IsChecked = true;
        window.TopmostBox.IsChecked = true;
        window.LaunchAtLoginBox.IsChecked = false;
        configure(window);

        return new ScreenInstance(window, (FrameworkElement)window.Content,
            afterLayout is null ? null : () => afterLayout(window));
    }

    private static ScreenInstance History(Action<SessionHistoryWindow> configure)
    {
        var window = new SessionHistoryWindow(
            EngineKind.Pi,
            WorkspacePath,
            (_, _) => Task.FromResult<IReadOnlyList<SessionSummary>>(Array.Empty<SessionSummary>()));
        configure(window);
        return new ScreenInstance(window, (FrameworkElement)window.Content);
    }

    private static string WorkspacePath { get; } = CreateWorkspace();

    private static string CreateWorkspace()
    {
        var path = Path.Combine(Path.GetTempPath(), "askdroid-screens-workspace");
        Directory.CreateDirectory(path);
        for (var index = 0; index < 8; index++)
            File.WriteAllText(Path.Combine(path, $"session-{index}.jsonl"), "{}");
        return path;
    }

    private static void PopulateHistory(SessionHistoryWindow window, bool selectFirst)
    {
        var workspace = WorkspacePath;
        var missing = Path.Combine(Path.GetTempPath(), "askdroid-missing-workspace");
        var summaries = new List<SessionSummary>
        {
            Session(workspace, "Explain the request-correlation bug", "Why do the two streamed answers interleave?", 24, DateTimeOffset.Now.AddMinutes(-12)),
            Session(workspace, "Persistent Droid engine crash", "The process dies after three turns.", 9, DateTimeOffset.Now.AddHours(-2)),
            Session(missing, "Old workspace refactor", "Split EngineClient into smaller pieces", 41, DateTimeOffset.Now.AddDays(-1)),
            Session(workspace, "Add light theme", "Warm panel colour with a blue accent", 17, DateTimeOffset.Now.AddDays(-1).AddHours(-4)),
            Session(missing, "Deleted scratch folder", "Prototype the tray menu", 5, DateTimeOffset.Now.AddDays(-3)),
            Session(workspace, "Streaming renderer tuning", "Coalesce deltas to 30fps", 33, DateTimeOffset.Now.AddDays(-6)),
            Session(workspace, "Archive naming", "One Markdown file per conversation", 12, DateTimeOffset.Now.AddDays(-9)),
            Session(workspace, "Screen shield", "Exclude the HUD from captures while running", 21, DateTimeOffset.Now.AddDays(-14)),
        };

        window.SessionsList.ItemsSource = summaries
            .Select(summary => new SessionHistoryWindow.SessionListItem(summary, workspace))
            .ToArray();

        var list = window.SessionsList;
        list.ItemsSource = list.ItemsSource;
        window.StatePanel.Visibility = Visibility.Collapsed;
        if (selectFirst)
            list.SelectedIndex = 0;
        else
            list.SelectedItem = null;

        Reflect.Call(window, "UpdateSelection");
        window.UpdateLayout();

        SessionSummary Session(string directory, string title, string firstPrompt, int messages, DateTimeOffset activity) =>
            new(EngineKind.Pi,
                Path.Combine(directory, "session-0.jsonl"),
                title,
                firstPrompt,
                activity,
                directory,
                messages);
    }

    private static BitmapSource FakeScreenshot(int width, int height)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(
                new LinearGradientBrush(
                    Color.FromRgb(0x2B, 0x32, 0x3C),
                    Color.FromRgb(0x14, 0x18, 0x1E),
                    90),
                null,
                new Rect(0, 0, width, height));

            context.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA)),
                null,
                new Rect(60, 60, width - 120, height - 120),
                14, 14);

            var accent = new SolidColorBrush(Color.FromRgb(0x3A, 0x66, 0xD9));
            context.DrawRectangle(accent, null, new Rect(92, 96, 120, 14));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC4, 0xCB, 0xD6)), null, new Rect(92, 128, 300, 8));

            for (var row = 0; row < 6; row++)
            {
                context.DrawRectangle(
                    row == 2 ? accent : new SolidColorBrush(Color.FromRgb(0xDA, 0xDF, 0xE7)),
                    null,
                    new Rect(92, 168 + row * 34, width - 240 - row * 26, 10));
            }

            context.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
                null,
                new Rect(width - 210, height - 118, 96, 34),
                8, 8);

            var text = new FormattedText(
                "Settings", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 26,
                new SolidColorBrush(Color.FromRgb(0x1B, 0x26, 0x35)),
                1.0);
            context.DrawText(text, new Point(92, 74));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private const string DoneAnswer = """
        ## Why one file per conversation

        Every completed turn rewrites the same title-derived Markdown file, so the archive stays a
        single readable document instead of a pile of fragments.

        - **Atomic replacement** — the new body is written to a temp file and swapped in.
        - **Stable image names** — attachments are numbered across the conversation (`-2.png`).
        - **Engine metadata** — engine, model and duration are recorded in front matter.

        ```csharp
        var archived = AnswerArchive.WriteConversation(
            settings.ArchiveFolder, startedAt, turns, state.Model, engine, title);
        ```

        | Surface | Behaviour |
        | --- | --- |
        | HUD | Rewritten after every turn |
        | Clipboard | Full answer only |
        | Activity | Thinking and tool output |
        """;

    private static readonly string LongAnswer = string.Join("\n\n", Enumerable.Range(1, 26).Select(index =>
        $"### Step {index}\n\nThe streaming renderer appends text into a single `Paragraph` so the answer grows " +
        "mid-word instead of arriving line by line. Each flush drains the pending delta buffer and scrolls only " +
        "when the reader was already at the bottom, which keeps long answers stable while you read."));
}

internal static class Reflect
{
    private const BindingFlags Flags =
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    public static T Field<T>(object target, string name) =>
        (T)(target.GetType().GetField(name, Flags)!.GetValue(target)!);

    public static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, Flags)!.SetValue(target, value);

    public static object? Call(object target, string name, params object?[] arguments)
    {
        var method = target.GetType()
            .GetMethods(Flags)
            .First(candidate => candidate.Name == name && candidate.GetParameters().Length == arguments.Length);
        return method.Invoke(target, arguments);
    }
}
