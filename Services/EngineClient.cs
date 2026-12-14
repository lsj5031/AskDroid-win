using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AskDroid.Services;

internal enum EngineKind
{
    Pi,
    Droid,
}

internal static class EngineKindExtensions
{
    public static string DisplayName(this EngineKind engine) => engine == EngineKind.Pi ? "Pi" : "Droid";
    public static string BinaryName(this EngineKind engine) => engine == EngineKind.Pi ? "pi" : "droid";

    public static EngineKind Parse(string? value) =>
        string.Equals(value, "droid", StringComparison.OrdinalIgnoreCase)
            ? EngineKind.Droid
            : EngineKind.Pi;
}

internal sealed record EngineRequest(
    string Prompt,
    IReadOnlyList<AttachedImage> Images,
    AppSettings Settings);

internal enum EngineTurnStatus
{
    Completed,
    Failed,
    Interrupted,
}

internal sealed record EngineResult(
    EngineTurnStatus Status,
    string Text,
    string? Model,
    double DurationSeconds,
    TokenUsage? TokenUsage,
    string? Error = null);

internal sealed record ContextStats(int Used, int Limit)
{
    public string Label => $"ctx {Compact(Used)} / {Compact(Limit)}";

    private static string Compact(int value) => value switch
    {
        < 1_000 => value.ToString(),
        < 100_000 => $"{value / 1_000.0:0.0}k",
        _ => $"{value / 1_000}k",
    };
}

internal abstract record EngineSignal
{
    public sealed record Activity(Guid TurnId, string Text) : EngineSignal;
    public sealed record TextDelta(Guid TurnId, string Text) : EngineSignal;
    public sealed record Thinking(Guid TurnId, string Text) : EngineSignal;
    public sealed record Log(Guid TurnId, string Text) : EngineSignal;
    public sealed record ContextChanged(ContextStats Stats) : EngineSignal;
    public sealed record QueueChanged(IReadOnlyList<string> Messages) : EngineSignal;
    public sealed record SteerAccepted : EngineSignal;
    public sealed record SessionTitle(string Title) : EngineSignal;
    public sealed record SessionEnded(string? Reason) : EngineSignal;
}

internal interface IEngineClient : IAsyncDisposable
{
    EngineKind Kind { get; }
    bool SteersOnWire { get; }
    bool IsRunning { get; }
    event Action<EngineSignal>? Signal;

    Task BeginAsync(AppSettings settings);
    Task ResumeAsync(SessionSummary session, AppSettings settings);
    Task<EngineResult> SendAsync(EngineRequest request, Guid turnId);
    Task InterruptAsync();
    Task QueueAsync(EngineRequest request);
    Task SetNameAsync(string name);
    Task ResetAsync();
    Task CloseAsync();
}

internal enum EngineRequestKind
{
    Initialize,
    UserMessage,
    Interrupt,
    ContextStats,
    CloseSession,
    Steer,
}

/// <summary>
/// Owns one long-lived JSON-lines CLI process. Process state and turn state are
/// intentionally separate: completing or interrupting a turn never closes the process.
/// </summary>
internal abstract class JsonLineEngineClient : IEngineClient
{
    private sealed class TurnContext
    {
        public required Guid Id { get; init; }
        public required EngineRequest Request { get; init; }
        public Stopwatch Stopwatch { get; } = Stopwatch.StartNew();
        public double? ReportedDurationSeconds { get; set; }
        public StringBuilder Answer { get; } = new();
        public TokenUsage? Usage { get; set; }
        public string? Error { get; set; }
        public TaskCompletionSource<EngineTurnStatus> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, EngineRequestKind> _pendingRequests = new();
    private Process? _process;
    private CancellationTokenSource? _processLifetime;
    private TaskCompletionSource<bool> _ready = NewCompletionSource();
    private TurnContext? _turn;
    private AppSettings? _settings;
    private int _nextRequestId;
    private string? _model;
    private bool _closing;
    private SessionSummary? _startupSession;

