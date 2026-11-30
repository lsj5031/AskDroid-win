using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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

    /// <summary>Answers longer than this are settled after the completion frame paints.</summary>
    private const int DeferredSettlementLength = 16_384;

    private static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    private readonly AppSettings _settings;

    private IEngineClient? _engine;
    private readonly ConversationState _conversation = new();
    private readonly HashSet<Guid> _expandedTurns = new();
    private readonly Dictionary<Guid, TurnVisual> _turnVisuals = new();
    private readonly Dictionary<Guid, TextBlock> _sessionBreakVisuals = new();
    private bool _scrollToEndQueued;
    private ConversationTurn? _currentTurn;
    private bool _running;
    private bool _sessionLoading;
    private string _currentPrompt = string.Empty;
    private AttachedImage? _attachedImage;
    private readonly LatestOperationGate _attachmentGate = new();
    private bool _attachmentLoading;
    private string _activityLabel = "Ready";

    // One builder backs the whole streamed answer so copying never has to scan
    // the inline collection.
    private readonly StringBuilder _answerBuilder = new();
    private readonly TextDeltaBuffer _pendingDeltas = new();
    private readonly TextDeltaBuffer _pendingThinking = new();
    private readonly TextDeltaBuffer _pendingToolOutput = new();
    private readonly List<string> _activityHistory = new();
    private string? _lastTokenSummary;
    private Paragraph? _streamingParagraph;
    private bool _answerPointerDown;
    private FlowDocument? _deferredAnswerDocument;
    private bool _deferredAnswerDocumentDim;
    private bool _deferredAnswerPreserveSelection;
    private bool _deferredAnswerFlushQueued;
    private bool _closed;
    private int _settlementVersion;
    private int _copyFeedbackVersion;

    private PillWindow? _pill;
    private Storyboard? _pulse;
    private DispatcherTimer? _elapsedTimer;
    private DispatcherTimer? _streamTimer;
    private DispatcherTimer? _idleSessionTimer;
    private readonly Stopwatch _stopwatch = new();

    /// <summary>Raised after the settings dialog closes so the app can re-register the hotkey.</summary>
    public event EventHandler? SettingsRequested;

    // The WPF clipboard and the shell launcher cannot be forced to fail from a
    // test, so tests inject throwing implementations here to cover the status
    // text those failures must produce instead of an unhandled exception.
    internal Action<string> ClipboardWriter { get; set; } = Clipboard.SetText;
    internal Action<string> FileOpener { get; set; } = path =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    public HudWindow()
    {
        InitializeComponent();

        _settings = AppSettingsService.Load();
        Topmost = _settings.Topmost;

        // Give WPF a valid manual startup position. SourceInitialized replaces
        // this with cursor-monitor/native-pixel placement before the first render.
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
        SteerButton.Click += (_, _) => DeliverWhileRunning(PendingDelivery.Steering);
        RetryButton.Click += (_, _) => RetryFailedTurn();
        NewButton.Click += async (_, _) => await StartNewConversationAsync();
        HistoryButton.Click += async (_, _) => await OpenSessionHistoryAsync();
        CancelButton.Click += (_, _) => CancelRun();
        CopyButton.Click += OnCopyClick;
        OpenFileButton.Click += OnOpenFileClick;

        SourceInitialized += (_, _) => PositionForOpen();
        Loaded += OnLoaded;
        Activated += OnHudActivated;
        AnswerTextBlock.PreviewMouseWheel += ForwardTranscriptMouseWheel;
        Composer.TextChanged += (_, _) =>
        {
            ComposerWatermark.Visibility = Composer.Text.Length == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            TouchPresence();
        };
        AnswerTextBlock.SelectionChanged += (_, _) => QueueFlushDeferredAnswerDocument();
        AnswerTextBlock.PreviewMouseLeftButtonDown += (_, _) => _answerPointerDown = true;
        AnswerTextBlock.PreviewMouseUp += (_, _) =>
        {
            _answerPointerDown = false;
            QueueFlushDeferredAnswerDocument();
        };
        AnswerTextBlock.LostMouseCapture += (_, _) =>
        {
            _answerPointerDown = false;
            QueueFlushDeferredAnswerDocument();
        };

        // Set the first document directly; the swap guard reads the selection,
        // which only exists once the RichTextBox has a document attached.
        AnswerTextBlock.SetResourceReference(Control.ForegroundProperty, "DimBrush");
        AnswerTextBlock.Document = MarkdownRenderer.Render("Answers appear here.", null);
        UpdateEngineLabel();
        ConstrainHeightToWorkArea(SystemParameters.WorkArea.Height);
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
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Read the clipboard on the UI thread (STA-only), then encode the PNG
            // off-thread so a large paste can't freeze the HUD. Clipboard calls
            // throw when another app holds the clipboard open; that must surface
            // as status text, not escape an async void handler and kill the app.
            BitmapSource? bitmap;
            try
            {
                bitmap = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
                if (bitmap is not null)
                    bitmap.Freeze();
            }
            catch (Exception ex)
            {
                SetStatus($"Could not read the clipboard: {ex.Message}", dim: false, isError: true);
                return;
            }

            if (bitmap is not null)
            {
                e.Handled = true;
                SetStatus("Attaching image…", dim: true);
                var version = _attachmentGate.Next();
                _attachmentLoading = true;
                AskButton.IsEnabled = false;

                try
                {
                    var attached = await Task.Run(() => AttachedImage.FromBitmapSource(bitmap));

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
                        SetStatus("That image is unsupported or exceeds the 12 MB / 24 MP limit", dim: false, isError: true);
                    }
                }
                catch (Exception ex)
                {
                    if (_attachmentGate.IsCurrent(version))
                        SetStatus($"Could not paste that image: {ex.Message}", dim: false, isError: true);
                }
                finally
                {
                    FinishAttachment(version);
                }

                return;
            }
        }

        if (e.Key == Key.Enter &&
            (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            if (_running && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift &&
                _engine?.SteersOnWire == true)
            {
                DeliverWhileRunning(PendingDelivery.Steering);
                return;
            }
            OnAskButtonClick(this, new RoutedEventArgs());
        }
    }

    private async void OnComposerDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (TryGetFirstImagePath(e) is not { } path)
                return;

            e.Handled = true;
            await AttachFileAsync(path);
        }
        catch (Exception ex)
        {
            // A dropped file is untrusted input; its failure must not escape
            // this async void handler and terminate the tray app.
            SetStatus($"Could not attach that image: {ex.Message}", dim: false, isError: true);
        }
    }

    private async void OnAttachButtonClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Attach an image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp|All files|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
            await AttachFileAsync(dialog.FileName);
    }

    private async Task AttachFileAsync(string path)
    {
        SetStatus("Attaching image…", dim: true);
        var version = _attachmentGate.Next();
        _attachmentLoading = true;
        AskButton.IsEnabled = false;

        try
        {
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
                    SetStatus("Could not decode that image", dim: false, isError: true);
                    return;
                }

                _attachedImage = attached;
                SetImagePreview(preview);
                PreviewInfoTextBlock.Text =
                    $"{attached.Filename} · {attached.PixelWidth}×{attached.PixelHeight}";
                SetStatus("Ready · Ctrl+Enter to ask", dim: true);
                return;
            }

            SetStatus(result.Failure switch
            {
                AttachedImage.LoadFailure.TooLarge => "That image exceeds the 12 MB / 24 MP limit",
                AttachedImage.LoadFailure.Unsupported => "That file is not a supported image",
                _ => "Could not read that image",
            }, dim: false, isError: true);
        }
        catch (Exception ex)
        {
            if (_attachmentGate.IsCurrent(version))
                SetStatus($"Could not read that image: {ex.Message}", dim: false, isError: true);
        }
        finally
        {
            FinishAttachment(version);
        }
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
        AskButton.IsEnabled = !_sessionLoading;
    }

    private void FinishAttachment(int version)
    {
        if (!_attachmentGate.IsCurrent(version))
            return;

        _attachmentLoading = false;
        AskButton.IsEnabled = !_sessionLoading;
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

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);

        // Keep the HUD reusable by the tray and hotkey after Alt+F4 or a
        // native close command. Application.Shutdown still closes windows
        // regardless of cancellation, so Quit keeps its normal behavior.
        e.Cancel = true;
        if (_running)
            CollapseToPill();
        else
            Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }

    /// <summary>True once Application shutdown has really closed the window.</summary>
    internal bool IsClosed => _closed;

    internal void ToggleFromHotkey()
    {
        // During Application.Shutdown the window is closed despite OnClosing's
        // cancellation; a late tray/hotkey event must not call Show() then.
        if (_closed)
            return;

        if (_running)
        {
            if (IsVisible)
                CollapseToPill();
            else
                OnPillReopenRequested(this, EventArgs.Empty);
            return;
        }

        if (IsVisible)
        {
            Hide();
            return;
        }

        _pill?.Hide();
        PositionForOpen();
        Show();
        Activate();
    }

    // ── Drag the frameless window by its background ─────────────────────

    private void OnWindowMouseDown(object? sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBox or Button ||
            TranscriptScrollViewer.IsMouseOver || Composer.IsMouseOver)
            return;
        try
        {
            DragMove();
            SavePlacement();
        }
        catch (InvalidOperationException)
        {
            // The mouse can be released before WPF starts the native drag.
        }
    }

    private void ForwardTranscriptMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        TranscriptScrollViewer.RaiseEvent(new MouseWheelEventArgs(
            e.MouseDevice,
            e.Timestamp,
            e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
        });
    }

    // ── Ask ─────────────────────────────────────────────────────────────

    private void OnAskButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_sessionLoading)
            return;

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
            DeliverWhileRunning(PendingDelivery.Queued);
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
        BeginStreamingDocument();
        TurnErrorBorder.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        OpenFileButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        AskButton.Content = "Queue";
        AskButton.ToolTip = "Queue as the next turn (Ctrl+Enter)";
        SteerButton.Visibility = _settings.SelectedEngine == EngineKind.Pi
            ? Visibility.Visible
            : Visibility.Collapsed;
        NewButton.IsEnabled = false;
        HistoryButton.IsEnabled = false;

        if (_pill is { IsVisible: true })
            _pill.SetRunning($"{_activityLabel} · 0.0s");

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
        string? archiveError = null;
        if (result.Model is { Length: > 0 } model)
            _conversation.Model = model;

        if (result.Status == EngineTurnStatus.Completed && hasAnswer)
        {
            turn.Status = ConversationTurnStatus.Completed;
            EnsureConversationTitle();
            archiveError = ArchiveConversation();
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

        SettleAnswerDocument(turn.Answer);
        ShowCurrentTurnError(turn.Error);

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
            SetStatus(turn.Error ?? "Turn failed", dim: false, isError: true);
        }
        else if (archiveError is not null)
        {
            SetStatus($"Done · could not save: {archiveError}", dim: false, isError: true);
        }
        else if (turn.ArchivePath is null)
        {
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · Not saved", dim: false, isError: true);
        }
        else
        {
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · Saved", dim: true);
        }
        ActivityExpander.IsExpanded = false;

        if (_pill is { IsVisible: true })
        {
            var pillText = turn.Status switch
            {
                ConversationTurnStatus.Completed => $"Done · {result.DurationSeconds:F1}s",
                ConversationTurnStatus.Interrupted => $"Interrupted · {result.DurationSeconds:F1}s",
                _ => $"Failed · {result.DurationSeconds:F1}s",
            };
            _pill.SetSettled(
                pillText,
                autoHide: turn.Status is ConversationTurnStatus.Completed or ConversationTurnStatus.Interrupted,
                tone: turn.Status switch
                {
                    ConversationTurnStatus.Completed => PillTone.Done,
                    ConversationTurnStatus.Interrupted => PillTone.Interrupted,
                    _ => PillTone.Failed,
                });
        }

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
        SettleAnswerDocument(turn.Answer);
        ShowCurrentTurnError(message);
        SetStatus(message, dim: false, isError: true);

        if (_pill is { IsVisible: true })
            _pill.SetSettled("Failed · open for details", autoHide: false, tone: PillTone.Failed);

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
        AskButton.ToolTip = "Ctrl+Enter";
        SteerButton.Visibility = Visibility.Collapsed;
        NewButton.IsEnabled = true;
        HistoryButton.IsEnabled = true;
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

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var answer = _currentTurn?.Answer ?? AnswerText();
        if (answer.Length == 0)
            return;

        // Blockquote markers are presentation, not content; keep them out of the
        // clipboard so a drafted reply pastes cleanly into mail clients. Another
        // app can hold the clipboard open, so report a failed copy instead of
        // letting the exception escape this async void handler.
        try
        {
            ClipboardWriter(MarkdownRenderer.StripQuoteMarkers(answer));
        }
        catch (Exception ex)
        {
            SetStatus($"Could not copy: {ex.Message}", dim: false, isError: true);
            return;
        }

        var version = ++_copyFeedbackVersion;
        CopyButton.Content = "Copied";
        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        if (version == _copyFeedbackVersion)
            CopyButton.Content = "Copy";
    }

    private void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var path = _currentTurn?.ArchivePath ?? AnswerArchive.LastSavedFile;
        if (path is null || !File.Exists(path))
        {
            SetStatus("That answer file is no longer on disk", dim: false, isError: true);
            return;
        }

        try
        {
            FileOpener(path);
        }
        catch (Exception ex)
        {
            // No shell association or the file was removed between the check
            // and the launch; a click handler exception would kill the app.
            SetStatus($"Could not open the file: {ex.Message}", dim: false, isError: true);
        }
    }

    // ── Pill mode ────────────────────────────────────────────────────────

    private void CollapseToPill()
    {
        // The pill represents an active run, so it inherits the capture shield.
        var monitor = MonitorFromWindow(
            new WindowInteropHelper(this).Handle,
            MonitorDefaultToNearest);
        Hide();

        var pill = EnsurePill();
        pill.SetRunning($"{_activityLabel} · {_stopwatch.Elapsed.TotalSeconds:F1}s");
        // EnsurePill creates the native handle, so apply affinity before the
        // window becomes visible. Disabled shielding explicitly removes it.
        ShieldPill(ScreenShield.ShouldApply(_running, _settings.Shield));
        pill.Show();
        ReconcileScreenShield();
        // SizeToContent computes size during Show, so position afterwards.
        PositionWindowAtTopCenter(pill, monitor, topInset: 8);
    }

    private PillWindow EnsurePill()
    {
        if (_pill is null)
        {
            _pill = new PillWindow { Owner = this };
            _pill.ReopenRequested += OnPillReopenRequested;
        }

        return _pill;
    }

    private void OnPillReopenRequested(object? sender, EventArgs e)
    {
        if (_closed)
            return;

        _pill?.Hide();
        // Reopening mid-run restores the HUD's shield; the pill is now hidden.
        Show();
        Activate();
        ReconcileScreenShield();
    }

    // ── Settings window ─────────────────────────────────────────────────

    private void OpenSettings()
    {
        if (_sessionLoading)
            return;

        var settings = new SettingsWindow { Owner = this };
        settings.ShowDialog();

        ReloadSettings();
        ReconcileScreenShield();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenSessionHistoryAsync()
    {
        if (_running || _sessionLoading)
            return;

        var browser = new SessionHistoryWindow(_settings) { Owner = this };
        if (browser.ShowDialog() != true || browser.SelectedSession is not { } session)
            return;

        SetSessionLoading(true);
        SetStatus($"Loading {session.Engine.DisplayName()} session…", dim: true);
        try
        {
            var turns = await new SessionHistory().LoadTurnsAsync(session);
            EnsureEngine();
            await _engine!.ResumeAsync(session, _settings);
            ClearConversationUi();
            _conversation.Resume(session, turns);
            if (turns.LastOrDefault() is { } latest)
                _expandedTurns.Add(latest.Id);
            RenderTranscript();
            SetStatus($"Continuing {session.Engine.DisplayName()} session", dim: true);
        }
        catch (Exception ex)
        {
            _conversation.NeedsSessionBreak =
                _conversation.Turns.Count > 0 || _conversation.ResumedSession is not null;
            SetStatus(ex.Message, dim: false, isError: true);
        }
        finally
        {
            SetSessionLoading(false);
            Composer.Focus();
        }
    }

    private void SetSessionLoading(bool loading)
    {
        _sessionLoading = loading;
        AskButton.IsEnabled = !loading && !_attachmentLoading;
        var idleActionsEnabled = !loading && !_running;
        RetryButton.IsEnabled = idleActionsEnabled;
        HistoryButton.IsEnabled = idleActionsEnabled;
        NewButton.IsEnabled = idleActionsEnabled;
        GearButton.IsEnabled = idleActionsEnabled;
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
        UpdateEngineLabel();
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
        StatusDot.Visibility = Visibility.Visible;
        if (!SystemParameters.ClientAreaAnimation)
            return;

        var animation = new DoubleAnimation
        {
            From = 1.0,
            To = 0.55,
            Duration = TimeSpan.FromMilliseconds(600),
            AutoReverse = true,
        };

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        Storyboard.SetTarget(animation, StatusDot);
        Storyboard.SetTargetProperty(animation, new PropertyPath("Opacity"));
        storyboard.RepeatBehavior = RepeatBehavior.Forever;

        storyboard.Begin(StatusDot, true);
        _pulse = storyboard;
    }

    private void StopPulse()
    {
        if (_pulse is not null)
        {
            _pulse.Stop(StatusDot);
            _pulse = null;
        }

        StatusDot.BeginAnimation(OpacityProperty, null);
        StatusDot.Opacity = 1.0;
        StatusDot.Visibility = Visibility.Collapsed;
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
            SetStatus(ex.Message, dim: false, isError: true);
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
                if (_currentTurn is not null &&
                    (_currentTurn.Log.Count == 0 || _currentTurn.Log[^1] != text))
                    _currentTurn.Log.Add(text);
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
                if (_conversation.CompletedArchiveTurns().Count > 0 &&
                    ArchiveConversation() is { } archiveError)
                    SetStatus($"Could not save: {archiveError}", dim: false, isError: true);
                break;
            case EngineSignal.SessionEnded(var reason) when reason is not null && !_running:
                SetStatus(reason, dim: false, isError: true);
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

    private string? ArchiveConversation()
    {
        var turns = _conversation.CompletedArchiveTurns();
        if (turns.Count == 0)
            return null;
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
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Rebuilds the transcript from cached per-turn visuals. Prior turns never
    /// change once they settle, so only new turns are constructed; expanding a
    /// turn toggles its details panel instead of rebuilding the whole list.
    /// </summary>
    private void RenderTranscript()
    {
        PreviousTurnsPanel.Children.Clear();
        var visible = new HashSet<Guid>();

        foreach (var turn in _conversation.Turns.Where(turn => !ReferenceEquals(turn, _currentTurn)))
        {
            visible.Add(turn.Id);

            if (turn.Status == ConversationTurnStatus.SessionBreak)
            {
                if (!_sessionBreakVisuals.TryGetValue(turn.Id, out var sessionBreak))
                {
                    sessionBreak = new TextBlock
                    {
                        Text = turn.Question,
                        Margin = new Thickness(12, 8, 12, 2),
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
                    sessionBreak.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                    _sessionBreakVisuals[turn.Id] = sessionBreak;
                }

                PreviousTurnsPanel.Children.Add(sessionBreak);
                continue;
            }

            if (!_turnVisuals.TryGetValue(turn.Id, out var visual))
            {
                visual = CreateTurnVisual(turn);
                _turnVisuals[turn.Id] = visual;
            }

            PreviousTurnsPanel.Children.Add(visual.Header);
            ApplyTurnExpansion(visual, turn);
        }

        foreach (var stale in _turnVisuals.Keys.Where(id => !visible.Contains(id)).ToArray())
            _turnVisuals.Remove(stale);
        foreach (var stale in _sessionBreakVisuals.Keys.Where(id => !visible.Contains(id)).ToArray())
            _sessionBreakVisuals.Remove(stale);

        SessionTitleTextBlock.Text = _conversation.Title ?? "New conversation";
        SessionTitleTextBlock.ToolTip = SessionTitleTextBlock.Text;
        AnswerTextBlock.Visibility = _currentTurn is null && _conversation.Turns.Count > 0
            ? Visibility.Collapsed : Visibility.Visible;
        if (_currentTurn is null)
        {
            CurrentQuestionBorder.Visibility = Visibility.Collapsed;
            var emptyText = _conversation.ResumedSession is { } session
                ? $"**{session.Engine.DisplayName()} context loaded**\n\nNo saved messages are available to display. You can continue this conversation below."
                : "Answers appear here.";
            SwapAnswerDocument(MarkdownRenderer.Render(emptyText, null), dim: true, preserveSelection: false);
        }
    }

    private TurnVisual CreateTurnVisual(ConversationTurn turn)
    {
        var headerContent = new Grid();
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chevron = new TextBlock
        {
            Text = "\uE76C",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 10,
            Margin = new Thickness(0, 1, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var question = new TextBlock
        {
            Text = turn.Question,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = turn.Question,
        };
        Grid.SetColumn(question, 1);
        headerContent.Children.Add(chevron);
        headerContent.Children.Add(question);

        if (turn.DurationText is { } duration)
        {
            var durationText = new TextBlock
            {
                Text = duration,
                Margin = new Thickness(10, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            durationText.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            Grid.SetColumn(durationText, 2);
            headerContent.Children.Add(durationText);
        }

        if (turn.Status is ConversationTurnStatus.Failed or ConversationTurnStatus.Interrupted)
        {
            var status = turn.Status == ConversationTurnStatus.Failed ? "Failed" : "Interrupted";
            var badgeText = new TextBlock
            {
                Text = status,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
            };
            badgeText.SetResourceReference(
                TextBlock.ForegroundProperty,
                turn.Status == ConversationTurnStatus.Failed ? "ErrorBrush" : "DimBrush");
            var badge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(6, 2, 6, 2),
                Child = badgeText,
            };
            badge.SetResourceReference(
                Border.BackgroundProperty,
                turn.Status == ConversationTurnStatus.Failed ? "ErrorBackgroundBrush" : "HoverBrush");
            Grid.SetColumn(badge, 3);
            headerContent.Children.Add(badge);
        }

        var header = new Button
        {
            Content = headerContent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(8, 6, 8, 0),
            ToolTip = "Expand or collapse this turn",
        };
        var visual = new TurnVisual
        {
            Header = header,
            Chevron = chevron,
            Question = question,
            Details = new StackPanel { Visibility = Visibility.Collapsed },
        };
        header.Click += (_, _) =>
        {
            if (!_expandedTurns.Add(turn.Id))
                _expandedTurns.Remove(turn.Id);
            ApplyTurnExpansion(visual, turn);
        };
        return visual;
    }

    private void ApplyTurnExpansion(TurnVisual visual, ConversationTurn turn)
    {
        var expanded = _expandedTurns.Contains(turn.Id);
        visual.Chevron.Text = expanded ? "\uE70D" : "\uE76C";
        visual.Question.TextTrimming = expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        visual.Question.TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap;

        if (!expanded)
        {
            PreviousTurnsPanel.Children.Remove(visual.Details);
            visual.Details.Visibility = Visibility.Collapsed;
            return;
        }

        if (!visual.DetailsBuilt)
        {
            BuildTurnDetails(visual, turn);
            visual.DetailsBuilt = true;
        }

        if (!PreviousTurnsPanel.Children.Contains(visual.Details))
        {
            var index = PreviousTurnsPanel.Children.IndexOf(visual.Header);
            if (index >= 0)
                PreviousTurnsPanel.Children.Insert(index + 1, visual.Details);
            else
                PreviousTurnsPanel.Children.Add(visual.Details);
        }

        visual.Details.Visibility = Visibility.Visible;
    }

    private void BuildTurnDetails(TurnVisual visual, ConversationTurn turn)
    {
        var details = visual.Details;
        if (!string.IsNullOrWhiteSpace(turn.Answer))
        {
            var answer = new RichTextBox
            {
                Document = MarkdownRenderer.Render(turn.Answer, null),
                IsReadOnly = true,
                IsDocumentEnabled = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(14, 8, 14, 4),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            answer.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            answer.PreviewMouseWheel += ForwardTranscriptMouseWheel;
            details.Children.Add(answer);
        }

        if (!string.IsNullOrWhiteSpace(turn.Thinking) || turn.Log.Count > 0)
        {
            var activity = new Expander
            {
                Header = "Activity",
                Margin = new Thickness(14, 4, 14, 8),
                FontSize = 12,
            };
            activity.SetResourceReference(Control.ForegroundProperty, "DimBrush");
            activity.Expanded += (_, _) =>
            {
                if (activity.Content is not null)
                    return;
                var content = new StackPanel();
                if (!string.IsNullOrWhiteSpace(turn.Thinking))
                    content.Children.Add(new TextBlock
                    {
                        Text = turn.Thinking,
                        TextWrapping = TextWrapping.Wrap,
                        FontStyle = FontStyles.Italic,
                        Margin = new Thickness(4, 6, 4, 6),
                    });
                if (turn.Log.Count > 0)
                    content.Children.Add(new TextBlock
                    {
                        Text = string.Join("\n\n", turn.Log),
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = (FontFamily)FindResource("CodeFontFamily"),
                        Margin = new Thickness(4, 6, 4, 0),
                    });
                activity.Content = content;
            };
            details.Children.Add(activity);
        }

        if (!string.IsNullOrWhiteSpace(turn.Error))
        {
            var errorText = new TextBlock
            {
                Text = turn.Error,
                TextWrapping = TextWrapping.Wrap,
            };
            errorText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            var errorBorder = new Border
            {
                Margin = new Thickness(14, 4, 14, 8),
                Padding = new Thickness(9, 7, 9, 7),
                CornerRadius = new CornerRadius(6),
                ToolTip = turn.Error,
                Child = errorText,
            };
            errorBorder.SetResourceReference(Border.BackgroundProperty, "ErrorBackgroundBrush");
            details.Children.Add(errorBorder);
        }
    }

    private void RenderPending()
    {
        PendingMessagesPanel.Children.Clear();
        if (_conversation.Pending.Count == 0)
        {
            PendingBorder.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var item in _conversation.Pending)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var delivery = new TextBlock
            {
                Text = item.Delivery == PendingDelivery.Steering ? "Steering" : "Queued",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var text = new TextBlock
            {
                Text = item.Text,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = item.Text,
                VerticalAlignment = VerticalAlignment.Center,
            };
            delivery.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetColumn(text, 1);
            if (item.Delivery == PendingDelivery.Queued)
            {
                var remove = new Button
                {
                    Content = "×",
                    Width = 24,
                    Height = 24,
                    Padding = new Thickness(0),
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Remove queued message",
                };
                remove.Click += (_, _) =>
                {
                    _conversation.RemovePending(item.Id);
                    RenderPending();
                };
                Grid.SetColumn(remove, 2);
                row.Children.Add(remove);
            }
            row.Children.Add(delivery);
            row.Children.Add(text);
            PendingMessagesPanel.Children.Add(row);
        }
        PendingBorder.Visibility = Visibility.Visible;
    }

    private void RetryFailedTurn()
    {
        if (_running || _sessionLoading)
            return;
        var failed = _conversation.Turns.LastOrDefault(turn =>
            turn.Status == ConversationTurnStatus.Failed);
        if (failed is not null)
            StartRequest(failed.Question, failed.Images);
    }

    private async Task StartNewConversationAsync()
    {
        if (_running || _sessionLoading)
            return;
        string? resetError = null;
        if (_engine is not null)
        {
            try { await _engine.ResetAsync(); }
            catch (Exception ex) { resetError = ex.Message; }
        }
        ClearConversationUi();
        SetStatus(resetError is null ? "New conversation" : $"New conversation · {resetError}",
            dim: resetError is null, isError: resetError is not null);
    }

    private void ClearConversationUi()
    {
        _conversation.Clear();
        _settlementVersion++;
        _expandedTurns.Clear();
        _turnVisuals.Clear();
        _sessionBreakVisuals.Clear();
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
        CopyButton.Content = "Copy";
        OpenFileButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        TurnErrorBorder.Visibility = Visibility.Collapsed;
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

    private void SetStatus(string text, bool dim, bool isError = false)
    {
        StatusTextBlock.Text = text;
        StatusTextBlock.SetResourceReference(
            TextBlock.ForegroundProperty,
            isError ? "ErrorBrush" : dim ? "DimBrush" : "TextBrush");
        if (isError)
            StatusBorder.SetResourceReference(Border.BackgroundProperty, "ErrorBackgroundBrush");
        else
            StatusBorder.Background = Brushes.Transparent;
        // The status column is the first to shrink when post-run actions appear, so
        // the full text must always be recoverable on hover.
        StatusBorder.ToolTip = text;
        StatusTextBlock.ToolTip = text;
    }

    /// <summary>
    /// True when the reader has not scrolled away from the newest text. Uses the
    /// last layout pass; a flush that lands mid-frame is corrected by the next one.
    /// </summary>
    private bool TranscriptAtBottom() =>
        TranscriptScrollViewer.ScrollableHeight - TranscriptScrollViewer.VerticalOffset <= 3;

    /// <summary>
    /// Coalesces auto-scroll into one dispatcher turn. Forcing UpdateLayout per
    /// text delta made streaming cost grow with the answer length; this lets the
    /// normal render pass lay out once and then pins the scroll to the new end.
    /// </summary>
    private void RequestScrollToBottom()
    {
        if (_scrollToEndQueued)
            return;

        _scrollToEndQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollToEndQueued = false;
            TranscriptScrollViewer.ScrollToEnd();
        }));
    }

    private void AppendAnswerText(string text, bool dim)
    {
        var wasAtBottom = TranscriptAtBottom();
        _answerBuilder.Append(text);
        if (_currentTurn is not null)
            _currentTurn.Answer += text;

        _streamingParagraph ??= BeginStreamingDocument();
        var brushKey = dim ? "DimBrush" : "TextBrush";
        AppendStreamingRun(
            _streamingParagraph,
            text,
            (Brush)FindResource(brushKey),
            brushKey);

        if (wasAtBottom)
            RequestScrollToBottom();
    }

    internal static void AppendStreamingRun(
        Paragraph paragraph,
        string text,
        Brush brush,
        object? brushResourceKey = null)
    {
        if (paragraph.Inlines.LastInline is Run lastRun && Equals(lastRun.Foreground, brush))
        {
            lastRun.Text += text;
            return;
        }

        var run = new Run(text);
        if (brushResourceKey is null)
            run.Foreground = brush;
        else
            run.SetResourceReference(TextElement.ForegroundProperty, brushResourceKey);
        paragraph.Inlines.Add(run);
    }

    private Paragraph BeginStreamingDocument()
    {
        // A deferred settle from the previous turn must not paint into this one.
        _settlementVersion++;
        var paragraph = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, 10),
        };
        _streamingParagraph = paragraph;
        // A stale selection must not hold back a newly started turn; only a
        // live pointer gesture on the answer box needs a deferred swap.
        SwapAnswerDocument(new FlowDocument(paragraph)
        {
            PagePadding = new Thickness(0),
            FontSize = 14,
            LineHeight = 21,
        }, dim: false, preserveSelection: false);
        return paragraph;
    }

    private void SettleAnswerDocument(string markdown)
    {
        _streamingParagraph = null;

        var version = ++_settlementVersion;
        if (markdown.Length > DeferredSettlementLength)
        {
            // A very long answer costs tens of milliseconds to parse and lay out.
            // Let the completion state (status, Copy, Open file) paint first, then
            // swap the formatted document in one deferred pass.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (version != _settlementVersion)
                    return;

                ApplySettledDocument(markdown);
            }));
            return;
        }

        ApplySettledDocument(markdown);
    }

    private void ApplySettledDocument(string markdown)
    {
        var wasAtBottom = TranscriptAtBottom();
        SwapAnswerDocument(MarkdownRenderer.Render(markdown, null), dim: false);
        if (wasAtBottom)
            RequestScrollToBottom();
    }

    /// <summary>
    /// True while replacing <see cref="RichTextBox.Document"/> would pull the
    /// document out from under WPF's TextSelection. That null-refs on mouse-up
    /// (seen 2026-11-22), so swaps wait for the gesture to finish.
    /// </summary>
    private bool AnswerSwapBlocked(bool preserveSelection) =>
        _answerPointerDown ||
        AnswerTextBlock.IsMouseCaptureWithin ||
        (preserveSelection && !AnswerTextBlock.Selection.IsEmpty);

    /// <summary>
    /// Replaces the answer document, or holds the replacement until the
    /// reader's gesture ends so the TextEditor never sees its document vanish
    /// mid-drag. The newest replacement wins.
    /// </summary>
    private void SwapAnswerDocument(FlowDocument document, bool dim, bool preserveSelection = true)
    {
        if (AnswerSwapBlocked(preserveSelection))
        {
            _deferredAnswerDocument = document;
            _deferredAnswerDocumentDim = dim;
            _deferredAnswerPreserveSelection = preserveSelection;
            return;
        }

        _deferredAnswerDocument = null;
        AnswerTextBlock.SetResourceReference(
            Control.ForegroundProperty, dim ? "DimBrush" : "TextBrush");
        AnswerTextBlock.Document = document;
    }

    private void QueueFlushDeferredAnswerDocument()
    {
        if (_deferredAnswerDocument is null || _deferredAnswerFlushQueued)
            return;

        _deferredAnswerFlushQueued = true;
        // Run after the current input event so WPF's TextEditorMouse finishes
        // its mouse-up handling before the document underneath it changes.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _deferredAnswerFlushQueued = false;
            FlushDeferredAnswerDocument();
        }));
    }

    private void FlushDeferredAnswerDocument()
    {
        if (_deferredAnswerDocument is not { } document ||
            AnswerSwapBlocked(_deferredAnswerPreserveSelection))
            return;

        _deferredAnswerDocument = null;
        AnswerTextBlock.SetResourceReference(
            Control.ForegroundProperty, _deferredAnswerDocumentDim ? "DimBrush" : "TextBrush");
        AnswerTextBlock.Document = document;
    }

    private void ShowCurrentTurnError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            TurnErrorBorder.Visibility = Visibility.Collapsed;
            TurnErrorBorder.ToolTip = null;
            return;
        }

        TurnErrorTextBlock.Text = message;
        TurnErrorBorder.ToolTip = message;
        TurnErrorTextBlock.ToolTip = message;
        TurnErrorBorder.Visibility = Visibility.Visible;
    }

    private void UpdateEngineLabel()
    {
        if (_settings.SelectedEngine == EngineKind.Droid)
        {
            var autonomy = string.IsNullOrWhiteSpace(_settings.Autonomy)
                ? "Default"
                : char.ToUpperInvariant(_settings.Autonomy[0]) + _settings.Autonomy[1..];
            EngineTextBlock.Text = $"Droid · Autonomy: {autonomy}";
            return;
        }

        EngineTextBlock.Text = _settings.SelectedEngine.DisplayName();
    }

    private void PositionForOpen()
    {
        if (!GetCursorPos(out var cursor))
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
            Top = SystemParameters.WorkArea.Top;
            return;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var handle = new WindowInteropHelper(this).Handle;
        if (monitor == IntPtr.Zero || handle == IntPtr.Zero ||
            !GetMonitorInfo(monitor, ref info) || !GetWindowRect(handle, out var windowRect))
            return;

        // Keep the whole HUD inside the monitor's work area on short displays or
        // high display scaling; the answer region shrinks before the status bar does.
        // The work area is physical pixels of the target monitor, so it is converted
        // with that monitor's DPI — the window may still be sitting on another one.
        ConstrainHeightToWorkArea(
            (info.Work.Bottom - info.Work.Top) * 96.0 / Math.Max(GetMonitorDpi(monitor, handle), 96u));

        var placement = PlacementStore.Load();
        var restorePlacement = placement is { Version: PlacementStore.CurrentVersion } &&
            Contains(info.Work, placement.X + 20, placement.Y + 20);
        var x = restorePlacement
            ? placement!.X
            : CenteredLeft(info.Work, windowRect);
        var y = restorePlacement ? placement!.Y : info.Work.Top;

        // Native monitor coordinates are physical virtual-desktop pixels. Moving
        // the HWND in that same coordinate space avoids WPF's ambiguous Left/Top
        // conversion when adjacent monitors use different scales.
        MoveWindowToPixels(handle, x, y);

        if (!GetWindowRect(handle, out windowRect))
            return;

        var targetDpi = Math.Max(GetDpiForWindow(handle), 96u);
        var minimumVisibleHeight = (int)Math.Round(80 * targetDpi / 96d);
        x = restorePlacement
            ? Math.Clamp(x, info.Work.Left, Math.Max(info.Work.Left, info.Work.Right - WidthOf(windowRect)))
            : CenteredLeft(info.Work, windowRect);
        y = Math.Clamp(y, info.Work.Top, Math.Max(info.Work.Top, info.Work.Bottom - minimumVisibleHeight));
        MoveWindowToPixels(handle, x, y);
    }

    private void ConstrainHeightToWorkArea(double workAreaHeight)
    {
        MaxHeight = Math.Max(320, workAreaHeight - 16);
    }

    private void SavePlacement()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && GetWindowRect(handle, out var rect))
            PlacementStore.Save(rect.Left, rect.Top);
    }

    private static void PositionWindowAtTopCenter(Window window, IntPtr monitor, double topInset)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var handle = new WindowInteropHelper(window).Handle;
        if (monitor == IntPtr.Zero || handle == IntPtr.Zero ||
            !GetMonitorInfo(monitor, ref info) || !GetWindowRect(handle, out var windowRect))
            return;

        MoveWindowToPixels(
            handle,
            CenteredLeft(info.Work, windowRect),
            info.Work.Top);

        if (!GetWindowRect(handle, out windowRect))
            return;

        var targetDpi = Math.Max(GetDpiForWindow(handle), 96u);
        var insetPixels = (int)Math.Round(topInset * targetDpi / 96d);
        MoveWindowToPixels(
            handle,
            CenteredLeft(info.Work, windowRect),
            info.Work.Top + insetPixels);
    }

    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private static int WidthOf(NativeRect rect) => rect.Right - rect.Left;

    /// <summary>
    /// DPI of <paramref name="monitor"/> rather than of the monitor the window
    /// currently occupies. Falls back to the window DPI where Shcore is missing.
    /// </summary>
    private static uint GetMonitorDpi(IntPtr monitor, IntPtr window)
    {
        const uint MdtEffectiveDpi = 0;
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                return dpiX;
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return GetDpiForWindow(window);
    }

    private static int CenteredLeft(NativeRect workArea, NativeRect window) =>
        Math.Max(workArea.Left, workArea.Left + (WidthOf(workArea) - WidthOf(window)) / 2);

    private static bool Contains(NativeRect rect, int x, int y) =>
        x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;

    private static void MoveWindowToPixels(IntPtr handle, int x, int y) =>
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, uint dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    private static class PlacementStore
    {
        public const int CurrentVersion = 2;

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AskDroid", "hud-placement.json");

        public static Placement? Load()
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Placement>(File.ReadAllText(FilePath))
                    : null;
            }
            catch
            {
                return null;
            }
        }

        public static void Save(int x, int y)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new Placement(x, y, CurrentVersion)));
            }
            catch
            {
                // Placement persistence is best-effort.
            }
        }
    }

    private sealed record Placement(int X, int Y, int Version);

    /// <summary>Header and lazily built details for one transcript turn.</summary>
    private sealed class TurnVisual
    {
        public required Button Header { get; init; }
        public required TextBlock Chevron { get; init; }
        public required TextBlock Question { get; init; }
        public required StackPanel Details { get; init; }
        public bool DetailsBuilt { get; set; }
    }
}
