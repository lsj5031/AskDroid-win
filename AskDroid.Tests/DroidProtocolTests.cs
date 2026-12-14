using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class DroidProtocolTests
{
    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        // JsonElement is only valid while its source document is alive, so clone
        // into a fresh document the caller can own for the lifetime of the test.
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // ── ClassifyNotification: the headline parser ────────────────────────

    [Fact]
    public void TextDelta_FromAssistantTextDelta_NotifiesText()
    {
        var root = Parse("""{"params":{"notification":{"type":"assistant_text_delta","textDelta":"Hel"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Hel", Assert.IsType<DroidEvent.TextDelta>(e).Text);
    }

    [Fact]
    public void TextDelta_FromAssistantMessage_FallsBackToTextField()
    {
        var root = Parse("""{"params":{"event":{"type":"assistant_message","text":"World"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("World", Assert.IsType<DroidEvent.TextDelta>(e).Text);
    }

    [Fact]
    public void TextDelta_MissingText_YieldsNullText()
    {
        var root = Parse("""{"params":{"notification":{"type":"assistant_text_delta"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Null(Assert.IsType<DroidEvent.TextDelta>(e).Text);
    }

    [Fact]
    public void ToolCall_UsesActivityLabelForKnownTool()
    {
        var root = Parse("""{"params":{"notification":{"type":"tool_call","name":"grep"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Searching…", Assert.IsType<DroidEvent.ToolActivity>(e).Label);
    }

    [Fact]
    public void ToolProgress_PrefersTopLevelToolName_OverNestedToolUse()
    {
        var root = Parse("""{"params":{"notification":{"type":"tool_progress_update","toolName":"bash","toolUse":{"name":"read"}}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Running a command…", Assert.IsType<DroidEvent.ToolActivity>(e).Label);
    }

    [Fact]
    public void ToolProgress_FallsBackToNestedToolUseName()
    {
        var root = Parse("""{"params":{"notification":{"type":"tool_execution_heartbeat","toolUse":{"name":"edit"}}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Editing…", Assert.IsType<DroidEvent.ToolActivity>(e).Label);
    }

    [Fact]
    public void ToolProgress_UnknownTool_GenericsUsingLabel()
    {
        var root = Parse("""{"params":{"notification":{"type":"tool_call","name":"custom_tool"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Using custom_tool…", Assert.IsType<DroidEvent.ToolActivity>(e).Label);
    }

    [Fact]
    public void ThinkingDelta_IsExposed()
    {
        var root = Parse("""{"params":{"notification":{"type":"thinking_text_delta","textDelta":"checking"}}}""");
        Assert.Equal("checking", Assert.IsType<DroidEvent.ThinkingText>(
            DroidProtocol.ClassifyNotification(root)).Text);
    }

    [Fact]
    public void ToolResult_IsExposed()
    {
        var root = Parse("""{"params":{"notification":{"type":"tool_result","output":"done"}}}""");
        Assert.Equal("done", Assert.IsType<DroidEvent.ToolOutput>(
            DroidProtocol.ClassifyNotification(root)).Text);
    }

    [Fact]
    public void TokenUsage_ParsesInputTokensAndOutputTokens()
    {
        var root = Parse("""{"params":{"notification":{"type":"session_token_usage_changed","tokenUsage":{"inputTokens":12,"outputTokens":34}}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        var usage = Assert.IsType<DroidEvent.Tokens>(e).Usage;
        Assert.Equal(12, usage.InputTokens);
        Assert.Equal(34, usage.OutputTokens);
    }

    [Fact]
    public void TokenUsage_MissingObject_IsIgnored()
    {
        var root = Parse("""{"params":{"notification":{"type":"session_token_usage_changed"}}}""");
        Assert.IsType<DroidEvent.Ignored>(DroidProtocol.ClassifyNotification(root));
    }

    [Fact]
    public void WorkingState_Thinking_LabelsThinking()
    {
        var root = Parse("""{"params":{"notification":{"type":"droid_working_state_changed","newState":"thinking"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Thinking…", Assert.IsType<DroidEvent.WorkingState>(e).Label);
    }

    [Fact]
    public void WorkingState_UnknownState_TitleCasesAndEllipsizes()
    {
        var root = Parse("""{"params":{"notification":{"type":"droid_working_state_changed","newState":"deep_thought"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Deep thought…", Assert.IsType<DroidEvent.WorkingState>(e).Label);
    }

    [Fact]
    public void Error_NotifiesMessage()
    {
        var root = Parse("""{"params":{"notification":{"type":"error","message":"boom"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("boom", Assert.IsType<DroidEvent.Error>(e).Message);
    }

    [Fact]
    public void Error_MissingMessage_UsesFallback()
    {
        var root = Parse("""{"params":{"notification":{"type":"error"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("Droid reported an error.", Assert.IsType<DroidEvent.Error>(e).Message);
    }

    [Fact]
    public void Completed_ParsesDurationAndTokens()
    {
        var root = Parse("""{"params":{"notification":{"type":"agent_turn_completed","durationMs":4500,"tokenUsage":{"inputTokens":1,"outputTokens":2}}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        var completed = Assert.IsType<DroidEvent.Completed>(e);
        Assert.Equal(4500, completed.DurationMs);
        Assert.Equal(1, completed.Usage!.InputTokens);
        Assert.Equal(2, completed.Usage!.OutputTokens);
    }

    [Fact]
    public void Completed_NullDurationAndTokens_WhenAbsent()
    {
        var root = Parse("""{"params":{"notification":{"type":"agent_turn_completed"}}}""");
        var e = DroidProtocol.ClassifyNotification(root);
        var completed = Assert.IsType<DroidEvent.Completed>(e);
        Assert.Null(completed.DurationMs);
        Assert.Null(completed.Usage);
    }

    [Theory]
    [InlineData("mcp_status_changed")]
    [InlineData("settings_updated")]
    [InlineData("create_message")]
    [InlineData("hook_execution_started")]
    [InlineData("unknown_type")]
    [InlineData("nonsense")]
    public void IgnoredTypes_AreIgnored(string type)
    {
        var root = Parse("""
            {"params":{"notification":{"type":"TYPE"}}}
            """.Replace("TYPE", type));
        Assert.IsType<DroidEvent.Ignored>(DroidProtocol.ClassifyNotification(root));
    }

    [Fact]
    public void NotificationWithoutType_IsIgnored()
    {
        var root = Parse("""{"params":{"notification":{"foo":"bar"}}}""");
        Assert.IsType<DroidEvent.Ignored>(DroidProtocol.ClassifyNotification(root));
    }

    [Fact]
    public void FlatPayload_NoParams_Works()
    {
        var root = Parse("""{"type":"assistant_text_delta","textDelta":"hi"}""");
        var e = DroidProtocol.ClassifyNotification(root);
        Assert.Equal("hi", Assert.IsType<DroidEvent.TextDelta>(e).Text);
    }

    // ── ExtractModel: modelId resolution precedence ──────────────────────

    [Fact]
    public void ExtractModel_PrefersSessionSettings()
    {
        var root = Parse("""{"session":{"settings":{"modelId":"session-model"}},"settings":{"modelId":"root-model"},"modelId":"root"}""");
        Assert.Equal("session-model", DroidProtocol.ExtractModel(root));
    }

    [Fact]
    public void ExtractModel_FallsBackToTopLevelSettings()
    {
        var root = Parse("""{"settings":{"modelId":"root-model"}}""");
        Assert.Equal("root-model", DroidProtocol.ExtractModel(root));
    }

    [Fact]
    public void ExtractModel_FallsBackToRootModelId()
    {
        var root = Parse("""{"modelId":"plain"}""");
        Assert.Equal("plain", DroidProtocol.ExtractModel(root));
    }

    [Fact]
    public void ExtractModel_ReturnsNullWhenAbsent()
    {
        var root = Parse("""{"foo":"bar"}""");
        Assert.Null(DroidProtocol.ExtractModel(root));
    }

    // ── TryGetId: string and numeric ids ─────────────────────────────────

    [Fact]
    public void TryGetId_StringId_ReturnsValue()
    {
        Assert.True(DroidProtocol.TryGetId(Parse("""{"id":"42"}"""), out var id));
        Assert.Equal("42", id);
    }

    [Fact]
    public void TryGetId_NumericId_ReturnsStringForm()
    {
        Assert.True(DroidProtocol.TryGetId(Parse("""{"id":7}"""), out var id));
        Assert.Equal("7", id);
    }

    [Fact]
    public void TryGetId_Absent_ReturnsFalse()
    {
        Assert.False(DroidProtocol.TryGetId(Parse("""{"foo":1}"""), out var id));
        Assert.Equal(string.Empty, id);
    }

    // ── ParseTokenUsage: field aliasing ──────────────────────────────────

    [Fact]
    public void ParseTokenUsage_AliasesInputAndOutput()
    {
        var usage = DroidProtocol.ParseTokenUsage(Parse("""{"input":5,"output":6}"""));
        Assert.Equal(5, usage!.InputTokens);
        Assert.Equal(6, usage!.OutputTokens);
    }

    [Fact]
    public void ParseTokenUsage_NullWhenBothMissing()
    {
        Assert.Null(DroidProtocol.ParseTokenUsage(Parse("""{}""")));
    }

    [Fact]
    public void ParseTokenUsage_Partial_OnlyInput()
    {
        var usage = DroidProtocol.ParseTokenUsage(Parse("""{"inputTokens":9}"""));
        Assert.Equal(9, usage!.InputTokens);
        Assert.Null(usage!.OutputTokens);
    }

    // ── Label helpers ───────────────────────────────────────────────────

    [Theory]
    [InlineData("read", "Reading files…")]
    [InlineData("read_file", "Reading files…")]
    [InlineData("rg", "Searching…")]
    [InlineData("glob", "Listing files…")]
    [InlineData("bash", "Running a command…")]
    [InlineData("apply_patch", "Editing…")]
    [InlineData("", "Working…")]
    [InlineData("mystery", "Using mystery…")]
    public void ActivityLabelFor_KnownAndUnknown(string tool, string expected) =>
        Assert.Equal(expected, DroidProtocol.ActivityLabelFor(tool));

    [Theory]
    [InlineData("thinking", "Thinking…")]
    [InlineData("generating", "Writing…")]
    [InlineData("working", "Working…")]
    [InlineData("idle", "Ready")]
    [InlineData("custom_state", "Custom state…")]
    public void WorkingLabelFor_States(string state, string expected) =>
        Assert.Equal(expected, DroidProtocol.WorkingLabelFor(state));

    // ── Autonomy mapping: Off must never become "--auto off" ────────────────

    [Theory]
    [InlineData("off")]
    [InlineData("OFF ")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("fullauto")] // a value the CLI rejects
    [InlineData(null)]
    public void AutonomyArguments_ReadOnlyAndUnknownValues_SendNoFlag(string? value)
    {
        Assert.Null(DroidProtocol.AutonomyLevel(value));
        Assert.Empty(DroidProtocol.AutonomyArguments(value));
    }

    [Theory]
    [InlineData("low", "low")]
    [InlineData(" Medium ", "medium")]
    [InlineData("HIGH", "high")]
    public void AutonomyArguments_SupportedLevels_MapToAutoFlag(string raw, string level)
    {
        Assert.Equal(level, DroidProtocol.AutonomyLevel(raw));
        Assert.Equal(new[] { "--auto", level }, DroidProtocol.AutonomyArguments(raw));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    public void AutonomyArguments_EverySettingsOption_IsAcceptedByDroidCli(string option)
    {
        // droid accepts only low, medium and high; read-only means no flag.
        // Settings may offer only these four values, so none can fail at startup.
        var arguments = DroidProtocol.AutonomyArguments(option);
        if (option == "off")
        {
            Assert.Empty(arguments);
            return;
        }

        Assert.Equal(new[] { "--auto", option }, arguments);
    }
}
