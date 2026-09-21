using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using AskDroid.Services;

namespace AskDroid.Views;

public partial class HudWindow : Window
{
    private const int PreviewMaxDimension = 1200;

    private static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    private readonly AppSettings _settings;

    private IEngineClient? _engine;
    private readonly ConversationState _conversation = new();
    private readonly HashSet<Guid> _expandedTurns = new();
    private ConversationTurn? _currentTurn;
    private bool _running;
    private string _currentPrompt = string.Empty;
    private AttachedImage? _attachedImage;
    private readonly LatestOperationGate _attachmentGate = new();
    private bool _attachmentLoading;
    private string _activityLabel = "Ready";

    // One builder backs the whole streamed answer so deltas never allocate a
    // Run each or require scanning the inline collection to copy.
    private readonly StringBuilder _answerBuilder = new();
    private readonly TextDeltaBuffer _pendingDeltas = new();
    private readonly TextDeltaBuffer _pendingThinking = new();
    private readonly TextDeltaBuffer _pendingToolOutput = new();
    private readonly List<string> _activityHistory = new();
    private string? _lastTokenSummary;

    private PillWindow? _pill;
    private Storyboard? _pulse;
    private DispatcherTimer? _elapsedTimer;
    private DispatcherTimer? _streamTimer;
    private DispatcherTimer? _idleSessionTimer;
    private readonly Stopwatch _stopwatch = new();

    /// <summary>Raised after the settings dialog closes so the app can re-register the hotkey.</summary>
    public event EventHandler? SettingsRequested;

    public HudWindow()
    {
        InitializeComponent();

        _settings = AppSettingsService.Load();
        Topmost = _settings.Topmost;

        // Anchor top-center of the primary work area, like the macOS notch HUD.
        Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
        Top = SystemParameters.WorkArea.Top;

        AllowDrop = true;
        Drop += OnWindowDrop;
        KeyDown += OnWindowKeyDown;
        MouseLeftButtonDown += OnWindowMouseDown;

        Composer.PreviewKeyDown += OnComposerKeyDown;
        Composer.Drop += OnComposerDrop;
        RemoveImageButton.Click += (_, _) => ClearImagePreview();
        AttachButton.Click += OnAttachButtonClick;
        GearButton.Click += (_, _) => OpenSettings();
        AskButton.Click += OnAskButtonClick;
        QueueButton.Click += (_, _) => DeliverWhileRunning(PendingDelivery.Queued);
        RetryButton.Click += (_, _) => RetryFailedTurn();
        NewButton.Click += async (_, _) => await StartNewConversationAsync();
        CancelButton.Click += (_, _) => CancelRun();
        CopyButton.Click += OnCopyClick;
        OpenFileButton.Click += OnOpenFileClick;

        Loaded += OnLoaded;
        Activated += OnHudActivated;
        Composer.TextChanged += (_, _) => TouchPresence();

        AnswerTextBlock.Document = MarkdownRenderer.Render(
            "The answer streams here while the selected engine works.",
            (Brush)FindResource("DimBrush"));
        EngineTextBlock.Text = _settings.SelectedEngine.DisplayName();
        SetStatus("Ready · Ctrl+Enter to ask", dim: true);
        TouchPresence();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return; // respect reduced-motion

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
        var slide = new DoubleAnimation(-24, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        RootBorder.BeginAnimation(OpacityProperty, fade);

        if (RootBorder.RenderTransform is TranslateTransform transform)
            transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void OnHudActivated(object? sender, EventArgs e)
    {
        // This runs inside the native WM_ACTIVATE callback; a stray exception
        // here would kill the app, so never let focus work take it down.
        try
        {
            TouchPresence();
            Composer.Focus();
        }
        catch
        {
            // Focus is best-effort; the HUD stays usable regardless.
        }
    }

    // ── Image attach (Ctrl+V or drag-drop) ───────────────────────────────

    private async void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Clipboard.ContainsImage())
        {
            // Read the clipboard on the UI thread (STA-only), then encode the PNG
            // off-thread so a large paste can't freeze the HUD.
            var bitmap = Clipboard.GetImage();
            if (bitmap is not null)
                bitmap.Freeze();

            e.Handled = true;
            SetStatus("Attaching image…", dim: true);
            var version = _attachmentGate.Next();
            _attachmentLoading = true;
            AskButton.IsEnabled = false;

            var attached = bitmap is null
                ? null
                : await Task.Run(() => AttachedImage.FromBitmapSource(bitmap));

            if (!_attachmentGate.IsCurrent(version))
                return;

            if (attached is not null)
            {
                _attachedImage = attached;
                SetImagePreview(bitmap);
                PreviewInfoTextBlock.Text = "Clipboard image";
                SetStatus("Ready · Ctrl+Enter to ask", dim: true);
            }
            else
            {
                SetStatus("That image is unsupported or exceeds the 12 MB / 24 MP limit", dim: false);
            }
            FinishAttachment(version);

            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            OnAskButtonClick(this, new RoutedEventArgs());
        }
    }

