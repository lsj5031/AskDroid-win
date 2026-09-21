using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AskDroid.Services;

internal sealed record TokenUsage(int? InputTokens, int? OutputTokens)
{
    public string? Summary =>
        (InputTokens, OutputTokens) switch
        {
            ({ } input, { } output) => $"{Compact(input)} in · {Compact(output)} out",
            ({ } input, null) => $"{Compact(input)} in",
            (null, { } output) => $"{Compact(output)} out",
            _ => null,
        };

    private static string Compact(int value) =>
        value >= 1000 ? $"{value / 1000.0:0.#}k" : value.ToString();
}

internal sealed record DroidRunRequest
{
    public string Prompt { get; init; } = string.Empty;
    public IReadOnlyList<AttachedImage> Images { get; init; } = Array.Empty<AttachedImage>();
    public AppSettings Settings { get; init; } = new();
}

internal sealed record DroidRunResult
{
    public string Text { get; init; } = string.Empty;
    public string? Model { get; init; }
    public double DurationSeconds { get; init; }
    public TokenUsage? TokenUsage { get; init; }
    public string? ArchivePath { get; init; }
}

/// <summary>
/// Talks to the droid CLI over its stream-jsonrpc protocol, mirroring
/// DroidEngine.swift from the original AskDroid:
/// droid.initialize_session → droid.add_user_message (with base64 images)
/// → session notifications → agent_turn_completed.
/// Permission prompts are auto-declined; there is no interactive surface.
/// </summary>
internal sealed class DroidEngine : IDisposable
{
    private const int InitializeTimeoutSeconds = 25;
    private const int TurnTimeoutSeconds = 600;

    private readonly object _stateLock = new();
    private readonly object _writeLock = new();

    private DroidRunRequest _request = new();
    private Process? _process;
    private CancellationTokenSource? _timeouts;
    private readonly Stopwatch _stopwatch = new();

    private readonly StringBuilder _answerBuilder = new();
    private string? _model;
    private TokenUsage? _tokens;
    private string? _error; // first error wins, like the original
    private bool _initialized;
    private bool _finished;
    private bool _cancelled; // set by Cancel() so the HUD can show “Cancelled”

    /// <summary>Raised on background threads; marshal to the UI thread in handlers.</summary>
    public event Action<string>? Activity;
    public event Action<string>? TextDelta;
    public event Action<string>? ThinkingDelta;
    public event Action<string>? ToolOutput;
    public event Action<TokenUsage>? TokensChanged;
    public event Action<DroidRunResult>? Completed;
    public event Action<string>? Failed;

    public DroidEngine()
    {
    }

    internal DroidEngine(Process process)
    {
        _process = process;
    }

