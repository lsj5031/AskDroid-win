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
            ({ } input, { } output) => $"{input} in · {output} out",
            ({ } input, null) => $"{input} in",
            (null, { } output) => $"{output} out",
            _ => null,
        };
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

    private string _answer = string.Empty;
    private string? _model;
    private TokenUsage? _tokens;
    private string? _error; // first error wins, like the original
    private bool _initialized;
    private bool _finished;

    /// <summary>Raised on background threads; marshal to the UI thread in handlers.</summary>
    public event Action<string>? Activity;
    public event Action<string>? TextDelta;
    public event Action<TokenUsage>? TokensChanged;
    public event Action<DroidRunResult>? Completed;
    public event Action<string>? Failed;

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

        lock (_stateLock)
        {
            if (_finished)
                return;
        }

        if (_error is { } error)
        {
            Failed?.Invoke(error);
            return;
        }

        if (exitCode != 0)
        {
            Failed?.Invoke($"Droid exited with code {exitCode}.");
            return;
        }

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

            var method = GetString(root, "method");

            // Permission prompts are auto-declined, like the original.
            if (method == "droid.request_permission" && TryGetId(root, out var permissionId))
            {
                SendResponse(permissionId, new Dictionary<string, object?>
                {
                    ["selectedOption"] = "cancel",
                });
                return;
            }

            if (method == "droid.ask_user" && TryGetId(root, out var askId))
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
                MarkError(GetString(errorElement, "message") ?? "Droid request failed.");
                return;
            }

            if (TryGetId(root, out var id) && id == "1")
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

            if (TryGetId(root, out var secondId) && secondId == "2")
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

    private void HandleNotification(JsonElement root)
    {
        // The payload is params.notification / params.event / params / the message itself.
        var parameters = root;
        if (root.TryGetProperty("params", out var paramsElement) && paramsElement.ValueKind == JsonValueKind.Object)
            parameters = paramsElement;

        var payload = parameters;
        if (parameters.TryGetProperty("notification", out var notification) &&
            notification.ValueKind == JsonValueKind.Object)
            payload = notification;
        else if (parameters.TryGetProperty("event", out var @event) &&
                 @event.ValueKind == JsonValueKind.Object)
            payload = @event;

        var type = GetString(payload, "type");
        if (type is null)
            return;

        switch (type)
        {
            case "assistant_text_delta":
            case "assistant_message":
            {
                var text = GetString(payload, "textDelta") ?? GetString(payload, "text");
                if (string.IsNullOrEmpty(text))
                    break;

                lock (_stateLock)
                {
                    if (_finished)
                        break;
                    _answer += text;
                }

                TextDelta?.Invoke(text);
                break;
            }

            case "tool_call":
                Activity?.Invoke(ActivityLabelFor(ToolName(payload)));
                break;

            case "tool_progress_update":
            case "tool_execution_heartbeat":
            case "tool_execution_phase_changed":
                Activity?.Invoke(ActivityLabelFor(GetString(payload, "toolName") ?? ToolName(payload)));
                break;

            case "session_token_usage_changed":
            {
                if (payload.TryGetProperty("tokenUsage", out var usageElement) &&
                    usageElement.ValueKind == JsonValueKind.Object &&
                    ParseTokenUsage(usageElement) is { } usage)
                {
                    lock (_stateLock)
                    {
                        _tokens = usage;
                    }
                    TokensChanged?.Invoke(usage);
                }
                break;
            }

            case "droid_working_state_changed":
                Activity?.Invoke(WorkingLabelFor(GetString(payload, "newState") ?? "working"));
                break;

            case "error":
                MarkError(GetString(payload, "message") ?? "Droid reported an error.");
                break;

            case "agent_turn_completed":
            {
                double? durationMs = null;
                if (payload.TryGetProperty("durationMs", out var durationElement) &&
                    durationElement.ValueKind == JsonValueKind.Number &&
                    durationElement.TryGetDouble(out var parsedMs))
                {
                    durationMs = parsedMs;
                }

                TokenUsage? usage = null;
                if (payload.TryGetProperty("tokenUsage", out var usageElement) &&
                    usageElement.ValueKind == JsonValueKind.Object)
                {
                    usage = ParseTokenUsage(usageElement);
                }

                lock (_stateLock)
                {
                    if (_finished)
                        break;
                    _finished = true;
                    if (usage is not null)
                        _tokens = usage;
                }

                EmitCompletion(durationMs);
                break;
            }

            // thinking_text_delta, tool_result, mcp_status_changed, settings_updated,
            // hook_execution_*, create_message: noise for this HUD, like the
            // original's ignored cases.
        }
    }

    private void ExtractModel(JsonElement result)
    {
        string? model = null;
        if (result.TryGetProperty("session", out var session) && session.ValueKind == JsonValueKind.Object &&
            session.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
        {
            model = GetString(settings, "modelId");
        }

        if (model is null &&
            result.TryGetProperty("settings", out var topSettings) &&
            topSettings.ValueKind == JsonValueKind.Object)
        {
            model = GetString(topSettings, "modelId");
        }

        model ??= GetString(result, "modelId");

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
                Text = _answer,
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

        if (ProtocolValue(settings.Reasoning) is { } reasoning)
            parameters["reasoningEffort"] = reasoning;

        if (ProtocolValue(settings.Autonomy) is { } autonomy)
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
        if (ProtocolValue(settings.Autonomy) is { } autonomy)
        {
            info.ArgumentList.Add("--auto");
            info.ArgumentList.Add(autonomy);
        }

        if (!string.IsNullOrWhiteSpace(settings.Model))
        {
            info.ArgumentList.Add("--model");
            info.ArgumentList.Add(settings.Model.Trim());
        }

        if (ProtocolValue(settings.Reasoning) is { } reasoning)
        {
            info.ArgumentList.Add("--reasoning-effort");
            info.ArgumentList.Add(reasoning);
        }
    }

    private static string? ProtocolValue(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    // ── Label + payload helpers ──────────────────────────────────────────

    private static string ActivityLabelFor(string toolName) => toolName.ToLowerInvariant() switch
    {
        "read" or "readfile" or "read_file" => "Reading files…",
        "grep" or "rg" or "search" => "Searching…",
        "glob" or "ls" or "list" => "Listing files…",
        "execute" or "execute-cli" or "bash" or "shell" => "Running a command…",
        "applypatch" or "apply_patch" or "edit" => "Editing…",
        _ => string.IsNullOrEmpty(toolName) ? "Working…" : $"Using {toolName}…",
    };

    private static string WorkingLabelFor(string state) => state.ToLowerInvariant() switch
    {
        "thinking" => "Thinking…",
        "generating" => "Writing…",
        "executing" or "working" => "Working…",
        "idle" => "Ready",
        _ => string.Join(string.Empty, state.Replace('_', ' ').Select(char.ToUpper)) + "…",
    };

    private static string ToolName(JsonElement payload)
    {
        var direct = GetString(payload, "name");
        if (direct is not null)
            return direct;

        if (payload.TryGetProperty("toolUse", out var toolUse) && toolUse.ValueKind == JsonValueKind.Object)
        {
            var nested = GetString(toolUse, "name");
            if (nested is not null)
                return nested;
        }

        return "tool";
    }

    private static TokenUsage? ParseTokenUsage(JsonElement usage)
    {
        int? input = IntOrNull(usage, "inputTokens") ?? IntOrNull(usage, "input");
        int? output = IntOrNull(usage, "outputTokens") ?? IntOrNull(usage, "output");
        return input is null && output is null ? null : new TokenUsage(input, output);
    }

    private static int? IntOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool TryGetId(JsonElement root, out string id)
    {
        if (root.TryGetProperty("id", out var value))
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                id = value.GetString() ?? string.Empty;
                return true;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var numeric))
            {
                id = numeric.ToString();
                return true;
            }
        }

        id = string.Empty;
        return false;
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
    public static string? Resolve(string? overridePath)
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

        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));

        foreach (var directory in candidates)
        {
            foreach (var name in new[] { "droid.exe", "droid.cmd", "droid.bat", "droid" })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
