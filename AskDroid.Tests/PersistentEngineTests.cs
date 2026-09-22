using System.IO;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

[CollectionDefinition("Process environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

[Collection("Process environment")]
public class PersistentEngineTests : TempDirFixture
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PiEngine_ReusesOneCommandShimAcrossTurns()
    {
        var script = Path.Combine(Folder, "fake-pi.ps1");
        var shim = Path.Combine(Folder, "pi.cmd");
        await File.WriteAllTextAsync(script, """
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $turn = 0
            while (($line = [Console]::In.ReadLine()) -ne $null) {
              $request = $line | ConvertFrom-Json
              if ($request.type -eq 'prompt') {
                $turn++
                [Console]::Out.WriteLine((@{type='response'; command='prompt'; id=$request.id; success=$true} | ConvertTo-Json -Compress))
                [Console]::Out.WriteLine((@{type='message_update'; assistantMessageEvent=@{type='text_delta'; delta=("turn${turn}:" + $request.message)}} | ConvertTo-Json -Compress -Depth 5))
                [Console]::Out.WriteLine((@{type='agent_settled'} | ConvertTo-Json -Compress))
                [Console]::Out.Flush()
              } elseif ($request.type -eq 'get_session_stats') {
                [Console]::Out.WriteLine((@{type='response'; command='get_session_stats'; data=@{contextUsage=@{tokens=12; contextWindow=1000}}} | ConvertTo-Json -Compress -Depth 5))
                [Console]::Out.Flush()
              }
            }
            """);
        await File.WriteAllTextAsync(shim, "@powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"%~dp0fake-pi.ps1\"\r\n");

        var settings = new AppSettings
        {
            Engine = "pi",
            PiPath = shim,
            WorkingDirectory = Folder,
        };
        await using var engine = new PiEngine();
        ContextStats? context = null;
        var logs = new List<string>();
        engine.Signal += signal =>
        {
            if (signal is EngineSignal.ContextChanged(var stats))
                context = stats;
            if (signal is EngineSignal.Log(_, var text))
                logs.Add(text);
        };

        var first = await engine.SendAsync(
                new EngineRequest("alpha", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);
        var second = await engine.SendAsync(
                new EngineRequest("beta", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);

        Assert.True(first.Status == EngineTurnStatus.Completed,
            first.Error + Environment.NewLine + string.Join(Environment.NewLine, logs));
        Assert.Equal("turn1:alpha", first.Text);
        Assert.Equal("turn2:beta", second.Text);
        Assert.True(SpinWait.SpinUntil(() => context is not null, TimeSpan.FromSeconds(2)));
        Assert.Equal(new ContextStats(12, 1000), context);
    }

    [Fact]
    public async Task DroidEngine_FailedTurnDoesNotEndPersistentSession()
    {
        var script = Path.Combine(Folder, "fake-droid.ps1");
        var shim = Path.Combine(Folder, "droid.cmd");
        await File.WriteAllTextAsync(script, """
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $turn = 0
            while (($line = [Console]::In.ReadLine()) -ne $null) {
              $request = $line | ConvertFrom-Json
              if ($request.method -eq 'droid.initialize_session') {
                [Console]::Out.WriteLine((@{id=$request.id; result=@{session=@{settings=@{modelId='fake-droid'}}}} | ConvertTo-Json -Compress -Depth 6))
              } elseif ($request.method -eq 'droid.add_user_message') {
                $turn++
                [Console]::Out.WriteLine((@{id=$request.id; result=@{}} | ConvertTo-Json -Compress))
                if ($request.params.text -eq 'fail') {
                  [Console]::Out.WriteLine((@{params=@{notification=@{type='error'; message='turn failed on purpose'}}} | ConvertTo-Json -Compress -Depth 5))
                  [Console]::Out.WriteLine((@{params=@{notification=@{type='agent_turn_completed'; reason='error'; durationMs=5}}} | ConvertTo-Json -Compress -Depth 5))
                } else {
                  [Console]::Out.WriteLine((@{params=@{notification=@{type='assistant_text_delta'; textDelta=("turn${turn}:" + $request.params.text)}}} | ConvertTo-Json -Compress -Depth 5))
                  [Console]::Out.WriteLine((@{params=@{notification=@{type='agent_turn_completed'; reason='completed'; durationMs=5}}} | ConvertTo-Json -Compress -Depth 5))
                }
              } elseif ($request.method -eq 'droid.get_context_stats') {
                [Console]::Out.WriteLine((@{id=$request.id; result=@{used=20; limit=2000}} | ConvertTo-Json -Compress -Depth 4))
              }
              [Console]::Out.Flush()
            }
            """);
        await File.WriteAllTextAsync(shim, "@powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"%~dp0fake-droid.ps1\"\r\n");

        var settings = new AppSettings
        {
            Engine = "droid",
            DroidPath = shim,
            WorkingDirectory = Folder,
        };
        await using var engine = new PersistentDroidEngine();
        var logs = new List<string>();
        engine.Signal += signal =>
        {
            if (signal is EngineSignal.Log(_, var text))
                logs.Add(text);
        };

        var failed = await engine.SendAsync(
                new EngineRequest("fail", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);
        var recovered = await engine.SendAsync(
                new EngineRequest("recover", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);

        Assert.Equal(EngineTurnStatus.Failed, failed.Status);
        Assert.True(failed.Error == "turn failed on purpose",
            failed.Error + Environment.NewLine + string.Join(Environment.NewLine, logs));
        Assert.Equal(EngineTurnStatus.Completed, recovered.Status);
        Assert.Equal("turn2:recover", recovered.Text);
        Assert.Equal("fake-droid", recovered.Model);
    }

    [Fact]
    public async Task DroidEngine_ResetRelaunchesAndUsesReplacementProcess()
    {
        var launches = Path.Combine(Folder, "launches.txt");
        var script = Path.Combine(Folder, "resettable-droid.ps1");
        var shim = Path.Combine(Folder, "droid-reset.cmd");
        var scriptBody = """
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $count = if (Test-Path '__LAUNCHES__') { [int](Get-Content '__LAUNCHES__') } else { 0 }
            $count++
            Set-Content '__LAUNCHES__' $count
            while (($line = [Console]::In.ReadLine()) -ne $null) {
              $request = $line | ConvertFrom-Json
              if ($request.method -eq 'droid.initialize_session') {
                [Console]::Out.WriteLine((@{id=$request.id; result=@{}} | ConvertTo-Json -Compress))
              } elseif ($request.method -eq 'droid.add_user_message') {
                [Console]::Out.WriteLine((@{id=$request.id; result=@{}} | ConvertTo-Json -Compress))
                [Console]::Out.WriteLine((@{params=@{notification=@{type='assistant_text_delta'; textDelta=("launch${count}:" + $request.params.text)}}} | ConvertTo-Json -Compress -Depth 5))
                [Console]::Out.WriteLine((@{params=@{notification=@{type='agent_turn_completed'; reason='completed'}}} | ConvertTo-Json -Compress -Depth 5))
              } elseif ($request.method -eq 'droid.get_context_stats') {
                [Console]::Out.WriteLine((@{id=$request.id; result=@{used=1; limit=100}} | ConvertTo-Json -Compress -Depth 4))
              }
              [Console]::Out.Flush()
            }
            """.Replace("__LAUNCHES__", launches.Replace("'", "''"));
        await File.WriteAllTextAsync(script, scriptBody);
        await File.WriteAllTextAsync(shim,
            "@powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"%~dp0resettable-droid.ps1\"\r\n");

        var settings = new AppSettings
        {
            Engine = "droid",
            DroidPath = shim,
            WorkingDirectory = Folder,
        };
        await using var engine = new PersistentDroidEngine();

        var first = await engine.SendAsync(
                new EngineRequest("before", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);
        await engine.ResetAsync().WaitAsync(ProcessTimeout);
        var second = await engine.SendAsync(
                new EngineRequest("after", Array.Empty<AttachedImage>(), settings), Guid.NewGuid())
            .WaitAsync(ProcessTimeout);

        Assert.Equal(EngineTurnStatus.Completed, first.Status);
        Assert.Equal("launch1:before", first.Text);
        Assert.Equal(EngineTurnStatus.Completed, second.Status);
        Assert.Equal("launch2:after", second.Text);
        Assert.Equal("2", (await File.ReadAllTextAsync(launches)).Trim());
    }
}