    public async Task RunAsync(DroidRunRequest request)
    {
        _request = request;

        var executable = BinaryDiscovery.Resolve(request.Settings.DroidPath);
        if (executable is null)
        {
            Failed?.Invoke("Droid was not found. Install the CLI or set its path in Settings.");
            return;
        }

        var workingDirectory = request.Settings.ResolvedWorkingDirectory;
        try
        {
            Directory.CreateDirectory(workingDirectory);
        }
        catch
        {
            // A bad cwd leaves the run to fail on droid's side with a real message.
        }

        var info = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add("--input-format");
        info.ArgumentList.Add("stream-jsonrpc");
        info.ArgumentList.Add("--output-format");
        info.ArgumentList.Add("stream-jsonrpc");
        AddOptionalArguments(info, request.Settings);

        try
        {
            _process = Process.Start(info);
            if (_process is null)
                throw new InvalidOperationException("Failed to spawn droid.");
        }
        catch (Exception ex)
        {
            Failed?.Invoke($"Could not launch droid: {ex.Message} — set the droid path in Settings");
            return;
        }

        _stopwatch.Start();
        Activity?.Invoke("Opening a Droid session…");

        SendRequest("1", "droid.initialize_session", InitializeParameters(request.Settings));

        _timeouts = new CancellationTokenSource();
        _ = GuardTimeoutAsync(_timeouts.Token, TimeSpan.FromSeconds(InitializeTimeoutSeconds),
            stalled: () => !_initialized,
            message: "Droid did not start a session in time.");
        _ = GuardTimeoutAsync(_timeouts.Token, TimeSpan.FromSeconds(TurnTimeoutSeconds),
            stalled: () => !_finished,
            message: "Droid did not finish in 10 minutes.");

        var stdoutTask = ReadStdoutAsync();
        var stderrTask = ReadStderrAsync();

        try
        {
            await _process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch
        {
            // The process was killed or was already gone.
        }

        var exitCode = 0;
        try
        {
            exitCode = _process.ExitCode;
        }
        catch
        {
            // Killed processes still expose an exit code; anything else is noise.
        }

        _timeouts.Cancel();
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        }
        catch
        {
            // Reader loops report their own failures.
        }

        string? failure = null;
        var shouldComplete = false;
        lock (_stateLock)
        {
            if (_finished)
                return;

            // Claim the terminal state before inspecting the exit result.
            // Cancel() cannot win after this point, so completion and cancel
            // cannot race into archival.
            _finished = true;
            if (_cancelled)
                failure = "Cancelled";
            else if (_error is { } error)
                failure = error;
            else if (exitCode != 0)
                failure = $"Droid exited with code {exitCode}.";
            else
                shouldComplete = true;
        }

        if (failure is not null)
        {
            Failed?.Invoke(failure);
            return;
        }

        if (shouldComplete)
            EmitCompletion(durationMsOverride: null);
    }

    // ── Output handling ──────────────────────────────────────────────────

