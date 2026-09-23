using System.Text.Json;

namespace AskDroid.Services;

internal sealed class PiEngine : JsonLineEngineClient
{
    public override EngineKind Kind => EngineKind.Pi;
    public override bool SteersOnWire => true;
    protected override bool StartsReady => StartupSession is null;

    protected override string OverridePath(AppSettings settings) => settings.PiPath;

    protected override IReadOnlyList<string> Arguments(AppSettings settings)
    {
        var arguments = new List<string> { "--mode", "rpc" };
        if (StartupSession is { } session)
            arguments.AddRange(["--session", session.ResumeReference]);
        if (!string.IsNullOrWhiteSpace(settings.Model))
            arguments.AddRange(["--model", settings.Model.Trim()]);
        if (PiProtocol.ReasoningValue(settings.Reasoning) is { } reasoning)
            arguments.AddRange(["--thinking", reasoning]);
        return arguments;
    }

    protected override Task InitializeAsync() => StartupSession is null
        ? Task.CompletedTask
        : WriteJsonAsync(new { id = RegisterRequest(EngineRequestKind.Initialize), type = "get_state" });

    protected override Task SendPromptAsync(EngineRequest request, Guid turnId)
    {
        Emit(new EngineSignal.Activity(turnId, "Waiting for Pi…"));
        return WriteJsonAsync(PromptPayload(RegisterRequest(EngineRequestKind.UserMessage), request));
    }

    public override Task QueueAsync(EngineRequest request)
    {
        var payload = PromptPayload(RegisterRequest(EngineRequestKind.Steer), request);
        payload["streamingBehavior"] = "steer";
        return WriteJsonAsync(payload);
    }

    public override Task SetNameAsync(string name) =>
        WriteJsonAsync(new { type = "set_session_name", name });

    public override Task ResetAsync() => StartupSession is null
        ? WriteJsonAsync(new { type = "new_session" })
        : RestartAsync();

    protected override Task AbortWireAsync() => WriteJsonAsync(new { type = "abort" });

    protected override Task RequestContextStatsAsync() =>
        WriteJsonAsync(new { type = "get_session_stats" });

