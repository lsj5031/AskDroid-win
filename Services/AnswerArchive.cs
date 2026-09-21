using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AskDroid.Services;

internal sealed record ArchivedTurn(
    string Question,
    string Answer,
    IReadOnlyList<AttachedImage> Images,
    string? DurationText);

internal sealed record ArchivedConversation(
    string MarkdownPath,
    IReadOnlyList<string> ImagePaths,
    string BaseName);

/// <summary>Persists finished answers (and any attached images) as Markdown.</summary>
internal static class AnswerArchive
{
    private static readonly string DefaultFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AskDroid", "answers");

    public static string? LastSavedFile { get; private set; }

    public static ArchivedConversation WriteConversation(
        string? archiveFolder,
        DateTimeOffset startedAt,
        IReadOnlyList<ArchivedTurn> turns,
        string? model,
        EngineKind engine,
        string? title,
        string? existingBase = null,
        string? defaultFolderOverride = null)
    {
        var folder = string.IsNullOrWhiteSpace(archiveFolder)
            ? (defaultFolderOverride ?? DefaultFolder)
            : archiveFolder.Trim();
        Directory.CreateDirectory(folder);

        var prefix = engine.BinaryName();
        var root = existingBase;
        if (string.IsNullOrWhiteSpace(root))
        {
            var safeTitle = SanitizeTitle(title);
            root = safeTitle.Length > 0
                ? $"{prefix}-{safeTitle}"
                : $"{prefix}-{startedAt.LocalDateTime:yyyy-MM-dd_HH-mm-ss}";
            root = UniqueBase(folder, root);
        }

        var imagePaths = new List<string>();
        var body = new StringBuilder()
            .AppendLine("# AskDroid")
            .AppendLine()
            .AppendLine($"- Asked: {startedAt:O}")
            .AppendLine($"- Engine: {engine.DisplayName()}");
        if (!string.IsNullOrWhiteSpace(model))
            body.AppendLine($"- Model: {model.Trim()}");
        if (!string.IsNullOrWhiteSpace(title))
            body.AppendLine($"- Title: {title.Trim()}");

        var imageNumber = 1;
        for (var index = 0; index < turns.Count; index++)
        {
            var turn = turns[index];
            body.AppendLine()
                .AppendLine($"## Turn {index + 1}");
            if (!string.IsNullOrWhiteSpace(turn.DurationText))
                body.AppendLine().AppendLine($"- Duration: {turn.DurationText}");
            body.AppendLine().AppendLine("### Question").AppendLine()
                .AppendLine(turn.Question.Trim());

            if (turn.Images.Count > 0)
            {
                body.AppendLine().AppendLine("### Images").AppendLine();
                foreach (var image in turn.Images)
                {
                    var name = $"{root}-{imageNumber++}.{image.FileExtension}";
                    var path = Path.Combine(folder, name);
                    AtomicWrite(path, image.Data);
                    imagePaths.Add(path);
                    body.AppendLine($"![]({Uri.EscapeDataString(name)})");
                }
            }

            body.AppendLine().AppendLine("### Answer").AppendLine()
                .AppendLine(turn.Answer.Trim());
        }

        var markdownPath = Path.Combine(folder, root + ".md");
        AtomicWrite(markdownPath, Encoding.UTF8.GetBytes(body.ToString()));
        LastSavedFile = markdownPath;
        return new ArchivedConversation(markdownPath, imagePaths, root);
    }

    public static string? Save(
        string? archiveFolder,
        string prompt,
        string answer,
        IReadOnlyList<AttachedImage>? images,
        string? model,
        double durationSeconds,
        string? defaultFolderOverride = null)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return null;

        try
        {
            var folder = string.IsNullOrWhiteSpace(archiveFolder)
                ? (defaultFolderOverride ?? DefaultFolder)
                : archiveFolder.Trim();
            Directory.CreateDirectory(folder);

            var stem = "droid-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var path = UniquePath(Path.Combine(folder, stem + ".md"));
            var baseName = Path.GetFileNameWithoutExtension(path);

            // Images land beside the answer as droid-…-1.png, like the original.
            var imageMarkdown = new StringBuilder();
            if (images is not null)
            {
                for (int i = 0; i < images.Count; i++)
                {
                    var name = $"{baseName}-{i + 1}.{images[i].FileExtension}";
                    File.WriteAllBytes(Path.Combine(folder, name), images[i].Data);
                    imageMarkdown.Append($"\n\n![attached]({Uri.EscapeDataString(name)})");
                }
            }

            var meta = string.IsNullOrEmpty(model)
                ? string.Empty
                : $"\n\n*{model} · {durationSeconds:F1}s*";

            var markdown =
                $"""
                # {DateTime.Now:yyyy-MM-dd HH:mm:ss}

                **Prompt**

                {prompt}

                **Answer**

                {answer}{imageMarkdown}{meta}
                """;

            File.WriteAllText(path, markdown);
            LastSavedFile = path;
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Answers finishing in the same second get a -2, -3 … suffix.</summary>
    private static string UniquePath(string candidate)
    {
        if (!File.Exists(candidate))
            return candidate;

        var folder = Path.GetDirectoryName(candidate) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(candidate);
        for (int i = 2; ; i++)
        {
            var next = Path.Combine(folder, $"{stem}-{i}.md");
            if (!File.Exists(next))
                return next;
        }
    }

    public static string FormatDuration(double durationSeconds)
    {
        if (durationSeconds < 60)
            return $"{durationSeconds:0.0}s";
        return $"{(int)durationSeconds / 60}m {(int)durationSeconds % 60}s";
    }

    internal static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var result = new StringBuilder();
        var lastWasSeparator = false;
        foreach (var character in title.Trim())
        {
            if (char.IsLetterOrDigit(character))
            {
                result.Append(character);
                lastWasSeparator = false;
            }
            else if (!lastWasSeparator && result.Length > 0)
            {
                result.Append('-');
                lastWasSeparator = true;
            }
            if (result.Length >= 40)
                break;
        }
        return result.ToString().Trim('-', '_');
    }

    private static string UniqueBase(string folder, string root)
    {
        if (!File.Exists(Path.Combine(folder, root + ".md")))
            return root;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{root}-{suffix}";
            if (!File.Exists(Path.Combine(folder, candidate + ".md")))
                return candidate;
        }
    }

    private static void AtomicWrite(string path, byte[] bytes)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
