using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class AsyncStateTests
{
    [Fact]
    public void LatestOperationGate_InvalidatesEarlierOperations()
    {
        var gate = new LatestOperationGate();
        var first = gate.Next();
        var second = gate.Next();

        Assert.False(gate.IsCurrent(first));
        Assert.True(gate.IsCurrent(second));
    }

    [Fact]
    public async Task TextDeltaBuffer_DrainsConcurrentDeltasAsOneText()
    {
        var buffer = new TextDeltaBuffer();
        await Task.WhenAll(
            Task.Run(() => buffer.Append("Hello ")),
            Task.Run(() => buffer.Append("world")));

        var drained = buffer.Drain();
        Assert.Contains("Hello ", drained);
        Assert.Contains("world", drained);
        Assert.Empty(buffer.Drain());
    }

    [Fact]
    public void HotkeyRegistration_ReplacesOnlyAfterNewRegistrationSucceeds()
    {
        var state = new HotkeyRegistrationState(10);
        var calls = new List<string>();

        Assert.True(state.TryReplace(1, 65,
            (id, _, _) => { calls.Add($"register:{id}"); return true; },
            id => { calls.Add($"unregister:{id}"); return true; }));
        Assert.True(state.TryReplace(2, 66,
            (id, _, _) => { calls.Add($"register:{id}"); return true; },
            id => { calls.Add($"unregister:{id}"); return true; }));

        Assert.Equal(new[] { "register:10", "register:11", "unregister:10" }, calls);
        Assert.Equal(11, state.ActiveId);
    }

    [Fact]
    public void HotkeyRegistration_FailurePreservesOldRegistration()
    {
        var state = new HotkeyRegistrationState(20);
        state.TryReplace(1, 65, (_, _, _) => true, _ => true);
        var unregistered = false;

        Assert.False(state.TryReplace(2, 66, (_, _, _) => false,
            _ => { unregistered = true; return true; }));
        Assert.False(unregistered);
        Assert.Equal(20, state.ActiveId);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ScreenShield_RequiresActiveRunAndEnabledSetting(
        bool running, bool enabled, bool expected)
    {
        Assert.Equal(expected, ScreenShield.ShouldApply(running, enabled));
    }

    [Fact]
    public void StartRunShieldDecision_DisabledSettingDoesNotExcludeHud()
    {
        // StartRun reconciles after setting _running = true. This is the
        // decision that must remain false when the setting is disabled.
        Assert.False(ScreenShield.ShouldApply(running: true, enabled: false));
    }

    [Fact]
    public void DroidEngine_CancelledCompletionCannotComplete()
    {
        using var engine = new DroidEngine();
        var completed = false;
        string? failure = null;
        engine.Completed += _ => completed = true;
        engine.Failed += message => failure = message;

        engine.Cancel();
        using var document = JsonDocument.Parse(
            """{"params":{"notification":{"type":"agent_turn_completed","durationMs":1}}}""");
        engine.HandleNotification(document.RootElement);

        Assert.False(completed);
        Assert.Equal("Cancelled", failure);
    }

    [Fact]
    public void DroidEngine_DisposeTerminatesOwnedProcess()
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "ping.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "127.0.0.1", "-n", "30" },
        });
        Assert.NotNull(process);
        var processId = process!.Id;

        using (var engine = new DroidEngine(process))
            engine.Dispose();

        Assert.True(SpinWait.SpinUntil(() =>
        {
            try
            {
                using var running = Process.GetProcessById(processId);
                return running.HasExited;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }, TimeSpan.FromSeconds(5)));
    }
}