    protected override bool IsAuthenticationError(string line) =>
        base.IsAuthenticationError(line) ||
        line.Contains("auth_unavailable", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("no auth available", StringComparison.OrdinalIgnoreCase);

    protected override async Task HandleJsonAsync(JsonElement root)
    {
        var type = PiProtocol.String(root, "type");
        if (type == "response")
        {
            var command = PiProtocol.String(root, "command");
            if (command == "get_state" && PiProtocol.String(root, "id") is { } stateId &&
                TryTakeRequest(stateId, out var stateKind) && stateKind == EngineRequestKind.Initialize)
            {
                if (PiProtocol.Bool(root, "success"))
                    MarkReady();
                else
                    FailReady(PiProtocol.Error(root, "Pi could not load that session."));
                return;
            }
            if (command == "prompt" && PiProtocol.String(root, "id") is { } id &&
                TryTakeRequest(id, out var kind))
            {
                var success = PiProtocol.Bool(root, "success");
                if (kind == EngineRequestKind.Steer)
                {
                    if (success)
                        Emit(new EngineSignal.SteerAccepted());
                    else
                        EmitLog(PiProtocol.Error(root, "Pi rejected the steered message."));
                    return;
                }

                if (success)
                    EmitActivity("Pi is working…");
                else
                {
                    MarkError(PiProtocol.Error(root, "Pi rejected the prompt."));
                    FailTurn();
                }
                return;
            }

            if (command == "get_session_stats" &&
                root.TryGetProperty("data", out var data) &&
                data.TryGetProperty("contextUsage", out var usage) &&
                PiProtocol.Int(usage, "tokens") is { } used &&
                PiProtocol.Int(usage, "contextWindow") is { } limit)
            {
                Emit(new EngineSignal.ContextChanged(new ContextStats(used, limit)));
                return;
            }
        }

        switch (type)
        {
            case "extension_error":
                MarkError(PiProtocol.Error(root, "Extension error."));
                FailTurn();
                break;
            case "auto_retry_start":
                var attempt = PiProtocol.Int(root, "attempt") ?? 1;
                var maximum = PiProtocol.Int(root, "maxAttempts") ?? 3;
                EmitActivity($"Retrying… ({attempt}/{maximum})");
                break;
            case "auto_retry_end" when !PiProtocol.Bool(root, "success"):
                MarkError(PiProtocol.String(root, "finalError") ??
                          PiProtocol.String(root, "errorMessage") ??
                          "Pi auto retry failed.");
                FailTurn();
                break;
            case "agent_start":
            case "turn_start":
                EmitActivity("Pi is working…");
                break;
            case "message_update":
                if (root.TryGetProperty("usage", out var updateUsage) &&
                    PiProtocol.TokenUsage(updateUsage) is { } tokens)
                    SetUsage(tokens);
                if (root.TryGetProperty("assistantMessageEvent", out var assistant))
                {
                    var eventType = PiProtocol.String(assistant, "type");
                    var delta = PiProtocol.String(assistant, "delta");
                    if (!string.IsNullOrEmpty(delta))
                    {
                        if (eventType == "text_delta")
                            AppendText(delta);
                        else if (eventType == "thinking_delta")
                            EmitThinking(delta);
                    }
                }
                break;
            case "message_start":
            case "message_end":
            case "turn_end":
                ReadAssistantMessage(root);
                break;
            case "tool_execution_start":
            case "tool_execution_update":
                EmitActivity(DroidProtocol.ActivityLabelFor(
                    PiProtocol.String(root, "toolName") ?? "tool"));
                break;
            case "agent_end":
                if (root.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                {
                    foreach (var message in messages.EnumerateArray())
                        ReadAssistantMessage(message, nested: false);
                }
                break;
            case "agent_settled":
                if (CurrentError() is null)
                    CompleteTurn();
                else
                    FailTurn();
                break;
            case "queue_update":
                var queued = PiProtocol.StringArray(root, "steering")
                    .Concat(PiProtocol.StringArray(root, "followUp"))
                    .ToArray();
                Emit(new EngineSignal.QueueChanged(queued));
                break;
            case "extension_ui_request":
                if (PiProtocol.String(root, "id") is { } requestId &&
                    PiProtocol.String(root, "method") is "select" or "confirm" or "input" or "editor")
                    await WriteJsonAsync(new { type = "extension_ui_response", id = requestId, cancelled = true })
                        .ConfigureAwait(false);
                break;
        }
    }

    private void ReadAssistantMessage(JsonElement root, bool nested = true)
    {
        var message = root;
        if (nested && root.TryGetProperty("message", out var nestedMessage))
            message = nestedMessage;
        if (PiProtocol.String(message, "role") != "assistant")
            return;
        if (PiProtocol.String(message, "model") is { Length: > 0 } model)
            CurrentModel = model;
        if (message.TryGetProperty("usage", out var usage) && PiProtocol.TokenUsage(usage) is { } tokens)
            SetUsage(tokens);
        if (PiProtocol.String(message, "stopReason") == "error")
        {
            MarkError(PiProtocol.String(message, "errorMessage") ?? "Pi model error.");
            FailTurn();
        }
    }

    private static Dictionary<string, object?> PromptPayload(string id, EngineRequest request)
    {
        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["type"] = "prompt",
            ["message"] = request.Prompt,
        };
        if (request.Images.Count > 0)
        {
            payload["images"] = request.Images.Select(image => new Dictionary<string, object?>
            {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(image.Data),
                ["mimeType"] = image.MediaType,
            }).ToArray();
        }
        return payload;
    }
}

internal static class PiProtocol
{
    public static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True;

    public static int? Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    public static IReadOnlyList<string> StringArray(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToArray()
            : Array.Empty<string>();

    public static string Error(JsonElement element, string fallback) =>
        String(element, "error") ?? String(element, "message") ?? fallback;

    public static TokenUsage? TokenUsage(JsonElement element)
    {
        var input = Int(element, "inputTokens") ?? Int(element, "input");
        var output = Int(element, "outputTokens") ?? Int(element, "output");
        return input is null && output is null ? null : new TokenUsage(input, output);
    }

    public static string? ReasoningValue(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "off" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max"
            ? normalized
            : null;
    }
}