    public abstract EngineKind Kind { get; }
    public virtual bool SteersOnWire => false;
    protected virtual bool StartsReady => false;

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
                return _turn is not null;
        }
    }

    public event Action<EngineSignal>? Signal;

    public Task BeginAsync(AppSettings settings) => BeginCoreAsync(settings, null);

    public async Task ResumeAsync(SessionSummary session, AppSettings settings)
    {
        if (session.Engine != Kind)
            throw new InvalidOperationException($"That session belongs to {session.Engine.DisplayName()}, not {Kind.DisplayName()}.");
        if (!session.IsAvailable)
            throw new InvalidOperationException("That session's working directory or session file is no longer available.");

        await BeginCoreAsync(settings, session).ConfigureAwait(false);
        try
        {
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(false);
        }
        catch
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await CloseProcessAsync(notify: false).ConfigureAwait(false);
            }
            finally
            {
                _lifecycleLock.Release();
            }
            throw;
        }
    }

    private async Task BeginCoreAsync(AppSettings settings, SessionSummary? startupSession)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseProcessAsync(notify: false).ConfigureAwait(false);

            var executable = BinaryDiscovery.Resolve(Kind, OverridePath(settings));
            if (executable is null)
                throw new InvalidOperationException(
                    $"{Kind.DisplayName()} was not found. Install the CLI or set its path in Settings.");

            var workingDirectory = startupSession?.WorkingDirectory ?? settings.ResolvedWorkingDirectory;
            if (startupSession is null)
                Directory.CreateDirectory(workingDirectory);
            else if (!Directory.Exists(workingDirectory))
                throw new DirectoryNotFoundException($"The session workspace no longer exists: {workingDirectory}");
            _settings = settings;
            _startupSession = startupSession;
            _model = string.IsNullOrWhiteSpace(settings.Model) ? null : settings.Model.Trim();
            _nextRequestId = 0;
            _pendingRequests.Clear();
            _ready = NewCompletionSource();
            if (StartsReady)
                _ready.TrySetResult(true);
            _closing = false;

            var info = WindowsProcessStartInfo.Create(
                executable,
                Arguments(settings),
                workingDirectory);
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            if (!process.Start())
                throw new InvalidOperationException($"Could not launch {Kind.DisplayName()}.");

            _process = process;
            _processLifetime = new CancellationTokenSource();
            _ = ReadLinesAsync(process.StandardOutput, isError: false, _processLifetime.Token);
            _ = ReadLinesAsync(process.StandardError, isError: true, _processLifetime.Token);
            _ = WatchExitAsync(process);
            await InitializeAsync().ConfigureAwait(false);
        }
        catch
        {
            await CloseProcessAsync(notify: false).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<EngineResult> SendAsync(EngineRequest request, Guid turnId)
    {
        await EnsureSessionAsync(request.Settings).ConfigureAwait(false);

        var turn = new TurnContext { Id = turnId, Request = request };
        lock (_stateLock)
        {
            if (_turn is not null)
                throw new InvalidOperationException("An engine turn is already running.");
            _turn = turn;
        }

        Emit(new EngineSignal.Activity(turnId, $"Opening a {Kind.DisplayName()} session…"));
        try
        {
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            await SendPromptAsync(request, turnId).ConfigureAwait(false);
            var status = await turn.Completion.Task.ConfigureAwait(false);
            try { await RequestContextStatsAsync().ConfigureAwait(false); } catch { }
            return Snapshot(turn, status);
        }
        catch (TimeoutException)
        {
            turn.Error ??= $"{Kind.DisplayName()} did not start a session in time.";
            await AbortWireAsync().ConfigureAwait(false);
            FinishTurn(turn, EngineTurnStatus.Failed);
            return Snapshot(turn, EngineTurnStatus.Failed);
        }
        catch (Exception ex)
        {
            turn.Error ??= ex.Message;
            FinishTurn(turn, EngineTurnStatus.Failed);
            return Snapshot(turn, EngineTurnStatus.Failed);
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_turn, turn))
                    _turn = null;
            }
        }
    }

    public async Task InterruptAsync()
    {
        TurnContext? turn;
        lock (_stateLock)
            turn = _turn;
        if (turn is null)
            return;

        await AbortWireAsync().ConfigureAwait(false);
        FinishTurn(turn, EngineTurnStatus.Interrupted);
    }

    public virtual Task QueueAsync(EngineRequest request) =>
        throw new NotSupportedException($"{Kind.DisplayName()} does not support wire steering.");

    public virtual Task SetNameAsync(string name) => Task.CompletedTask;

    public abstract Task ResetAsync();

    public async Task CloseAsync()
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            try { await BeforeCloseAsync().ConfigureAwait(false); } catch { }
            await CloseProcessAsync(notify: true).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    protected AppSettings CurrentSettings =>
        _settings ?? throw new InvalidOperationException("The engine session has not started.");

    protected SessionSummary? StartupSession => _startupSession;

    protected string? CurrentModel
    {
        get => _model;
        set => _model = value;
    }

    protected Guid? CurrentTurnId
    {
        get
        {
            lock (_stateLock)
                return _turn?.Id;
        }
    }

    protected abstract string OverridePath(AppSettings settings);
    protected abstract IReadOnlyList<string> Arguments(AppSettings settings);
    protected abstract Task InitializeAsync();
    protected abstract Task SendPromptAsync(EngineRequest request, Guid turnId);
    protected abstract Task HandleJsonAsync(JsonElement root);
    protected abstract Task AbortWireAsync();
    protected virtual Task RequestContextStatsAsync() => Task.CompletedTask;
    protected virtual Task BeforeCloseAsync() => Task.CompletedTask;

    protected string RegisterRequest(EngineRequestKind kind)
    {
        var id = Interlocked.Increment(ref _nextRequestId).ToString();
        _pendingRequests[id] = kind;
        return id;
    }

    protected bool TryTakeRequest(string id, out EngineRequestKind kind) =>
        _pendingRequests.TryRemove(id, out kind);

    protected void MarkReady() => _ready.TrySetResult(true);

    protected void FailReady(string message) =>
        _ready.TrySetException(new InvalidOperationException(message));

    protected void Emit(EngineSignal signal) => Signal?.Invoke(signal);

    protected void EmitActivity(string text)
    {
        if (CurrentTurnId is { } id)
            Emit(new EngineSignal.Activity(id, text));
    }

    protected void EmitLog(string text)
    {
        if (CurrentTurnId is { } id)
            Emit(new EngineSignal.Log(id, text));
    }

    protected void AppendText(string text)
    {
        TurnContext? turn;
        lock (_stateLock)
        {
            turn = _turn;
            if (turn?.Completion.Task.IsCompleted == false)
                turn.Answer.Append(text);
            else
                turn = null;
        }
        if (turn is not null)
            Emit(new EngineSignal.TextDelta(turn.Id, text));
    }

    protected void EmitThinking(string text)
    {
        if (CurrentTurnId is { } id)
            Emit(new EngineSignal.Thinking(id, text));
    }

    protected void SetUsage(TokenUsage usage)
    {
        lock (_stateLock)
        {
            if (_turn is { } turn)
                turn.Usage = usage;
        }
    }

    protected void MarkError(string message)
    {
        lock (_stateLock)
        {
            if (_turn is { } turn)
                turn.Error ??= message;
        }
    }

    protected string? CurrentError()
    {
        lock (_stateLock)
            return _turn?.Error;
    }

    protected void CompleteTurn(double? durationMs = null, TokenUsage? usage = null)
    {
        TurnContext? turn;
        lock (_stateLock)
        {
            turn = _turn;
            if (turn is not null)
            {
                if (usage is not null)
                    turn.Usage = usage;
            }
        }
        if (turn is not null)
            FinishTurn(turn, EngineTurnStatus.Completed, durationMs);
    }

    protected void FailTurn(string? fallback = null)
    {
        TurnContext? turn;
        lock (_stateLock)
        {
            turn = _turn;
            if (turn is not null && turn.Error is null)
                turn.Error = fallback ?? $"{Kind.DisplayName()} reported the turn failed.";
        }
        if (turn is not null)
            FinishTurn(turn, EngineTurnStatus.Failed);
    }

    protected async Task WriteJsonAsync(object payload)
    {
        var line = JsonSerializer.Serialize(payload);
        await WriteLineAsync(line).ConfigureAwait(false);
    }

    protected async Task WriteLineAsync(string line)
    {
        var process = _process;
        if (process is null || process.HasExited)
            throw new InvalidOperationException($"The {Kind.DisplayName()} session is not running.");

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    protected async Task RestartAsync()
    {
        var settings = CurrentSettings;
        await BeginAsync(settings).ConfigureAwait(false);
    }

    private async Task EnsureSessionAsync(AppSettings settings)
    {
        var process = _process;
        if (process is not null && !process.HasExited)
            return;
        await BeginAsync(settings).ConfigureAwait(false);
    }

    private async Task ReadLinesAsync(StreamReader reader, bool isError, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested &&
                   await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                if (isError)
                {
                    EmitLog(line);
                    if (IsAuthenticationError(line))
                    {
                        MarkError($"{Kind.DisplayName()} is not authenticated. Run `{Kind.BinaryName()}` in a terminal and sign in.");
                        FailTurn();
                    }
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                        await HandleJsonAsync(document.RootElement.Clone()).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    // CLI diagnostics can appear on stdout; only JSON lines are protocol traffic.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }

    private async Task WatchExitAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch
        {
        }

        var isCurrent = ReferenceEquals(_process, process);
        var expected = _closing || !isCurrent;
        var exitCode = 0;
        try { exitCode = process.ExitCode; } catch { }

        // Close/restart detaches the old process before killing it. Its exit
        // watcher may finish after a replacement starts; never let that stale
        // watcher fail the replacement's readiness gate or active turn.
        if (!isCurrent)
            return;
        _process = null;

        TurnContext? turn;
        lock (_stateLock)
            turn = _turn;
        if (turn is not null && !turn.Completion.Task.IsCompleted)
        {
            // Name the engine as the cause: this is not a normal failed turn,
            // so the message must not look like one.
            turn.Error ??= exitCode == 0
                ? $"The {Kind.DisplayName()} engine stopped before it answered. Ask again to restart it."
                : $"The {Kind.DisplayName()} engine stopped before it answered (exit code {exitCode}). " +
                  "Check the engine path and sign-in in Settings.";
            FinishTurn(turn, EngineTurnStatus.Failed);
        }

        _ready.TrySetException(new InvalidOperationException(
            exitCode == 0
                ? $"The {Kind.DisplayName()} process exited."
                : $"{Kind.DisplayName()} exited with code {exitCode}."));

        Emit(new EngineSignal.SessionEnded(expected ? null : $"The {Kind.DisplayName()} process exited."));
    }

    private async Task CloseProcessAsync(bool notify)
    {
        _closing = true;
        _processLifetime?.Cancel();
        _processLifetime?.Dispose();
        _processLifetime = null;

        var process = _process;
        _process = null;
        if (process is not null)
        {
            try { process.StandardInput.Close(); } catch { }
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            process.Dispose();
        }

        TurnContext? turn;
        lock (_stateLock)
        {
            turn = _turn;
            _turn = null;
        }
        if (turn is not null)
        {
            turn.Error ??= "Session closed.";
            FinishTurn(turn, EngineTurnStatus.Failed);
        }
        if (notify)
            Emit(new EngineSignal.SessionEnded(null));
    }

    private static TaskCompletionSource<bool> NewCompletionSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private EngineResult Snapshot(TurnContext turn, EngineTurnStatus status) =>
        new(
            status,
            turn.Answer.ToString(),
            CurrentModel,
            turn.ReportedDurationSeconds ?? turn.Stopwatch.Elapsed.TotalSeconds,
            turn.Usage,
            turn.Error);

    private void FinishTurn(TurnContext turn, EngineTurnStatus status, double? durationMs = null)
    {
        if (durationMs is { } ms)
            turn.ReportedDurationSeconds = ms / 1000.0;
        turn.Completion.TrySetResult(status);
    }

    protected virtual bool IsAuthenticationError(string line) =>
        line.Contains("not authenticated", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("invalid api key", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("missing api key", StringComparison.OrdinalIgnoreCase);
}

internal static class WindowsProcessStartInfo
{
    public static ProcessStartInfo Create(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory)
    {
        var isCommandShim = Path.GetExtension(executable) is ".cmd" or ".bat";
        var info = new ProcessStartInfo
        {
            FileName = isCommandShim
                ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe"
                : executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        if (isCommandShim)
        {
            var command = string.Join(" ", new[] { executable }.Concat(arguments).Select(Quote));
            // cmd.exe requires the executable's quote to be nested inside the
            // /c command quote. ArgumentList escapes that quote as a literal
            // backslash-quote, so command shims must use the raw Arguments form.
            info.Arguments = $"/d /s /c \"{command}\"";
        }
        else
        {
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);
        }

        var extras = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "mise", "shims"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        };
        info.Environment["PATH"] = string.Join(';', extras.Append(
            Environment.GetEnvironmentVariable("PATH") ?? string.Empty));
        return info;
    }

    private static string Quote(string value) =>
        "\"" + value.Replace("\"", "\"\"") + "\"";
}