    private async Task ReadStdoutAsync()
    {
        try
        {
            while (_process is not null &&
                   await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                HandleLine(line);

                lock (_stateLock)
                {
                    if (_finished)
                        return;
                }
            }
        }
        catch
        {
            // Pipe closed (e.g. the turn completed and the process was killed).
        }
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (_process is not null &&
                   await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (line.Contains("not authenticated", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("FACTORY_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_stateLock)
                    {
                        if (_error is null && !_finished)
                            _error = "Droid is not authenticated. Run `droid` in a terminal and sign in.";
                    }
                    TryKill();
                }
            }
        }
        catch
        {
            // Pipe closed; surfaced through the exit code.
        }
    }

    private void HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            var method = DroidProtocol.GetString(root, "method");

            // Permission prompts are auto-declined, like the original.
            if (method == "droid.request_permission" && DroidProtocol.TryGetId(root, out var permissionId))
            {
                SendResponse(permissionId, new Dictionary<string, object?>
                {
                    ["selectedOption"] = "cancel",
                });
                return;
            }

            if (method == "droid.ask_user" && DroidProtocol.TryGetId(root, out var askId))
            {
                SendResponse(askId, new Dictionary<string, object?>
                {
                    ["cancelled"] = true,
                    ["answers"] = Array.Empty<object>(),
                });
                return;
            }

            if (root.TryGetProperty("error", out var errorElement) &&
                errorElement.ValueKind == JsonValueKind.Object)
            {
                MarkError(DroidProtocol.GetString(errorElement, "message") ?? "Droid request failed.");
                return;
            }

            if (DroidProtocol.TryGetId(root, out var id) && id == "1")
            {
                lock (_stateLock)
                {
                    if (_initialized)
                        return;
                    _initialized = true;
                }

                if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
                    ExtractModel(result);

                Activity?.Invoke("Sending your question…");
                SendRequest("2", "droid.add_user_message", UserMessageParameters(_request));
                Activity?.Invoke("Waiting for Droid…");
                return;
            }

            if (DroidProtocol.TryGetId(root, out var secondId) && secondId == "2")
            {
                Activity?.Invoke("Droid is working…");
                return;
            }

            HandleNotification(root);
        }
        catch (JsonException)
        {
            // Not a JSON-RPC line; ignore.
        }
        catch
        {
            // Never let a protocol hiccup take the app down.
        }
    }

    internal void HandleNotification(JsonElement root)
    {
        // Pure classification lives in DroidProtocol (and is unit tested there);
        // this method owns only the side effects on engine state and events.
        switch (DroidProtocol.ClassifyNotification(root))
        {
            case DroidEvent.TextDelta({ } text) when !string.IsNullOrEmpty(text):
                lock (_stateLock)
                {
                    if (_finished || _cancelled)
                        break;
                    _answerBuilder.Append(text);
                }
                TextDelta?.Invoke(text);
                break;

            case DroidEvent.TextDelta:
                break; // empty/null delta — drop it

            case DroidEvent.ToolActivity(var label):
                Activity?.Invoke(label);
                break;

            case DroidEvent.ThinkingText({ } text) when !string.IsNullOrEmpty(text):
                ThinkingDelta?.Invoke(text);
                break;

            case DroidEvent.ToolOutput({ } text) when !string.IsNullOrEmpty(text):
                ToolOutput?.Invoke(text);
                break;

            case DroidEvent.Tokens(var usage):
                lock (_stateLock)
                {
                    _tokens = usage;
                }
                TokensChanged?.Invoke(usage);
                break;

            case DroidEvent.WorkingState(var label):
                Activity?.Invoke(label);
                break;

            case DroidEvent.Error(var message):
                MarkError(message);
                break;

            case DroidEvent.Completed(_, var durationMs, var usage):
                var cancelled = false;
                lock (_stateLock)
                {
                    if (_finished)
                        break;
                    _finished = true;
                    cancelled = _cancelled;
                    if (usage is not null)
                        _tokens = usage;
                }
                if (cancelled)
                {
                    Failed?.Invoke("Cancelled");
                    TryKill();
                }
                else
                {
                    EmitCompletion(durationMs);
                }
                break;

            case DroidEvent.Ignored:
            default:
                break; // thinking_text_delta, tool_result, mcp_status_changed, etc.
        }
    }

    private void ExtractModel(JsonElement result)
    {
        var model = DroidProtocol.ExtractModel(result);
        if (model is not null)
        {
            lock (_stateLock)
            {
                _model = model;
            }
        }
    }

    // ── Completion / failure ──────────────────────────────────────────────

    private void EmitCompletion(double? durationMsOverride)
    {
        DroidRunResult result;
        lock (_stateLock)
        {
            _finished = true;
            result = new DroidRunResult
            {
                Text = _answerBuilder.ToString(),
                Model = _model,
                DurationSeconds = durationMsOverride / 1000.0 ?? _stopwatch.Elapsed.TotalSeconds,
                TokenUsage = _tokens,
            };
        }

        // Archive outside the lock, best effort like the original.
        string? archivePath = null;
        if (!string.IsNullOrWhiteSpace(result.Text))
        {
            archivePath = AnswerArchive.Save(
                _request.Settings.ArchiveFolder,
                _request.Prompt,
                result.Text,
                _request.Images,
                result.Model,
                result.DurationSeconds);
        }

        Completed?.Invoke(result with { ArchivePath = archivePath });
        TryKill();
    }

    private void MarkError(string message)
    {
        lock (_stateLock)
        {
            if (_error is not null || _finished)
                return;
            _error = message;
        }
        TryKill();
    }

    private async Task GuardTimeoutAsync(
        CancellationToken token, TimeSpan delay, Func<bool> stalled, string message)
    {
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        lock (_stateLock)
        {
            if (_finished || !stalled())
                return;
            if (_error is null)
                _error = message;
        }
        TryKill();
    }

    // ── Wire protocol ────────────────────────────────────────────────────

    private void SendRequest(string id, string method, Dictionary<string, object?> parameters) =>
        WriteJson(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["factoryApiVersion"] = "1.0.0",
            ["factoryProtocolVersion"] = "1.1.0",
            ["type"] = "request",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        });

    private void SendResponse(string id, Dictionary<string, object?> result) =>
        WriteJson(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["factoryApiVersion"] = "1.0.0",
            ["factoryProtocolVersion"] = "1.1.0",
            ["type"] = "response",
            ["id"] = id,
            ["result"] = result,
        });

    private void WriteJson(Dictionary<string, object?> payload)
    {
        try
        {
            var line = JsonSerializer.Serialize(payload);
            lock (_writeLock)
            {
                _process?.StandardInput.WriteLine(line);
                _process?.StandardInput.Flush();
            }
        }
        catch
        {
            // The process is gone; the failure surfaces through exit handling.
        }
    }

    private static Dictionary<string, object?> InitializeParameters(AppSettings settings)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["machineId"] = "askdroid",
            ["cwd"] = settings.ResolvedWorkingDirectory,
            ["autoRejectPermissionRequests"] = true,
        };

        if (!string.IsNullOrWhiteSpace(settings.Model))
            parameters["modelId"] = settings.Model.Trim();

        if (DroidProtocol.ReasoningValue(settings.Reasoning) is { } reasoning)
            parameters["reasoningEffort"] = reasoning;

        if (DroidProtocol.ProtocolValue(settings.Autonomy) is { } autonomy)
            parameters["autonomyLevel"] = autonomy;

        return parameters;
    }

    private static Dictionary<string, object?> UserMessageParameters(DroidRunRequest request)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["text"] = request.Prompt,
        };

        if (request.Images.Count > 0)
        {
            parameters["images"] = request.Images
                .Select(image => new Dictionary<string, object?>
                {
                    ["type"] = "base64",
                    ["data"] = Convert.ToBase64String(image.Data),
                    ["mediaType"] = image.MediaType,
                })
                .ToList();
        }

        return parameters;
    }

    private static void AddOptionalArguments(ProcessStartInfo info, AppSettings settings)
    {
        // Session settings come from JSON-RPC; the flags are passed too because
        // the original does and droid validates them either way.
        if (DroidProtocol.ProtocolValue(settings.Autonomy) is { } autonomy)
        {
            info.ArgumentList.Add("--auto");
            info.ArgumentList.Add(autonomy);
        }

        if (!string.IsNullOrWhiteSpace(settings.Model))
        {
            info.ArgumentList.Add("--model");
            info.ArgumentList.Add(settings.Model.Trim());
        }

        if (DroidProtocol.ReasoningValue(settings.Reasoning) is { } reasoning)
        {
            info.ArgumentList.Add("--reasoning-effort");
            info.ArgumentList.Add(reasoning);
        }
    }

    private void TryKill()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already gone or already dead.
        }
    }

    /// <summary>
    /// Requests an in-flight turn to stop: cancels the timeout guards, records
    /// that this was a user cancellation (so the HUD shows “Cancelled” rather
    /// than a kill-derived error), and kills the CLI's process tree. The run
    /// loop then unblocks via WaitForExitAsync and raises the usual events.
    /// </summary>
    public void Cancel()
    {
        lock (_stateLock)
        {
            if (_finished)
                return;
            _cancelled = true;
        }
        _timeouts?.Cancel();
        TryKill();
    }

    public void Dispose()
    {
        _timeouts?.Cancel();
        TryKill();
        _process?.Dispose();
        _process = null;
    }
}

/// <summary>Finds the droid CLI: the settings path first, then PATH, then ~/.local/bin.</summary>
internal static class BinaryDiscovery
{
    public static string? Resolve(string? overridePath) => Resolve(EngineKind.Droid, overridePath);

    public static string? Resolve(EngineKind engine, string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var trimmed = overridePath.Trim().Trim('"');
            if (File.Exists(trimmed))
                return trimmed;
        }

        var candidates = new List<string>();

        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVariable))
        {
            candidates.AddRange(pathVariable
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        candidates.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "mise", "shims"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "mise", "shims"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
        });

        var binary = engine.BinaryName();
        foreach (var directory in candidates)
        {
            foreach (var name in new[] { $"{binary}.exe", $"{binary}.cmd", $"{binary}.bat", binary })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
