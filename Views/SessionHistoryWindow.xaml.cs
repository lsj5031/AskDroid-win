using System.IO;
using System.Windows;
using System.Windows.Input;
using AskDroid.Services;

namespace AskDroid.Views;

public partial class SessionHistoryWindow : Window
{
    private readonly EngineKind _engine;
    private readonly string _workspace;
    private readonly Func<bool, CancellationToken, Task<IReadOnlyList<SessionSummary>>> _load;
    private CancellationTokenSource? _loadCancellation;

    internal SessionSummary? SelectedSession { get; private set; }

    internal SessionHistoryWindow(AppSettings settings)
        : this(
            settings.SelectedEngine,
            settings.ResolvedWorkingDirectory,
            (all, token) => new SessionHistory().DiscoverAsync(
                settings.SelectedEngine,
                settings.ResolvedWorkingDirectory,
                all,
                token))
    {
    }

    internal SessionHistoryWindow(
        EngineKind engine,
        string workspace,
        Func<bool, CancellationToken, Task<IReadOnlyList<SessionSummary>>> load)
    {
        InitializeComponent();
        _engine = engine;
        _workspace = workspace;
        _load = load;

        HeadingTextBlock.Text = $"Past {engine.DisplayName()} sessions";
        WorkspaceTextBlock.Text = workspace;
        CloseButton.Click += (_, _) => CloseWithoutSelection();
        CancelButton.Click += (_, _) => CloseWithoutSelection();
        ContinueButton.Click += (_, _) => ContinueSelection();
        RefreshButton.Click += async (_, _) => await ReloadAsync();
        RetryLoadButton.Click += async (_, _) => await ReloadAsync();
        ShowAllWorkspacesButton.Click += async (_, _) =>
        {
            AllWorkspacesCheckBox.IsChecked = true;
            await ReloadAsync();
        };
        AllWorkspacesCheckBox.Click += async (_, _) => await ReloadAsync();
        SessionsList.SelectionChanged += (_, _) => UpdateSelection();
        SessionsList.MouseDoubleClick += (_, _) => ContinueSelection();
        KeyDown += OnKeyDown;
        Loaded += async (_, _) => await ReloadAsync();
        Closed += (_, _) => _loadCancellation?.Cancel();
    }

    private async Task ReloadAsync()
    {
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var token = _loadCancellation.Token;

        SessionsList.ItemsSource = null;
        ContinueButton.IsEnabled = false;
        SelectionDetailTextBlock.Text = string.Empty;
        RefreshButton.IsEnabled = false;
        AllWorkspacesCheckBox.IsEnabled = false;
        ShowState("Loading sessions…", "\uE895", retry: false);
        try
        {
            var sessions = await _load(AllWorkspacesCheckBox.IsChecked == true, token);
            if (token.IsCancellationRequested)
                return;
            var items = sessions.Select(session => new SessionListItem(session, _workspace)).ToArray();
            SessionsList.ItemsSource = items;
            if (sessions.Count == 0)
            {
                var scope = AllWorkspacesCheckBox.IsChecked == true ? "any workspace" : "this workspace";
                ShowState(
                    $"No saved { _engine.DisplayName() } sessions in {scope}.",
                    "\uE81C",
                    retry: false,
                    offerAllWorkspaces: AllWorkspacesCheckBox.IsChecked != true);
            }
            else
            {
                StatePanel.Visibility = Visibility.Collapsed;
                SessionsList.SelectedItem = items.FirstOrDefault(item => item.IsAvailable);
                SessionsList.Focus();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ShowState($"Sessions could not be loaded.\n{ex.Message}", "\uEA39", retry: true);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                RefreshButton.IsEnabled = true;
                AllWorkspacesCheckBox.IsEnabled = true;
            }
        }
    }

    private void ShowState(string text, string glyph, bool retry, bool offerAllWorkspaces = false)
    {
        StateTextBlock.Text = text;
        StateGlyph.Text = glyph;
        RetryLoadButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        ShowAllWorkspacesButton.Visibility = offerAllWorkspaces ? Visibility.Visible : Visibility.Collapsed;
        StatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateSelection()
    {
        if (SessionsList.SelectedItem is not SessionListItem item)
        {
            ContinueButton.IsEnabled = false;
            SelectionDetailTextBlock.Text = string.Empty;
            return;
        }

        ContinueButton.IsEnabled = item.IsAvailable;
        var folder = FolderName(item.Session.WorkingDirectory);
        SelectionDetailTextBlock.Text = item.IsAvailable
            ? item.Session.IsInWorkspace(_workspace)
                ? $"Continue in {folder}"
                : $"Switch context to {folder}"
            : "Session workspace is no longer available";
        // The leaf folder stays readable in the footer; the full path is on hover.
        SelectionDetailTextBlock.ToolTip = item.Session.WorkingDirectory;
    }

    private static string FolderName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private void ContinueSelection()
    {
        if (SessionsList.SelectedItem is not SessionListItem { IsAvailable: true } item)
            return;
        SelectedSession = item.Session;
        DialogResult = true;
    }

    private void CloseWithoutSelection()
    {
        SelectedSession = null;
        DialogResult = false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithoutSelection();
        }
        else if (e.Key == Key.Enter && SessionsList.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            ContinueSelection();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || CloseButton.IsMouseOver)
            return;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    internal sealed class SessionListItem
    {
        public SessionListItem(SessionSummary session, string workspace)
        {
            Session = session;
            Title = session.Title;
            IsAvailable = session.IsAvailable;
            ActivityLabel = FormatActivity(session.LastActivity, DateTimeOffset.Now);
            var messageLabel = session.MessageCount == 1 ? "1 message" : $"{session.MessageCount} messages";
            SummaryLine = string.IsNullOrWhiteSpace(session.FirstPrompt) ||
                          string.Equals(session.FirstPrompt, session.Title, StringComparison.Ordinal)
                ? messageLabel
                : $"{messageLabel} · {session.FirstPrompt}";
            WorkspaceLine = session.IsInWorkspace(workspace)
                ? "This workspace"
                : session.WorkingDirectory;
            AvailabilityLine = session.IsAvailable
                ? string.Empty
                : "Workspace no longer available";
        }

        public SessionSummary Session { get; }
        public string Title { get; }
        public string SummaryLine { get; }
        public string WorkspaceLine { get; }
        public string ActivityLabel { get; }
        public string AvailabilityLine { get; }
        public bool IsAvailable { get; }
    }

    internal static string FormatActivity(DateTimeOffset activity, DateTimeOffset now)
    {
        var local = activity.ToLocalTime();
        var localNow = now.ToLocalTime();
        if (local.Date == localNow.Date)
            return local.ToString("h:mm tt");
        if (local.Date == localNow.Date.AddDays(-1))
            return "Yesterday";
        return local.Year == localNow.Year
            ? local.ToString("d MMM")
            : local.ToString("d MMM yyyy");
    }
}
