using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using AskDroid.Services;

namespace AskDroid.Views;

public partial class HudWindow : Window
{
    private static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    private readonly AppSettings _settings;

    private DroidEngine? _engine;
    private bool _running;
    private string _currentPrompt = string.Empty;
    private AttachedImage? _attachedImage;
    private string _activityLabel = "Ready";
    private string? _lastTokenSummary;

    private PillWindow? _pill;
    private Storyboard? _pulse;
    private DispatcherTimer? _elapsedTimer;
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
        GearButton.Click += (_, _) => OpenSettings();
        AskButton.Click += OnAskButtonClick;
        CopyButton.Click += OnCopyClick;
        OpenFileButton.Click += OnOpenFileClick;

        Loaded += OnLoaded;
        Activated += OnHudActivated;

        AnswerTextBlock.Foreground = (Brush)FindResource("DimBrush");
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

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Clipboard.ContainsImage())
        {
            var bitmap = Clipboard.GetImage();
            var attached = AttachedImage.FromBitmapSource(bitmap);
            if (attached is not null)
            {
                _attachedImage = attached;
                SetImagePreview(bitmap);
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            OnAskButtonClick(this, new RoutedEventArgs());
        }
    }

    private void OnComposerDrop(object? sender, DragEventArgs e)
    {
        if (TryGetFirstImagePath(e) is not { } path)
            return;

        var attached = AttachedImage.FromFile(path);
        if (attached is null)
        {
            SetStatus("That file is not a supported image", dim: false);
            return;
        }

        _attachedImage = attached;

        // Load the whole file so the preview never locks the source path.
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.UriSource = new Uri(path, UriKind.Absolute);
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.EndInit();
        preview.Freeze();

        SetImagePreview(preview);
    }

    private void OnWindowDrop(object? sender, DragEventArgs e) => OnComposerDrop(sender, e);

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
        _attachedImage = null;
        PreviewImage.Source = null;
        PreviewBorder.Visibility = Visibility.Collapsed;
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
        if (_running)
            return;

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
        _running = true;
        _lastTokenSummary = null;
        _activityLabel = "Starting Droid…";

        AskButton.IsEnabled = false;
        GearButton.IsEnabled = false;
        Composer.IsEnabled = false;

        AnswerTextBlock.Inlines.Clear();
        CopyButton.Visibility = Visibility.Collapsed;
        OpenFileButton.Visibility = Visibility.Collapsed;

        StartPulse();
        StartElapsedTimer();

        var images = _attachedImage is null
            ? Array.Empty<AttachedImage>()
            : new[] { _attachedImage };

        var engine = new DroidEngine();
        _engine = engine;

        // Engine events fire on background threads; everything UI goes
        // through the dispatcher.
        engine.Activity += label => Dispatcher.BeginInvoke(() => _activityLabel = label);
        engine.TextDelta += text => Dispatcher.BeginInvoke(() => AppendAnswerText(text, dim: false));
        engine.TokensChanged += usage => Dispatcher.BeginInvoke(() => _lastTokenSummary = usage.Summary);
        engine.Completed += result => Dispatcher.BeginInvoke(() => FinalizeRun(result));
        engine.Failed += message => Dispatcher.BeginInvoke(() => OnEngineFailed(message));

        _ = engine.RunAsync(new DroidRunRequest
        {
            Prompt = _currentPrompt,
            Images = images,
            Settings = _settings,
        });

        ApplyScreenShieldIfEnabled();
    }

    private void FinalizeRun(DroidRunResult result)
    {
        StopPulse();
        StopElapsedTimer();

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
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · not saved", dim: false);
        }
        else
        {
            SetStatus($"Done in {result.DurationSeconds:F1}s{usage} · saved", dim: true);
        }

        if (_pill is { IsVisible: true })
            _pill.SetText($"Done · {result.DurationSeconds:F1}s");

        EndRun();
    }

    private void OnEngineFailed(string message)
    {
        StopPulse();
        StopElapsedTimer();
        SetStatus(message, dim: false);

        if (_pill is { IsVisible: true })
            _pill.SetText("Failed");

        EndRun();
    }

    private string AnswerText() =>
        string.Concat(AnswerTextBlock.Inlines.OfType<Run>().Select(run => run.Text));

    private void EndRun()
    {
        _running = false;
        _engine?.Dispose();
        _engine = null;
        AskButton.IsEnabled = true;
        GearButton.IsEnabled = true;
        Composer.IsEnabled = true;
        Composer.Focus();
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
        Hide();

        var pill = EnsurePill();
        pill.Show();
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
        ApplyScreenShieldIfEnabled();
        Show();
        Activate();
    }

    // ── Settings window ─────────────────────────────────────────────────

    private void OpenSettings()
    {
        var settings = new SettingsWindow { Owner = this };
        settings.ShowDialog();

        ReloadSettings();
        ApplyScreenShieldIfEnabled();
        SetStatus("Ready", dim: true);
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ReloadSettings()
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

    private void ApplyScreenShieldIfEnabled()
    {
        if (!_settings.Shield)
            return;

        ScreenShield.Apply(new WindowInteropHelper(this).EnsureHandle(), ScreenShield.WDA_EXCLUDEFROMCAPTURE);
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
        var shielded = _settings.Shield ? " · shielded" : string.Empty;
        SetStatus($"{_activityLabel} · {elapsed:F1}s{tokens}{shielded}", dim: true);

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
        AnswerTextBlock.Inlines.Add(new Run(text)
        {
            Foreground = dim
                ? (Brush)FindResource("DimBrush")
                : (Brush)FindResource("TextBrush"),
        });
    }
}
