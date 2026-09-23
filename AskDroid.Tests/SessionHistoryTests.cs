using System.IO;
using System.Text.Json;
using AskDroid.Services;
using AskDroid.Views;
using Xunit;

namespace AskDroid.Tests;

public sealed class SessionHistoryTests : TempDirFixture
{
    [Fact]
    public async Task PiDiscovery_UsesLatestNameAndFirstUserPromptWhileSkippingCorruptEntries()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(Folder, "current")).FullName;
        var otherWorkspace = Directory.CreateDirectory(Path.Combine(Folder, "other")).FullName;
        var piRoot = Directory.CreateDirectory(Path.Combine(Folder, "pi")).FullName;
        var currentPath = WriteSession(piRoot, "current.jsonl",
            Json(new { type = "session", version = 3, id = "pi-current", timestamp = "2026-09-20T01:00:00Z", cwd = workspace }),
            Json(new { type = "message", id = "a", timestamp = "2026-09-20T01:01:00Z", message = new { role = "assistant", content = new[] { new { type = "text", text = "Not the title" } } } }),
            "{broken",
            Json(new { type = "message", id = "u", timestamp = "2026-09-20T01:02:00Z", message = new { role = "user", content = new object[] { new { type = "text", text = "  Diagnose   the cache race  " }, new { type = "image", data = "x" } } } }),
            Json(new { type = "session_info", id = "n1", name = "Old name" }),
            Json(new { type = "session_info", id = "n2", name = "Cache race follow-up" }));
        WriteSession(piRoot, "other.jsonl",
            Json(new { type = "session", version = 3, id = "pi-other", timestamp = "2026-09-21T01:00:00Z", cwd = otherWorkspace }),
            Json(new { type = "message", id = "u2", message = new { role = "user", content = "Other prompt" } }));
        WriteSession(piRoot, "invalid.jsonl", "{not-json", Json(new { type = "message" }));
        File.SetLastWriteTimeUtc(currentPath, new DateTime(2026, 9, 20, 2, 0, 0, DateTimeKind.Utc));

        var history = new SessionHistory(piRoot, Path.Combine(Folder, "droid"));
        var sessions = await history.DiscoverAsync(EngineKind.Pi, workspace, includeOtherWorkspaces: false);

        var session = Assert.Single(sessions);
        Assert.Equal("Cache race follow-up", session.Title);
        Assert.Equal("Diagnose the cache race", session.FirstPrompt);
        Assert.Equal(2, session.MessageCount);
        Assert.Equal(currentPath, session.ResumeReference);
        Assert.True(session.IsAvailable);
    }

    [Fact]
    public async Task DroidDiscovery_SupportsAllWorkspacesAndSkipsArchivedAndMalformedSessions()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(Folder, "current")).FullName;
        var otherWorkspace = Directory.CreateDirectory(Path.Combine(Folder, "other")).FullName;
        var droidRoot = Directory.CreateDirectory(Path.Combine(Folder, "droid")).FullName;
        var currentPath = WriteSession(droidRoot, "current-id.jsonl",
            Json(new { type = "session_start", title = "Fix login", cwd = workspace }),
            Json(new { type = "message", id = "u", message = new { role = "user", content = new[] { new { type = "text", text = "First current prompt" } } } }),
            "not json",
            Json(new { type = "message", id = "a", message = new { role = "assistant", content = new[] { new { type = "text", text = "Answer" } } } }));
        var otherPath = WriteSession(droidRoot, "other-id.jsonl",
            Json(new { type = "session_start", id = "other-id", title = "", cwd = otherWorkspace }),
            Json(new { type = "message", id = "u2", message = new { role = "user", content = new[] { new { type = "text", text = "Review the release plan" } } } }));
        var archivedPath = WriteSession(droidRoot, "archived-id.jsonl",
            Json(new { type = "session_start", id = "archived-id", title = "Archived", cwd = workspace }));
        File.WriteAllText(Path.ChangeExtension(archivedPath, ".settings.json"), "{\"archivedAt\":\"2026-09-01T00:00:00Z\"}");
        WriteSession(droidRoot, "malformed.jsonl", Json(new { type = "message", cwd = workspace }));
        File.SetLastWriteTimeUtc(currentPath, new DateTime(2026, 9, 20, 1, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(otherPath, new DateTime(2026, 9, 21, 1, 0, 0, DateTimeKind.Utc));

        var history = new SessionHistory(Path.Combine(Folder, "pi"), droidRoot);
        var current = await history.DiscoverAsync(EngineKind.Droid, workspace, includeOtherWorkspaces: false);
        var all = await history.DiscoverAsync(EngineKind.Droid, workspace, includeOtherWorkspaces: true);

        Assert.Equal("current-id", Assert.Single(current).ResumeReference);
        Assert.Equal(new[] { "other-id", "current-id" }, all.Select(session => session.ResumeReference));
        Assert.Equal("Review the release plan", all[0].Title);
        Assert.Equal(2, all[1].MessageCount);
    }

    [Fact]
    public async Task Discovery_ReturnsStaleCrossWorkspaceSessionAsUnavailableWithoutCreatingItsDirectory()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(Folder, "current")).FullName;
        var missing = Path.Combine(Folder, "deleted-workspace");
        var piRoot = Directory.CreateDirectory(Path.Combine(Folder, "pi")).FullName;
        WriteSession(piRoot, "stale.jsonl",
            Json(new { type = "session", version = 3, id = "stale", timestamp = "2026-09-20T01:00:00Z", cwd = missing }),
            Json(new { type = "message", id = "u", message = new { role = "user", content = "Stale prompt" } }));

        var sessions = await new SessionHistory(piRoot, Path.Combine(Folder, "droid"))
            .DiscoverAsync(EngineKind.Pi, workspace, includeOtherWorkspaces: true);

        Assert.False(Assert.Single(sessions).IsAvailable);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task Discovery_FullyReturnsOnlyTheNewestHundredEligibleSessions()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(Folder, "current")).FullName;
        var piRoot = Directory.CreateDirectory(Path.Combine(Folder, "pi"));
        for (var index = 0; index < 105; index++)
        {
            var path = WriteSession(piRoot.FullName, $"session-{index:D3}.jsonl",
                Json(new { type = "session", id = $"pi-{index}", cwd = workspace }),
                Json(new { type = "message", message = new { role = "user", content = $"Prompt {index}" } }));
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(index));
        }

        var sessions = await new SessionHistory(piRoot.FullName, Path.Combine(Folder, "droid"))
            .DiscoverAsync(EngineKind.Pi, workspace, includeOtherWorkspaces: false);

        Assert.Equal(100, sessions.Count);
        Assert.Equal("Prompt 104", sessions[0].Title);
        Assert.Equal("Prompt 5", sessions[^1].Title);
        Assert.DoesNotContain(sessions, session => session.Title == "Prompt 4");
    }

    [Fact]
    public void ActivityFormatting_UsesLocalCalendarBoundaries()
    {
        var localDate = new DateTime(2026, 9, 22, 13, 0, 0, DateTimeKind.Unspecified);
        var now = new DateTimeOffset(localDate, TimeZoneInfo.Local.GetUtcOffset(localDate));

        Assert.Equal(now.AddMinutes(-30).ToString("h:mm tt"),
            SessionHistoryWindow.FormatActivity(now.AddMinutes(-30), now));
        Assert.Equal("Yesterday", SessionHistoryWindow.FormatActivity(now.AddDays(-1), now));
        Assert.Equal("20 Sep", SessionHistoryWindow.FormatActivity(now.AddDays(-2), now));
        Assert.Equal("22 Sep 2025", SessionHistoryWindow.FormatActivity(now.AddYears(-1), now));
    }

    private static string WriteSession(string root, string name, params string[] lines)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        return path;
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);
}
