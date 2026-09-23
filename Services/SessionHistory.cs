using System.IO;
using System.Text.Json;

namespace AskDroid.Services;

internal sealed record SessionSummary(
    EngineKind Engine,
    string ResumeReference,
    string Title,
    string? FirstPrompt,
    DateTimeOffset LastActivity,
    string WorkingDirectory,
    int MessageCount)
{
    public bool IsAvailable => Directory.Exists(WorkingDirectory) &&
        (Engine != EngineKind.Pi || File.Exists(ResumeReference));

    public bool IsInWorkspace(string workspace) =>
        SessionHistory.PathsEqual(WorkingDirectory, workspace);
}

internal sealed class SessionHistory
{
    private const int MaximumSessions = 100;
    private sealed record Candidate(
        string Path,
        string ResumeReference,
        string? HeaderTitle,
        string WorkingDirectory,
        DateTimeOffset LastActivity);

    private readonly string _piRoot;
    private readonly string _droidRoot;

    public SessionHistory(string? piRoot = null, string? droidRoot = null)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _piRoot = piRoot ?? Path.Combine(profile, ".pi", "agent", "sessions");
        _droidRoot = droidRoot ?? Path.Combine(profile, ".factory", "sessions");
    }

    public Task<IReadOnlyList<SessionSummary>> DiscoverAsync(
        EngineKind engine,
        string workspace,
        bool includeOtherWorkspaces,
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<SessionSummary>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = engine == EngineKind.Pi ? _piRoot : _droidRoot;
            if (!Directory.Exists(root))
                return Array.Empty<SessionSummary>();

            var candidates = new List<Candidate>();
            var enumerationOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
            };
            foreach (var path in Directory.EnumerateFiles(root, "*.jsonl", enumerationOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = ReadCandidate(engine, path);
                if (candidate is null ||
                    (!includeOtherWorkspaces && !PathsEqual(candidate.WorkingDirectory, workspace)))
                    continue;
                candidates.Add(candidate);
            }

            var selected = candidates
                .GroupBy(candidate => engine == EngineKind.Droid
                    ? candidate.ResumeReference
                    : Path.GetFullPath(candidate.ResumeReference),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group.MaxBy(candidate => candidate.LastActivity)!)
                .OrderByDescending(candidate => candidate.LastActivity)
                .ThenBy(candidate => candidate.ResumeReference, StringComparer.OrdinalIgnoreCase)
                .Take(MaximumSessions)
                .ToArray();

            var sessions = new List<SessionSummary>(selected.Length);
            foreach (var candidate in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var session = engine == EngineKind.Pi
                    ? ReadPi(candidate)
                    : ReadDroid(candidate);
                if (session is not null)
                    sessions.Add(session);
            }
            return sessions;
        }, cancellationToken);

    internal static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left.TrimEnd('\r', '\n', '\\', '/'),
                right.TrimEnd('\r', '\n', '\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static Candidate? ReadCandidate(EngineKind engine, string path)
    {
        try
        {
            if (engine == EngineKind.Droid && IsArchived(path))
                return null;

            using var lines = File.ReadLines(path).GetEnumerator();
            if (!lines.MoveNext() || !TryParse(lines.Current, out var header))
                return null;

            using (header)
            {
                var root = header.RootElement;
                var expectedType = engine == EngineKind.Pi ? "session" : "session_start";
                if (String(root, "type") != expectedType)
                    return null;

                var id = String(root, "id");
                var cwd = String(root, "cwd");
                if (string.IsNullOrWhiteSpace(cwd) ||
                    (engine == EngineKind.Pi && string.IsNullOrWhiteSpace(id)))
                    return null;

                return new Candidate(
                    path,
                    engine == EngineKind.Pi ? path : Path.GetFileNameWithoutExtension(path),
                    engine == EngineKind.Droid ? String(root, "title")?.Trim() : null,
                    cwd,
                    File.GetLastWriteTimeUtc(path));
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SessionSummary? ReadPi(Candidate candidate)
    {
        try
        {
            using var lines = File.ReadLines(candidate.Path).GetEnumerator();
            if (!lines.MoveNext())
                return null;

            string? name = null;
            string? firstPrompt = null;
            var messageCount = 0;
            while (lines.MoveNext())
            {
                if (!TryParse(lines.Current, out var document))
                    continue;
                using (document)
                {
                    var entry = document.RootElement;
                    var type = String(entry, "type");
                    if (type == "session_info")
                        name = String(entry, "name")?.Trim();
                    if (type != "message")
                        continue;
                    messageCount++;
                    firstPrompt ??= UserPrompt(entry);
                }
            }

            return new SessionSummary(
                EngineKind.Pi,
                candidate.ResumeReference,
                DisplayTitle(name, firstPrompt),
                firstPrompt,
                candidate.LastActivity,
                candidate.WorkingDirectory,
                messageCount);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SessionSummary? ReadDroid(Candidate candidate)
    {
        try
        {
            using var lines = File.ReadLines(candidate.Path).GetEnumerator();
            if (!lines.MoveNext())
                return null;

            string? firstPrompt = null;
            var messageCount = 0;
            while (lines.MoveNext())
            {
                if (!TryParse(lines.Current, out var document))
                    continue;
                using (document)
                {
                    var entry = document.RootElement;
                    if (String(entry, "type") != "message")
                        continue;
                    messageCount++;
                    firstPrompt ??= UserPrompt(entry);
                }
            }

            return new SessionSummary(
                EngineKind.Droid,
                candidate.ResumeReference,
                DisplayTitle(candidate.HeaderTitle, firstPrompt),
                firstPrompt,
                candidate.LastActivity,
                candidate.WorkingDirectory,
                messageCount);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsArchived(string path)
    {
        var settingsPath = Path.ChangeExtension(path, ".settings.json");
        if (!File.Exists(settingsPath))
            return false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
            return document.RootElement.TryGetProperty("archivedAt", out var archived) &&
                   archived.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;
        }
        catch
        {
            return false;
        }
    }

    private static string? UserPrompt(JsonElement entry)
    {
        if (!entry.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.Object ||
            String(message, "role") != "user" ||
            !message.TryGetProperty("content", out var content))
            return null;

        if (content.ValueKind == JsonValueKind.String)
            return Clean(content.GetString());
        if (content.ValueKind != JsonValueKind.Array)
            return null;
        return Clean(string.Join(" ", content.EnumerateArray()
            .Where(block => block.ValueKind == JsonValueKind.Object && String(block, "type") == "text")
            .Select(block => String(block, "text"))
            .Where(text => !string.IsNullOrWhiteSpace(text))));
    }

    private static string DisplayTitle(string? title, string? prompt)
    {
        var value = Clean(title) ?? Clean(prompt) ?? "Untitled session";
        return value.Length <= 72 ? value : value[..72].TrimEnd() + "…";
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool TryParse(string line, out JsonDocument document)
    {
        try
        {
            document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return true;
            document.Dispose();
            document = null!;
            return false;
        }
        catch (JsonException)
        {
            document = null!;
            return false;
        }
    }
}
