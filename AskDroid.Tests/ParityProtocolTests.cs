using System.Text.Json;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class ParityProtocolTests
{
    [Fact]
    public void DroidCompletion_PreservesErrorReason()
    {
        using var document = JsonDocument.Parse(
            """{"params":{"notification":{"type":"agent_turn_completed","reason":"error","durationMs":42}}}""");

        var completed = Assert.IsType<DroidEvent.Completed>(
            DroidProtocol.ClassifyNotification(document.RootElement));

        Assert.Equal("error", completed.Reason);
        Assert.Equal(42, completed.DurationMs);
    }

    [Fact]
    public void DroidTitle_ParsesNestedSessionNotification()
    {
        using var document = JsonDocument.Parse(
            """{"params":{"notification":{"type":"session_title_updated","title":"Persistent sessions"}}}""");

        Assert.Equal("Persistent sessions", DroidProtocol.TryParseSessionTitle(document.RootElement));
    }

    [Theory]
    [InlineData("off", "off")]
    [InlineData("xhigh", "xhigh")]
    [InlineData("MAX", "max")]
    [InlineData("unsupported", null)]
    public void PiReasoning_UsesPiSuperset(string input, string? expected)
    {
        Assert.Equal(expected, PiProtocol.ReasoningValue(input));
    }

    [Theory]
    [InlineData("low", "low")]
    [InlineData("HIGH", "high")]
    [InlineData("off", null)]
    [InlineData("xhigh", null)]
    public void DroidReasoning_OnlyUsesSupportedLevels(string input, string? expected)
    {
        Assert.Equal(expected, DroidProtocol.ReasoningValue(input));
    }

    [Fact]
    public void ContextStats_FormatsCompactFooterLabel()
    {
        Assert.Equal("ctx 14.6k / 922k", new ContextStats(14_600, 922_000).Label);
    }
}
