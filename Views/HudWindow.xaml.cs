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

    private DroidEngine? _engine;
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
        CancelButton.Click += (_, _) => CancelRun();
        CopyButton.Click += OnCopyClick;
        OpenFileButton.Click += OnOpenFileClick;

        Loaded += OnLoaded;
        Activated += OnHudActivated;

        AnswerTextBlock.Document = MarkdownRenderer.Render(
            "The answer streams here while Droid works.",
            (Brush)FindResource("DimBrush"));
        SetStatus("Ready · Ctrl+Enter to ask", dim: true);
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
        if (_running)
            return;

        try
        {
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

            if (!_attachmentGate.IsCurrent(version) || _running)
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
        if (!_attachmentGate.IsCurrent(version) || _running)
            return;

        if (result.Success && result.Image is { } attached)
        {
            // Load the preview off-thread too; BitmapImage creation from a frozen
            // stream is background-safe once we set OnLoad + Freeze.
            var preview = await Task.Run(() =>
                LoadPreview(path, attached.PixelWidth, attached.PixelHeight));
            if (!_attachmentGate.IsCurrent(version) || _running)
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
        if (!_running)
            AskButton.IsEnabled = true;
    }

    private void FinishAttachment(int version)
    {
        if (!_attachmentGate.IsCurrent(version))
            return;

        _attachmentLoading = false;
        if (!_running)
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
        if (_running || _attachmentLoading)
        {
            if (_attachmentLoading)
                SetStatus("Still attaching image…", dim: true);
            return;
        }

        _currentPrompt = Composer.Text.Trim();

        if (_currentPrompt.Length == 0 && _attachedImage is null)
        {
            NudgeComposer();
            return;
        }

        StartRun();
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

    private void StartRun()
    {
        // An attachment that is still loading must not be allowed to arrive
        // after this run has captured its image list.
        _attachmentGate.Next();
        _attachmentLoading = false;
        _running = true;
        _lastTokenSummary = null;
        _activityLabel = "Starting Droid…";
        _answerBuilder.Clear();
        _pendingDeltas.Clear();
        _pendingThinking.Clear();
        _pendingToolOutput.Clear();
        _activityHistory.Clear();
        ActivityTextBlock.Text = string.Empty;
        ThinkingTextBlock.Text = string.Empty;
        ToolOutputTextBlock.Text = string.Empty;
        ActivityExpander.Visibility = Visibility.Collapsed;

        AskButton.IsEnabled = false;
        GearButton.IsEnabled = false;
        Composer.IsEnabled = false;

        AnswerTextBlock.Document = MarkdownRenderer.Render(string.Empty, null);
        CopyButton.Visibility = Visibility.Collapsed;
        OpenFileButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;

        StartPulse();
        StartElapsedTimer();
        StartStreamTimer();

        var images = _attachedImage is null
            ? Array.Empty<AttachedImage>()
            : new[] { _attachedImage };

        var engine = new DroidEngine();
        _engine = engine;

        // Engine events fire on background threads; everything UI goes
        // through the dispatcher.
        engine.Activity += label => Dispatcher.BeginInvoke(() => AddActivity(label));
        engine.TextDelta += text => _pendingDeltas.Append(text);
        engine.ThinkingDelta += text => _pendingThinking.Append(text);
        engine.ToolOutput += text => _pendingToolOutput.Append(text);
        engine.TokensChanged += usage => Dispatcher.BeginInvoke(() => _lastTokenSummary = usage.Summary);
        engine.Completed += result => Dispatcher.BeginInvoke(() => FinalizeRun(result));
        engine.Failed += message => Dispatcher.BeginInvoke(() => OnEngineFailed(message));

        _ = engine.RunAsync(new DroidRunRequest
        {
            Prompt = _currentPrompt,
            Images = images,
            Settings = _settings,
        });

        ReconcileScreenShield();
    }

    private void FinalizeRun(DroidRunResult result)
    {
        StopStreamTimer();
        FlushPendingDeltas();
        RemoveScreenShield();
        StopPulse();
        StopElapsedTimer();
        CancelButton.Visibility = Visibility.Collapsed;

        var hasAnswer = !string.IsNullOrWhiteSpace(result.Text);
        CopyButton.Visibility = hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        OpenFileButton.Visibility = result.ArchivePath is null
            ? Visibility.Collapsed
            : Visibility.Visible;

        var usage = result.TokenUsage?.Summary is { } summary ? $" · {summary}" : "";
        if (!hasAnswer)
        {
            SetStatus("Turn ended with no text answer", dim: false);
        }
        else if (result.ArchivePath is null)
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

        EndRun();
    }

    private void OnEngineFailed(string message)
    {
        StopStreamTimer();
        FlushPendingDeltas();
        RemoveScreenShield();
        StopPulse();
        StopElapsedTimer();
        CancelButton.Visibility = Visibility.Collapsed;
        SetStatus(message, dim: false);

        if (_pill is { IsVisible: true })
            _pill.SetText(message);

        ActivityExpander.IsExpanded = false;
        EndRun();
    }

    private string AnswerText() => _answerBuilder.ToString();

    private void EndRun()
    {
        _running = false;
        _engine?.Dispose();
        _engine = null;
        AskButton.IsEnabled = true;
        GearButton.IsEnabled = true;
        CancelButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Collapsed;
        Composer.IsEnabled = true;
        Composer.Focus();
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

    /// <summary>
    /// Aborts a running turn before the ten-minute timeout. The engine cancels
    /// its timeout guards and kills the CLI process tree, then reports
    /// “Cancelled” through the usual Failed path — no orphaned process, and
    /// the status reads as an action rather than a crash.
    /// </summary>
    private void CancelRun()
    {
        if (!_running)
            return;

        _activityLabel = "Cancelling…";
        CancelButton.IsEnabled = false;
        _engine?.Cancel();
    }

    /// <summary>
    /// Tears down the engine so a quit mid-run kills its child process tree.
    /// Called by <see cref="App.OnExit"/> because ShutdownMode=OnExplicitShutdown
    /// doesn't give the window a chance to dispose otherwise.
    /// </summary>
    internal void Shutdown()
    {
        RemoveScreenShield();
        _engine?.Dispose();
        _engine = null;
        _pill?.Close();
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var answer = AnswerText();
        if (answer.Length > 0)
            Clipboard.SetText(answer);
    }

    private void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var path = AnswerArchive.LastSavedFile;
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

        _settings.DroidPath = loaded.DroidPath;
        _settings.Model = loaded.Model;
        _settings.Reasoning = loaded.Reasoning;
        _settings.Autonomy = loaded.Autonomy;
        _settings.WorkingDirectory = loaded.WorkingDirectory;
        _settings.ArchiveFolder = loaded.ArchiveFolder;
        _settings.Shield = loaded.Shield;
        _settings.Topmost = loaded.Topmost;

        Topmost = _settings.Topmost;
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
        AnswerTextBlock.Document = MarkdownRenderer.Render(
            _answerBuilder.ToString(),
            dim ? (Brush)FindResource("DimBrush") : (Brush)FindResource("TextBrush"));
        AnswerTextBlock.ScrollToEnd();
    }
}
