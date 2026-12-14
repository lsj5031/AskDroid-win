using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace AskDroid.Services;

/// <summary>
/// Pure, side-effect-free parsing of droid's stream-jsonrpc notifications.
/// Extracted from <see cref="DroidEngine"/> so the protocol layer can be unit
/// tested without spawning the CLI. The engine consumes these results and
/// performs the side effects (appending text, raising events, killing).
/// </summary>
internal static class DroidProtocol
{
    // ── Notification classification ──────────────────────────────────────

    /// <summary>
    /// Turns a parsed JSON-RPC notification object into a typed event the
    /// engine can act on, or <see cref="DroidEvent.Ignored"/> for noise the
    /// original dropped (thinking deltas, tool results, mcp status, etc.).
    /// </summary>
    public static DroidEvent ClassifyNotification(JsonElement root)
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
            return DroidEvent.Ignored.Instance;

        return type switch
        {
            "assistant_text_delta" or "assistant_message" =>
                new DroidEvent.TextDelta(GetString(payload, "textDelta") ?? GetString(payload, "text")),

            "tool_call" =>
                new DroidEvent.ToolActivity(ActivityLabelFor(ToolName(payload))),

            "tool_progress_update" or "tool_execution_heartbeat" or "tool_execution_phase_changed" =>
                new DroidEvent.ToolActivity(ActivityLabelFor(GetString(payload, "toolName") ?? ToolName(payload))),

            "thinking_text_delta" =>
                new DroidEvent.ThinkingText(GetString(payload, "textDelta") ?? GetString(payload, "text")),

            "tool_result" =>
                new DroidEvent.ToolOutput(
                    GetString(payload, "output") ??
                    GetString(payload, "text") ??
                    GetString(payload, "message") ??
                    GetRawValue(payload, "result")),

            "session_token_usage_changed" =>
                payload.TryGetProperty("tokenUsage", out var usageElement) &&
                usageElement.ValueKind == JsonValueKind.Object &&
                ParseTokenUsage(usageElement) is { } usage
                    ? new DroidEvent.Tokens(usage)
                    : DroidEvent.Ignored.Instance,

            "droid_working_state_changed" =>
                new DroidEvent.WorkingState(WorkingLabelFor(GetString(payload, "newState") ?? "working")),

            "error" =>
                new DroidEvent.Error(GetString(payload, "message") ?? "Droid reported an error."),

            "agent_turn_completed" => new DroidEvent.Completed(
                Reason: GetString(payload, "reason"),
                DurationMs: TryGetDouble(payload, "durationMs"),
                Usage: payload.TryGetProperty("tokenUsage", out var tu) &&
                            tu.ValueKind == JsonValueKind.Object
                    ? ParseTokenUsage(tu)
                    : null),

            // mcp_status_changed, settings_updated, hook_execution_*, create_message:
            // protocol noise that has no useful compact representation.
            _ => DroidEvent.Ignored.Instance,
        };
    }

    // ── Model extraction from initialize_session result ─────────────────

    /// <summary>Reads modelId from session.settings, settings, or the root, in that order.</summary>
    public static string? ExtractModel(JsonElement result)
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

        return model ?? GetString(result, "modelId");
    }

    // ── Label helpers ───────────────────────────────────────────────────

    public static string ActivityLabelFor(string toolName) => toolName.ToLowerInvariant() switch
    {
        "read" or "readfile" or "read_file" => "Reading files…",
        "grep" or "rg" or "search" => "Searching…",
        "glob" or "ls" or "list" => "Listing files…",
        "execute" or "execute-cli" or "bash" or "shell" => "Running a command…",
        "applypatch" or "apply_patch" or "edit" => "Editing…",
        _ => string.IsNullOrEmpty(toolName) ? "Working…" : $"Using {toolName}…",
    };

    public static string WorkingLabelFor(string state) => state.ToLowerInvariant() switch
    {
        "thinking" => "Thinking…",
        "generating" => "Writing…",
        "executing" or "working" => "Working…",
        "idle" => "Ready",
        _ => TitleCase(state.Replace('_', ' ')) + "…",
    };

    private static string TitleCase(string value) =>
        string.IsNullOrEmpty(value)
            ? value
            : char.ToUpper(value[0], CultureInfo.InvariantCulture) +
              value[1..].ToLowerInvariant();

    public static string ToolName(JsonElement payload)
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

    // ── Token usage ──────────────────────────────────────────────────────

    public static TokenUsage? ParseTokenUsage(JsonElement usage)
    {
        int? input = IntOrNull(usage, "inputTokens") ?? IntOrNull(usage, "input");
        int? output = IntOrNull(usage, "outputTokens") ?? IntOrNull(usage, "output");
        return input is null && output is null ? null : new TokenUsage(input, output);
    }

    // ── Primitive JSON readers ───────────────────────────────────────────

    public static int? IntOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    public static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? GetRawValue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            ? value.GetRawText()
            : null;

    public static double? TryGetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var parsed)
            ? parsed
            : null;

    public static bool TryGetId(JsonElement root, out string id)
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

    // ── Autonomy mapping ─────────────────────────────────────────────────

    /// <summary>
    /// The droid --auto level for a stored setting, or null for read-only.
    /// `droid exec --help` states that no --auto flag means read-only, and that
    /// the flag accepts only low, medium and high. So Off (and any value the
    /// CLI would reject) must send no flag at all instead of "--auto off".
    /// </summary>
    public static string? AutonomyLevel(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "low" or "medium" or "high" ? normalized : null;
    }

    /// <summary>The --auto arguments for a stored setting; empty means read-only.</summary>
    public static IReadOnlyList<string> AutonomyArguments(string? value) =>
        AutonomyLevel(value) is { } level ? ["--auto", level] : [];

    public static string? ReasoningValue(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "low" or "medium" or "high" ? normalized : null;
    }

    public static string? TryParseSessionTitle(JsonElement root)
    {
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

        if (GetString(payload, "type") != "session_title_updated")
            return null;
        return GetString(payload, "title") ?? GetString(payload, "sessionTitle");
    }
}

/// <summary>A discriminated result of classifying one JSON-RPC notification.</summary>
internal abstract record DroidEvent
{
    private DroidEvent() { }

    /// <summary>Notification the HUD intentionally ignores (thinking deltas, tool results, etc.).</summary>
    public sealed record Ignored : DroidEvent
    {
        public static Ignored Instance { get; } = new();
    }

    public sealed record TextDelta(string? Text) : DroidEvent;
    public sealed record ToolActivity(string Label) : DroidEvent;
    public sealed record ThinkingText(string? Text) : DroidEvent;
    public sealed record ToolOutput(string? Text) : DroidEvent;
    public sealed record Tokens(TokenUsage Usage) : DroidEvent;
    public sealed record WorkingState(string Label) : DroidEvent;
    public sealed record Error(string Message) : DroidEvent;

    public sealed record Completed(string? Reason, double? DurationMs, TokenUsage? Usage) : DroidEvent;
}
