using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AskDroid.Services;

/// <summary>Persists finished answers (and any attached images) as Markdown.</summary>
internal static class AnswerArchive
{
    private static readonly string DefaultFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AskDroid", "answers");

    public static string? LastSavedFile { get; private set; }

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
}