    private async void OnComposerDrop(object? sender, DragEventArgs e)
    {
        if (TryGetFirstImagePath(e) is not { } path)
            return;

        e.Handled = true;
        await AttachFileAsync(path);
    }

    private void OnAttachButtonClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Attach an image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|All files|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
            _ = AttachFileAsync(dialog.FileName);
    }

    private async Task AttachFileAsync(string path)
    {
        SetStatus("Attaching image…", dim: true);
        var version = _attachmentGate.Next();
        _attachmentLoading = true;
        AskButton.IsEnabled = false;

        var result = await AttachedImage.FromFileAsync(path);
        if (!_attachmentGate.IsCurrent(version))
            return;

        if (result.Success && result.Image is { } attached)
        {
            // Load the preview off-thread too; BitmapImage creation from a frozen
            // stream is background-safe once we set OnLoad + Freeze.
            var preview = await Task.Run(() =>
                LoadPreview(path, attached.PixelWidth, attached.PixelHeight));
            if (!_attachmentGate.IsCurrent(version))
                return;

            if (preview is null)
            {
                SetStatus("Could not decode that image", dim: false);
                FinishAttachment(version);
                return;
            }

            _attachedImage = attached;
            SetImagePreview(preview);
            PreviewInfoTextBlock.Text =
                $"{attached.Filename} · {attached.PixelWidth}×{attached.PixelHeight}";
            SetStatus("Ready · Ctrl+Enter to ask", dim: true);
            FinishAttachment(version);
            return;
        }

        SetStatus(result.Failure switch
        {
            AttachedImage.LoadFailure.TooLarge => "That image exceeds the 12 MB / 24 MP limit",
            AttachedImage.LoadFailure.Unsupported => "That file is not a supported image",
            _ => "Could not read that image",
        }, dim: false);
        FinishAttachment(version);
    }

    private void OnWindowDrop(object? sender, DragEventArgs e) => OnComposerDrop(sender, e);

    /// <summary>Loads a frozen preview bitmap off the UI thread.</summary>
    private static BitmapImage? LoadPreview(string path, int pixelWidth, int pixelHeight)
    {
        try
        {
            var preview = new BitmapImage();
            preview.BeginInit();
            preview.UriSource = new Uri(path, UriKind.Absolute);
            preview.CacheOption = BitmapCacheOption.OnLoad;
            if (pixelWidth >= pixelHeight && pixelWidth > PreviewMaxDimension)
                preview.DecodePixelWidth = PreviewMaxDimension;
            else if (pixelHeight > PreviewMaxDimension)
                preview.DecodePixelHeight = PreviewMaxDimension;
            preview.EndInit();
            preview.Freeze();
            return preview;
        }
        catch
        {
            // The attach itself may still have succeeded; a missing preview is cosmetic.
            return null;
        }
    }

    private void SetImagePreview(BitmapSource? source)
    {
        if (source is null)
            return;

        source.Freeze();
        PreviewImage.Source = source;
        PreviewBorder.Visibility = Visibility.Visible;
    }

    private void ClearImagePreview()
    {
        _attachmentGate.Next();
        _attachmentLoading = false;
        _attachedImage = null;
        PreviewImage.Source = null;
        PreviewBorder.Visibility = Visibility.Collapsed;
        AskButton.IsEnabled = true;
    }

    private void FinishAttachment(int version)
    {
        if (!_attachmentGate.IsCurrent(version))
            return;

        _attachmentLoading = false;
        AskButton.IsEnabled = true;
    }

    private static string? TryGetFirstImagePath(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return null;

        return (e.Data.GetData(DataFormats.FileDrop) as string[])
            ?.FirstOrDefault(p => ImageExtensions.Contains(
                Path.GetExtension(p), StringComparer.OrdinalIgnoreCase));
    }

    // ── Esc: collapse to pill mid-run, hide when idle ───────────────────

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        if (_running)
            CollapseToPill();
        else
            Hide();
    }

    // ── Drag the frameless window by its background ─────────────────────

    private void OnWindowMouseDown(object? sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBox or Button)
            return;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    // ── Ask ─────────────────────────────────────────────────────────────

    private void OnAskButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_attachmentLoading)
        {
            SetStatus("Still attaching image…", dim: true);
            return;
        }

        _currentPrompt = Composer.Text.Trim();
        if (_currentPrompt.Length == 0 && _attachedImage is null)
        {
            NudgeComposer();
            return;
        }

        if (_running)
        {
            DeliverWhileRunning(_engine?.SteersOnWire == true
                ? PendingDelivery.Steering
                : PendingDelivery.Queued);
            return;
        }

        StartRequest(
            PromptOrImageFallback(_currentPrompt, _attachedImage),
            _attachedImage is null ? Array.Empty<AttachedImage>() : new[] { _attachedImage });
    }

    private void NudgeComposer()
    {
        if (!SystemParameters.ClientAreaAnimation)
            return; // respect reduced-motion

        var nudge = new DoubleAnimation
        {
            From = 1.0,
            To = 0.55,
            Duration = TimeSpan.FromMilliseconds(120),
            AutoReverse = true,
        };
        Composer.BeginAnimation(OpacityProperty, nudge);
    }

    private void StartRequest(string prompt, IReadOnlyList<AttachedImage> images)
    {
        _attachmentGate.Next();
        _attachmentLoading = false;
        _running = true;
        _lastTokenSummary = null;
        _activityLabel = $"Starting {_settings.SelectedEngine.DisplayName()}…";
        _answerBuilder.Clear();
        _pendingDeltas.Clear();
        _pendingThinking.Clear();
        _pendingToolOutput.Clear();
        _activityHistory.Clear();
        ActivityTextBlock.Text = string.Empty;
        ThinkingTextBlock.Text = string.Empty;
        ToolOutputTextBlock.Text = string.Empty;
        ActivityExpander.Visibility = Visibility.Collapsed;

        GearButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Collapsed;
        _currentTurn = _conversation.BeginTurn(prompt, images);
        _currentPrompt = prompt;
        CurrentQuestionTextBlock.Text = prompt;
        CurrentQuestionBorder.Visibility = Visibility.Visible;
        Composer.Text = string.Empty;
        ClearImagePreview();
        RenderTranscript();
        AnswerTextBlock.Document = MarkdownRenderer.Render(string.Empty, null);
        CopyButton.Visibility = Visibility.Collapsed;
        OpenFileButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        AskButton.Content = _settings.SelectedEngine == EngineKind.Pi ? "Steer" : "Queue";
        QueueButton.Visibility = _settings.SelectedEngine == EngineKind.Pi
            ? Visibility.Visible
            : Visibility.Collapsed;

        StartPulse();
        StartElapsedTimer();
        StartStreamTimer();

        EnsureEngine();
        _ = RunTurnAsync(_currentTurn, new EngineRequest(prompt, images, _settings));
        ReconcileScreenShield();
        TouchPresence();
    }

    private async Task RunTurnAsync(ConversationTurn turn, EngineRequest request)
    {
        try
        {
            var result = await _engine!.SendAsync(request, turn.Id).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => FinalizeRun(turn, result));
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => OnEngineFailed(turn, ex.Message));
        }
    }

    private void EnsureEngine()
    {
        if (_engine?.Kind == _settings.SelectedEngine)
            return;
        if (_engine is not null)
            _ = _engine.CloseAsync();
        _engine = _settings.SelectedEngine == EngineKind.Pi
            ? new PiEngine()
            : new PersistentDroidEngine();
        _engine.Signal += HandleEngineSignal;
    }

    private void FinalizeRun(ConversationTurn turn, EngineResult result)
    {
        if (!ReferenceEquals(_currentTurn, turn) || turn.Status != ConversationTurnStatus.Running)
            return;
        StopStreamTimer();
        FlushPendingDeltas();
        RemoveScreenShield();
        StopPulse();
        StopElapsedTimer();
        CancelButton.Visibility = Visibility.Collapsed;

        turn.Answer = result.Text;
        turn.DurationText = AnswerArchive.FormatDuration(result.DurationSeconds);
        turn.TokenSummary = result.TokenUsage?.Summary;
        var hasAnswer = !string.IsNullOrWhiteSpace(result.Text);
        if (result.Model is { Length: > 0 } model)
            _conversation.Model = model;

        if (result.Status == EngineTurnStatus.Completed && hasAnswer)
        {
            turn.Status = ConversationTurnStatus.Completed;
            EnsureConversationTitle();
            ArchiveConversation();
        }
        else if (result.Status == EngineTurnStatus.Interrupted)
        {
            turn.Status = ConversationTurnStatus.Interrupted;
        }
        else
        {
            turn.Status = ConversationTurnStatus.Failed;
            turn.Error = result.Error ?? (hasAnswer ? "The turn failed." : "The turn ended without an answer.");
            RestoreTurnImage(turn);
        }

        CopyButton.Visibility = hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        OpenFileButton.Visibility = turn.ArchivePath is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        RetryButton.Visibility = turn.Status == ConversationTurnStatus.Failed
            ? Visibility.Visible
            : Visibility.Collapsed;

        var usage = result.TokenUsage?.Summary is { } summary ? $" · {summary}" : "";
        if (turn.Status == ConversationTurnStatus.Interrupted)
        {
            SetStatus("Interrupted · session kept open", dim: true);
        }
        else if (turn.Status == ConversationTurnStatus.Failed)
        {
            SetStatus(turn.Error ?? "Turn failed", dim: false);
        }
        else if (turn.ArchivePath is null)
        {
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · Not saved", dim: false);
        }
        else
        {
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · Saved", dim: true);
        }
        ActivityExpander.IsExpanded = false;

        if (_pill is { IsVisible: true })
            _pill.SetText($"Done · {result.DurationSeconds:F1}s");

        EndRunAndDrainQueue();
    }

    private void OnEngineFailed(ConversationTurn turn, string message)
    {
        StopStreamTimer();
        FlushPendingDeltas();
        RemoveScreenShield();
        StopPulse();
        StopElapsedTimer();
        CancelButton.Visibility = Visibility.Collapsed;
        turn.Status = ConversationTurnStatus.Failed;
        turn.Error = message;
        RestoreTurnImage(turn);
        SetStatus(message, dim: false);

        if (_pill is { IsVisible: true })
            _pill.SetText(message);

        ActivityExpander.IsExpanded = false;
        RetryButton.Visibility = Visibility.Visible;
        EndRunAndDrainQueue();
    }

    private string AnswerText() => _answerBuilder.ToString();

    private void EndRunAndDrainQueue()
    {
        _running = false;
        AskButton.IsEnabled = true;
        AskButton.Content = "Ask";
        QueueButton.Visibility = Visibility.Collapsed;
        GearButton.IsEnabled = true;
        CancelButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Collapsed;
        Composer.Focus();
        RenderTranscript();
        TouchPresence();

        var next = _conversation.TakeNextQueued();
        RenderPending();
        if (next is not null)
            Dispatcher.BeginInvoke(() => StartRequest(next.Text, next.Images));
    }

    private void StartStreamTimer()
    {
        _streamTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _streamTimer.Tick += (_, _) => FlushPendingDeltas();
        _streamTimer.Start();
    }

    private void StopStreamTimer()
    {
        _streamTimer?.Stop();
        _streamTimer = null;
    }

    private void FlushPendingDeltas()
    {
        var text = _pendingDeltas.Drain();
        if (text.Length > 0)
            AppendAnswerText(text, dim: false);

        var thinking = _pendingThinking.Drain();
        if (thinking.Length > 0)
            AppendThinking(thinking);

        var toolOutput = _pendingToolOutput.Drain();
        if (toolOutput.Length > 0)
            AppendToolOutput(toolOutput);
    }

    private void AddActivity(string label)
    {
        if (_activityHistory.Count == 0 || _activityHistory[^1] != label)
            _activityHistory.Add(label);
        while (_activityHistory.Count > 20)
            _activityHistory.RemoveAt(0);

        ActivityTextBlock.Text = string.Join(Environment.NewLine,
            _activityHistory.Select(item => $"• {item}"));
        ActivityExpander.Visibility = Visibility.Visible;
    }

    private void AppendThinking(string text)
    {
        ThinkingTextBlock.Text = LimitPanelText(ThinkingTextBlock.Text + text);
        ActivityExpander.Visibility = Visibility.Visible;
    }

    private void AppendToolOutput(string text)
    {
        ToolOutputTextBlock.Text = LimitPanelText(ToolOutputTextBlock.Text + text);
        ActivityExpander.Visibility = Visibility.Visible;
    }

    private static string LimitPanelText(string text) =>
        text.Length <= 6000 ? text : text[^6000..];

    private async void CancelRun()
    {
        if (!_running)
            return;

        _activityLabel = "Interrupting…";
        CancelButton.IsEnabled = false;
        var turn = _currentTurn;
        try
        {
            if (_engine is not null)
                await _engine.InterruptAsync();
        }
        catch (Exception ex)
        {
            if (turn is not null && ReferenceEquals(_currentTurn, turn) &&
                turn.Status == ConversationTurnStatus.Running)
                OnEngineFailed(turn, ex.Message);
        }
    }

    /// <summary>
    /// Tears down the engine so a quit mid-run kills its child process tree.
    /// Called by <see cref="App.OnExit"/> because ShutdownMode=OnExplicitShutdown
    /// doesn't give the window a chance to dispose otherwise.
    /// </summary>
    internal void Shutdown()
    {
        try { RemoveScreenShield(); } catch (InvalidOperationException) { }
        _idleSessionTimer?.Stop();
        try { _engine?.CloseAsync().GetAwaiter().GetResult(); } catch { }
        _engine = null;
        _pill?.Close();
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var answer = _currentTurn?.Answer ?? AnswerText();
        if (answer.Length > 0)
            Clipboard.SetText(answer);
    }

    private void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var path = _currentTurn?.ArchivePath ?? AnswerArchive.LastSavedFile;
        if (path is not null && File.Exists(path))
            _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    // ── Pill mode ────────────────────────────────────────────────────────

    private void CollapseToPill()
    {
        // The pill represents an active run, so it inherits the capture shield.
        Hide();

        var pill = EnsurePill();
        // EnsurePill creates the native handle, so apply affinity before the
        // window becomes visible. Disabled shielding explicitly removes it.
        ShieldPill(ScreenShield.ShouldApply(_running, _settings.Shield));
        pill.Show();
        ReconcileScreenShield();
        // SizeToContent computes size during Show, so position afterwards.
        pill.Left = SystemParameters.WorkArea.Left +
                    (SystemParameters.WorkArea.Width - pill.ActualWidth) / 2;
        pill.Top = SystemParameters.WorkArea.Top + 8;
        pill.Activate();
    }

    private PillWindow EnsurePill()
    {
        if (_pill is null)
        {
            _pill = new PillWindow { Owner = this };
            _pill.ReopenRequested += OnPillReopenRequested;
            _pill.Deactivated += (_, _) => _pill?.Hide();
        }

        return _pill;
    }

    private void OnPillReopenRequested(object? sender, EventArgs e)
    {
        _pill?.Hide();
        // Reopening mid-run restores the HUD's shield; the pill is now hidden.
        Show();
        Activate();
        ReconcileScreenShield();
    }

    // ── Settings window ─────────────────────────────────────────────────

    private void OpenSettings()
    {
        var settings = new SettingsWindow { Owner = this };
        settings.ShowDialog();

        ReloadSettings();
        ReconcileScreenShield();
        SetStatus("Ready", dim: true);
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void ReloadSettings()
    {
        var loaded = AppSettingsService.Load();
        var engineChanged = loaded.SelectedEngine != _settings.SelectedEngine;

        _settings.Engine = loaded.Engine;
        _settings.PiPath = loaded.PiPath;
        _settings.DroidPath = loaded.DroidPath;
        _settings.Model = loaded.Model;
        _settings.Reasoning = loaded.Reasoning;
        _settings.Autonomy = loaded.Autonomy;
        _settings.WorkingDirectory = loaded.WorkingDirectory;
        _settings.ArchiveFolder = loaded.ArchiveFolder;
        _settings.Shield = loaded.Shield;
        _settings.Topmost = loaded.Topmost;

        Topmost = _settings.Topmost;
        EngineTextBlock.Text = _settings.SelectedEngine.DisplayName();
        if (engineChanged)
        {
            var previous = _engine;
            _engine = null;
            if (previous is not null)
                _ = previous.CloseAsync();
            ClearConversationUi();
        }
    }

    // ── Screen capture shield ────────────────────────────────────────────
    //
    // The shield hides a window from screen captures while a run is streaming.
    // It is applied to the HUD when a run starts, carried over to the pill when
    // the user collapses mid-run, and removed when the run ends or fails — so a
    // finished HUD/pill can be screenshotted again.

    private void ApplyScreenShield()
    {
        ScreenShield.Apply(new WindowInteropHelper(this).EnsureHandle(), ScreenShield.WDA_EXCLUDEFROMCAPTURE);
    }

    private void RemoveScreenShield()
    {
        ScreenShield.Remove(new WindowInteropHelper(this).EnsureHandle());
        ShieldPill(enabled: false);
    }

    private void ShieldPill(bool enabled)
    {
        if (_pill is null)
            return;

        var handle = new WindowInteropHelper(_pill).EnsureHandle();
        if (enabled)
            ScreenShield.Apply(handle, ScreenShield.WDA_EXCLUDEFROMCAPTURE);
        else
            ScreenShield.Remove(handle);
    }

    internal void ReconcileScreenShield()
    {
        var shouldShield = ScreenShield.ShouldApply(_running, _settings.Shield);
        if (shouldShield)
            ApplyScreenShield();
        else
            ScreenShield.Remove(new WindowInteropHelper(this).EnsureHandle());

        if (_pill is not null)
            ShieldPill(shouldShield && _pill.IsVisible);
    }

    // ── Pulse + elapsed timers ──────────────────────────────────────────

    private void StartPulse()
    {
        var animation = new DoubleAnimation
        {
            From = 1.0,
            To = 0.55,
            Duration = TimeSpan.FromMilliseconds(600),
            AutoReverse = true,
        };

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        Storyboard.SetTarget(animation, StatusTextBlock);
        Storyboard.SetTargetProperty(animation, new PropertyPath("Opacity"));
        storyboard.RepeatBehavior = RepeatBehavior.Forever;

        storyboard.Begin(StatusTextBlock, true);
        _pulse = storyboard;
    }

    private void StopPulse()
    {
        if (_pulse is not null)
        {
            _pulse.Stop(StatusTextBlock);
            _pulse = null;
        }

        StatusTextBlock.BeginAnimation(OpacityProperty, null);
        StatusTextBlock.Opacity = 1.0;
    }

    private void StartElapsedTimer()
    {
        _stopwatch.Restart();
        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        _elapsedTimer.Tick += (_, _) => UpdateStatusWithElapsed();
        _elapsedTimer.Start();
    }

    private void UpdateStatusWithElapsed()
    {
        var elapsed = _stopwatch.Elapsed.TotalSeconds;
        var tokens = _lastTokenSummary is { } summary ? $" · {summary}" : "";
        SetStatus($"{_activityLabel} · {elapsed:F1}s{tokens}", dim: true);

        if (_pill is { IsVisible: true })
            _pill.SetText($"{_activityLabel} · {elapsed:F1}s");
    }

    private void StopElapsedTimer()
    {
        if (_elapsedTimer is not null)
        {
            _elapsedTimer.Stop();
            _elapsedTimer = null;
        }
    }

    // ── Conversation state ──────────────────────────────────────────────

    private async void DeliverWhileRunning(PendingDelivery delivery)
    {
        if (!_running || _engine is null)
            return;
        var text = Composer.Text.Trim();
        var image = _attachedImage;
        if (text.Length == 0 && image is null)
        {
            NudgeComposer();
            return;
        }

        var prompt = PromptOrImageFallback(text, image);
        var images = image is null ? Array.Empty<AttachedImage>() : new[] { image };
        var actualDelivery = delivery == PendingDelivery.Steering && _engine.SteersOnWire
            ? PendingDelivery.Steering
            : PendingDelivery.Queued;
        var pending = _conversation.AddPending(prompt, images, actualDelivery);
        Composer.Text = string.Empty;
        ClearImagePreview();
        RenderPending();

        if (actualDelivery != PendingDelivery.Steering)
        {
            SetStatus("Queued for the next turn", dim: true);
            return;
        }

        try
        {
            await _engine.QueueAsync(new EngineRequest(prompt, images, _settings));
            SetStatus("Steering message sent", dim: true);
        }
        catch (Exception ex)
        {
            _conversation.RemovePending(pending.Id);
            Composer.Text = prompt;
            if (images.FirstOrDefault() is { } restored)
                RestoreImage(restored);
            RenderPending();
            SetStatus(ex.Message, dim: false);
        }
    }

    private void HandleEngineSignal(EngineSignal signal)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleEngineSignal(signal));
            return;
        }

        switch (signal)
        {
            case EngineSignal.Activity(var turnId, var text) when turnId == _currentTurn?.Id:
                _activityLabel = text;
                AddActivity(text);
                break;
            case EngineSignal.TextDelta(var turnId, var text) when turnId == _currentTurn?.Id:
                _pendingDeltas.Append(text);
                break;
            case EngineSignal.Thinking(var turnId, var text) when turnId == _currentTurn?.Id:
                _pendingThinking.Append(text);
                if (_currentTurn is not null)
                    _currentTurn.Thinking += text;
                break;
            case EngineSignal.Log(var turnId, var text) when turnId == _currentTurn?.Id:
                if (_currentTurn is not null)
                {
                    if (_currentTurn.Log.Count == 0 || _currentTurn.Log[^1] != text)
                        _currentTurn.Log.Add(text);
                    while (_currentTurn.Log.Count > 40)
                        _currentTurn.Log.RemoveAt(0);
                }
                _pendingToolOutput.Append(text + Environment.NewLine);
                break;
            case EngineSignal.ContextChanged(var stats):
                ContextTextBlock.Text = stats.Label;
                break;
            case EngineSignal.QueueChanged(var messages) when _running:
                _conversation.ReconcileSteering(messages);
                RenderPending();
                break;
            case EngineSignal.SteerAccepted:
                _conversation.AcceptFirstSteer();
                RenderPending();
                break;
            case EngineSignal.SessionTitle(var title) when !string.IsNullOrWhiteSpace(title):
                _conversation.Title = title;
                SessionTitleTextBlock.Text = title;
                if (_conversation.CompletedArchiveTurns().Count > 0)
                    ArchiveConversation();
                break;
            case EngineSignal.SessionEnded(var reason) when reason is not null && !_running:
                SetStatus(reason, dim: false);
                break;
        }
    }

    private void EnsureConversationTitle()
    {
        if (!string.IsNullOrWhiteSpace(_conversation.Title))
            return;
        var first = _conversation.Turns.FirstOrDefault(turn =>
            turn.Status != ConversationTurnStatus.SessionBreak);
        if (first is null)
            return;
        var title = ConversationState.DerivedTitle(first.Question);
        if (title.Length == 0)
            return;
        _conversation.Title = title;
        SessionTitleTextBlock.Text = title;
        if (_engine is not null)
            _ = _engine.SetNameAsync(title);
    }

    private void ArchiveConversation()
    {
        var turns = _conversation.CompletedArchiveTurns();
        if (turns.Count == 0)
            return;
        try
        {
            var archived = AnswerArchive.WriteConversation(
                _settings.ArchiveFolder,
                _conversation.StartedAt ?? DateTimeOffset.Now,
                turns,
                _conversation.Model,
                _settings.SelectedEngine,
                _conversation.Title,
                _conversation.ArchiveBase);
            _conversation.ArchiveBase = archived.BaseName;
            foreach (var turn in _conversation.Turns.Where(item =>
                         item.Status == ConversationTurnStatus.Completed))
                turn.ArchivePath = archived.MarkdownPath;
        }
        catch (Exception ex)
        {
            SetStatus($"Done · could not save: {ex.Message}", dim: false);
        }
    }

    private void RenderTranscript()
    {
        PreviousTurnsPanel.Children.Clear();
        foreach (var turn in _conversation.Turns.Where(turn => !ReferenceEquals(turn, _currentTurn)))
        {
            if (turn.Status == ConversationTurnStatus.SessionBreak)
            {
                PreviousTurnsPanel.Children.Add(new TextBlock
                {
                    Text = turn.Question,
                    Margin = new Thickness(12, 8, 12, 2),
                    Foreground = (Brush)FindResource("DimBrush"),
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                continue;
            }

            var status = turn.Status switch
            {
                ConversationTurnStatus.Completed => "Done",
                ConversationTurnStatus.Failed => "Failed",
                ConversationTurnStatus.Interrupted => "Interrupted",
                _ => "Running",
            };
            var isExpanded = _expandedTurns.Contains(turn.Id);
            var header = new Button
            {
                Content = $"{(isExpanded ? "⌄" : "›")}  {status}  ·  {turn.Question}" +
                          (turn.DurationText is null ? string.Empty : $"  ·  {turn.DurationText}"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(8, 6, 8, 0),
                ToolTip = "Expand or collapse this turn",
            };
            header.Click += (_, _) =>
            {
                if (!_expandedTurns.Add(turn.Id))
                    _expandedTurns.Remove(turn.Id);
                RenderTranscript();
            };
            PreviousTurnsPanel.Children.Add(header);

            if (isExpanded)
            {
                var answer = new RichTextBox
                {
                    Document = MarkdownRenderer.Render(
                        turn.Error ?? turn.Answer,
                        turn.Status == ConversationTurnStatus.Failed
                            ? (Brush)FindResource("DimBrush")
                            : (Brush)FindResource("TextBrush")),
                    IsReadOnly = true,
                    IsDocumentEnabled = false,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Padding = new Thickness(14, 8, 14, 4),
                    MaxHeight = 220,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                };
                PreviousTurnsPanel.Children.Add(answer);
            }
        }

        SessionTitleTextBlock.Text = _conversation.Title ?? "New conversation";
        if (_currentTurn is null)
        {
            CurrentQuestionBorder.Visibility = Visibility.Collapsed;
            AnswerTextBlock.Document = MarkdownRenderer.Render(
                "The answer streams here while the selected engine works.",
                (Brush)FindResource("DimBrush"));
        }
    }

    private void RenderPending()
    {
        if (_conversation.Pending.Count == 0)
        {
            PendingTextBlock.Visibility = Visibility.Collapsed;
            return;
        }
        PendingTextBlock.Text = string.Join("  ·  ", _conversation.Pending.Select(item =>
            $"{(item.Delivery == PendingDelivery.Steering ? "Steering" : "Queued")}: {item.Text}"));
        PendingTextBlock.Visibility = Visibility.Visible;
    }

    private void RetryFailedTurn()
    {
        if (_running)
            return;
        var failed = _conversation.Turns.LastOrDefault(turn =>
            turn.Status == ConversationTurnStatus.Failed);
        if (failed is not null)
            StartRequest(failed.Question, failed.Images);
    }

    private async Task StartNewConversationAsync()
    {
        if (_running)
            return;
        string? resetError = null;
        if (_engine is not null)
        {
            try { await _engine.ResetAsync(); }
            catch (Exception ex) { resetError = ex.Message; }
        }
        ClearConversationUi();
        SetStatus(resetError is null ? "New conversation" : $"New conversation · {resetError}",
            dim: resetError is null);
    }

    private void ClearConversationUi()
    {
        _conversation.Clear();
        _expandedTurns.Clear();
        _currentTurn = null;
        _currentPrompt = string.Empty;
        _answerBuilder.Clear();
        _pendingDeltas.Clear();
        _pendingThinking.Clear();
        _pendingToolOutput.Clear();
        Composer.Text = string.Empty;
        ClearImagePreview();
        ContextTextBlock.Text = string.Empty;
        CopyButton.Visibility = Visibility.Collapsed;
        OpenFileButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        ActivityExpander.Visibility = Visibility.Collapsed;
        ThinkingTextBlock.Text = string.Empty;
        ToolOutputTextBlock.Text = string.Empty;
        RenderPending();
        RenderTranscript();
    }

    private void RestoreTurnImage(ConversationTurn turn)
    {
        if (_attachedImage is null && turn.Images.FirstOrDefault() is { } image)
            RestoreImage(image);
    }

    private void RestoreImage(AttachedImage image)
    {
        _attachedImage = image;
        try
        {
            using var stream = new MemoryStream(image.Data, writable: false);
            var preview = new BitmapImage();
            preview.BeginInit();
            preview.CacheOption = BitmapCacheOption.OnLoad;
            preview.StreamSource = stream;
            preview.EndInit();
            preview.Freeze();
            SetImagePreview(preview);
            PreviewInfoTextBlock.Text = image.Filename;
        }
        catch
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
        }
    }

    private static string PromptOrImageFallback(string text, AttachedImage? image) =>
        text.Length > 0 ? text : image is not null ? "Look at the attached image." : string.Empty;

    private void TouchPresence()
    {
        _idleSessionTimer?.Stop();
        if (_engine is null || _running)
            return;
        _idleSessionTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromHours(1),
        };
        _idleSessionTimer.Tick += async (_, _) =>
        {
            _idleSessionTimer?.Stop();
            if (_running || _engine is null)
                return;
            var expired = _engine;
            _engine = null;
            await expired.CloseAsync();
            _conversation.NeedsSessionBreak = true;
        };
        _idleSessionTimer.Start();
    }

    // ── Status helpers ──────────────────────────────────────────────────

    private void SetStatus(string text, bool dim)
    {
        StatusTextBlock.Text = text;
        StatusTextBlock.Foreground = dim
            ? (Brush)FindResource("DimBrush")
            : (Brush)FindResource("TextBrush");
    }

    private void AppendAnswerText(string text, bool dim)
    {
        _answerBuilder.Append(text);
        if (_currentTurn is not null)
            _currentTurn.Answer += text;
        AnswerTextBlock.Document = MarkdownRenderer.Render(
            _answerBuilder.ToString(),
            dim ? (Brush)FindResource("DimBrush") : (Brush)FindResource("TextBrush"));
        AnswerTextBlock.ScrollToEnd();
    }
}
