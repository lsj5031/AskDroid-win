using System.Text.Json;

namespace AskDroid.Services;

internal sealed class PersistentDroidEngine : JsonLineEngineClient
{
    public override EngineKind Kind => EngineKind.Droid;

    protected override string OverridePath(AppSettings settings) => settings.DroidPath;

    protected override IReadOnlyList<string> Arguments(AppSettings settings)
    {
        var arguments = new List<string>
        {
            "exec",
            "--input-format", "stream-jsonrpc",
            "--output-format", "stream-jsonrpc",
        };
        if (StartupSession is not null)
            return arguments;
        if (DroidProtocol.ProtocolValue(settings.Autonomy) is { } autonomy)
            arguments.AddRange(["--auto", autonomy]);
        if (!string.IsNullOrWhiteSpace(settings.Model))
            arguments.AddRange(["--model", settings.Model.Trim()]);
        if (DroidProtocol.ReasoningValue(settings.Reasoning) is { } reasoning)
            arguments.AddRange(["--reasoning-effort", reasoning]);
        return arguments;
    }

    protected override Task InitializeAsync()
    {
        if (StartupSession is { } session)
        {
            return SendRequestAsync(
                RegisterRequest(EngineRequestKind.Initialize),
                "droid.load_session",
                new Dictionary<string, object?>
                {
                    ["sessionId"] = session.ResumeReference,
                    ["autoRejectPermissionRequests"] = true,
                });
        }

        var settings = CurrentSettings;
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

        return SendRequestAsync(
            RegisterRequest(EngineRequestKind.Initialize),
            "droid.initialize_session",
            parameters);
    }

    protected override Task SendPromptAsync(EngineRequest request, Guid turnId)
    {
        Emit(new EngineSignal.Activity(turnId, "Sending your question…"));
        var parameters = new Dictionary<string, object?> { ["text"] = request.Prompt };
        if (request.Images.Count > 0)
        {
            parameters["images"] = request.Images.Select(image => new Dictionary<string, object?>
            {
                ["type"] = "base64",
                ["data"] = Convert.ToBase64String(image.Data),
                ["mediaType"] = image.MediaType,
            }).ToArray();
        }
        Emit(new EngineSignal.Activity(turnId, "Waiting for Droid…"));
        return SendRequestAsync(
            RegisterRequest(EngineRequestKind.UserMessage),
            "droid.add_user_message",
            parameters);
    }

    protected override async Task HandleJsonAsync(JsonElement root)
    {
        var method = DroidProtocol.GetString(root, "method");
        if (method == "droid.request_permission" && DroidProtocol.TryGetId(root, out var permissionId))
        {
            await SendResponseAsync(permissionId, new { selectedOption = "cancel" }).ConfigureAwait(false);
            return;
        }
        if (method == "droid.ask_user" && DroidProtocol.TryGetId(root, out var askId))
        {
            await SendResponseAsync(askId, new { cancelled = true, answers = Array.Empty<object>() }).ConfigureAwait(false);
            return;
        }

        if (DroidProtocol.TryGetId(root, out var id) && TryTakeRequest(id, out var kind))
        {
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var message = DroidProtocol.GetString(error, "message") ?? "Droid request failed.";
                EmitLog(message);
                if (kind is EngineRequestKind.Initialize or EngineRequestKind.UserMessage)
                {
                    if (kind == EngineRequestKind.Initialize)
                        FailReady(message);
                    MarkError(message);
                    FailTurn();
                }
                return;
            }

            switch (kind)
            {
                case EngineRequestKind.Initialize:
                    if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
                        CurrentModel = DroidProtocol.ExtractModel(result) ?? CurrentModel;
                    MarkReady();
                    return;
                case EngineRequestKind.UserMessage:
                    EmitActivity("Droid is working…");
                    return;
                case EngineRequestKind.ContextStats:
                    if (root.TryGetProperty("result", out var stats) &&
                        TryInt(stats, "used", out var used) &&
                        TryInt(stats, "limit", out var limit))
                        Emit(new EngineSignal.ContextChanged(new ContextStats(used, limit)));
                    return;
                default:
                    return;
            }
        }

        if (DroidProtocol.TryParseSessionTitle(root) is { Length: > 0 } title)
        {
            Emit(new EngineSignal.SessionTitle(title));
            return;
        }

        switch (DroidProtocol.ClassifyNotification(root))
        {
            case DroidEvent.TextDelta({ Length: > 0 } text):
                AppendText(text);
                break;
            case DroidEvent.ThinkingText({ Length: > 0 } text):
                EmitThinking(text);
                break;
            case DroidEvent.ToolActivity(var label):
                EmitActivity(label);
                break;
            case DroidEvent.WorkingState(var workingLabel):
                EmitActivity(workingLabel);
                break;
            case DroidEvent.ToolOutput({ Length: > 0 } text):
                EmitLog("→ " + text);
                break;
            case DroidEvent.Tokens(var usage):
                SetUsage(usage);
                break;
            case DroidEvent.Error(var message):
                MarkError(message);
                EmitLog(message);
                break;
            case DroidEvent.Completed(var reason, var durationMs, var usage):
                if (string.Equals(reason, "error", StringComparison.OrdinalIgnoreCase))
                    FailTurn("Droid reported the turn failed.");
                else
                    CompleteTurn(durationMs, usage);
                break;
        }
    }

    protected override Task AbortWireAsync() => SendRequestAsync(
        RegisterRequest(EngineRequestKind.Interrupt),
        "droid.interrupt_session",
        new Dictionary<string, object?>());

    protected override Task RequestContextStatsAsync() => SendRequestAsync(
        RegisterRequest(EngineRequestKind.ContextStats),
        "droid.get_context_stats",
        new Dictionary<string, object?>());

    public override Task ResetAsync() => RestartAsync();

    protected override Task BeforeCloseAsync() => SendRequestAsync(
        RegisterRequest(EngineRequestKind.CloseSession),
        "droid.close_session",
        new Dictionary<string, object?>());

    private Task SendRequestAsync(string id, string method, Dictionary<string, object?> parameters) =>
        WriteJsonAsync(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["factoryApiVersion"] = "1.0.0",
            ["factoryProtocolVersion"] = "1.1.0",
            ["type"] = "request",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        });

    private Task SendResponseAsync(string id, object result) =>
        WriteJsonAsync(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["factoryApiVersion"] = "1.0.0",
            ["factoryProtocolVersion"] = "1.1.0",
            ["type"] = "response",
            ["id"] = id,
            ["result"] = result,
        });

    private static bool TryInt(JsonElement element, string property, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(property, out var number) &&
               number.ValueKind == JsonValueKind.Number &&
               number.TryGetInt32(out value);
    }
}
