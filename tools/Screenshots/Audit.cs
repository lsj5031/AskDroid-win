using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace AskDroid.Screenshots;

/// <summary>
/// Turns the layout snapshot of every capture into objective UI checks:
/// contrast, hit-target size, truncation, clipping and frame overflow.
/// </summary>
internal static class Audit
{
    public static void Write(IReadOnlyList<CaptureResult> results, PerformanceReport performance, string directory)
    {
        WriteLayoutJson(results, directory);
        WriteAuditMarkdown(results, performance, directory);
        WriteGallery(results, directory);
        ContactSheet.Write(results, directory);
    }

    private static void WriteGallery(IReadOnlyList<CaptureResult> results, string directory)
    {
        var markdown = new StringBuilder();
        markdown.AppendLine("# AskDroid screen gallery");
        markdown.AppendLine();
        markdown.AppendLine($"{results.Count} offscreen captures at 96 DPI (plus one 150% frame). " +
                            "Open any image at full size to inspect spacing, contrast and clipping.");
        markdown.AppendLine();

        foreach (var group in results.GroupBy(result => result.Group))
        {
            markdown.AppendLine($"## {group.Key}");
            markdown.AppendLine();
            markdown.AppendLine("| Screen | Light | Dark |");
            markdown.AppendLine("| --- | --- | --- |");

            foreach (var light in group.Where(result => !result.Id.EndsWith("-dark", StringComparison.Ordinal)))
            {
                var dark = group.FirstOrDefault(result => result.Id == light.Id + "-dark");
                markdown.AppendLine(
                    $"| **{Escape(light.Title)}**<br/>{Escape(light.Notes)} | " +
                    $"![{light.Id}]({light.PngPath}) | " +
                    (dark is null ? "—" : $"![{dark.Id}]({dark.PngPath})") + " |");
            }

            markdown.AppendLine();
        }

        File.WriteAllText(Path.Combine(directory, "gallery.md"), markdown.ToString());
    }

    private static void WriteLayoutJson(IReadOnlyList<CaptureResult> results, string directory)
    {
        var payload = results.Select(result => new
        {
            id = result.Id,
            title = result.Title,
            width = Math.Round(result.Width, 1),
            height = Math.Round(result.Height, 1),
            captureMs = Math.Round(result.CaptureMs, 2),
            inkRatio = Math.Round(result.OpaquePixels / (double)(result.PixelWidth * result.PixelHeight), 3),
            file = result.PngPath,
            elements = result.Elements.Select(element => new
            {
                kind = element.Kind,
                type = element.Type,
                name = element.Name,
                x = Math.Round(element.Bounds.X, 1),
                y = Math.Round(element.Bounds.Y, 1),
                w = Math.Round(element.Bounds.Width, 1),
                h = Math.Round(element.Bounds.Height, 1),
                fontSize = element.FontSize,
                fontWeight = element.FontWeight,
                text = element.Text,
                foreground = element.Foreground,
                background = element.Background,
                opacity = Math.Round(element.Opacity, 3),
                enabled = element.Enabled,
                truncated = element.Truncated,
                clipped = element.Clipped,
                note = element.Note,
                contrast = element.Contrast is null ? (double?)null : Math.Round(element.Contrast.Value, 2),
            }),
        });

        File.WriteAllText(
            Path.Combine(directory, "layout.json"),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteAuditMarkdown(
        IReadOnlyList<CaptureResult> results,
        PerformanceReport performance,
        string directory)
    {
        var markdown = new StringBuilder();
        markdown.AppendLine("# Automated UI audit");
        markdown.AppendLine();
        markdown.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm} from {results.Count} offscreen captures " +
                            $"(light + dark, 96 DPI, en-US, Segoe UI Variable).");
        markdown.AppendLine();

        markdown.AppendLine("## Screen inventory");
        markdown.AppendLine();
        markdown.AppendLine("| Capture | Size (DIP) | Ink % | Nodes | Min text contrast | Low-contrast text | Truncated | Tiny targets | Capture |");
        markdown.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");

        foreach (var result in results)
        {
            var texts = result.Elements
                .Where(element => element.Enabled && element.Contrast is not null)
                .ToArray();
            var lowContrast = texts.Count(FailsContrast);
            var minContrast = texts.Length == 0 ? 0 : texts.Min(element => element.Contrast!.Value);
            var truncated = result.Elements.Count(element => element.Truncated);
            var tinyTargets = result.Elements.Count(element => IsTinyTarget(element));
            var ink = result.OpaquePixels * 100.0 / (result.PixelWidth * result.PixelHeight);
            markdown.AppendLine($"| `{result.Id}` | {result.Width:0}×{result.Height:0} | {ink:0.0}% | {result.Elements.Count} | " +
                                $"{minContrast:0.00}:1 | {lowContrast} | {truncated} | {tinyTargets} | {result.CaptureMs:0} ms |");
        }

        markdown.AppendLine();
        markdown.AppendLine(performance.Markdown);

        markdown.AppendLine();
        markdown.AppendLine("## WCAG AA contrast failures");
        markdown.AppendLine();
        markdown.AppendLine("Normal text needs 4.5:1, large text (≥24 DIP regular, or ≥18⅔ DIP bold) needs 3:1. " +
                            "Ratios are computed from the rendered foreground/background brushes, including inherited opacity.");
        markdown.AppendLine();

        var contrastFailures = results
            .SelectMany(result => result.Elements
                .Where(element => element.Enabled && element.Contrast is not null && FailsContrast(element))
                .Select(element => (result.Id, Element: element)))
            .OrderBy(item => item.Element.Contrast)
            .ToArray();

        if (contrastFailures.Length == 0)
        {
            markdown.AppendLine("None.");
        }
        else
        {
            markdown.AppendLine("| Capture | Element | Text | Ratio | Required | fg / bg |");
            markdown.AppendLine("| --- | --- | --- | ---: | ---: | --- |");
            foreach (var (id, element) in contrastFailures.Take(40))
            {
                var required = IsLargeText(element) ? 3.0 : 4.5;
                markdown.AppendLine(
                    $"| `{id}` | {element.Type}`{element.Name}` | {Escape(element.Text)} | " +
                    $"{element.Contrast:0.00}:1 | {required:0.0}:1 | `{element.Foreground}` / `{element.Background}` |");
            }

            if (contrastFailures.Length > 40)
                markdown.AppendLine($"| … | {contrastFailures.Length - 40} more | | | | |");
        }

        markdown.AppendLine();
        markdown.AppendLine("## Disabled-state text (informational, WCAG 1.4.3 exempts inactive controls)");
        markdown.AppendLine();
        var disabledText = results
            .SelectMany(result => result.Elements
                .Where(element => !element.Enabled && element.Contrast is not null && FailsContrast(element))
                .Select(element => (result.Id, Element: element)))
            .OrderBy(item => item.Element.Contrast)
            .ToArray();
        if (disabledText.Length == 0)
        {
            markdown.AppendLine("None.");
        }
        else
        {
            markdown.AppendLine("| Capture | Element | Text | Ratio | fg / bg |");
            markdown.AppendLine("| --- | --- | --- | ---: | --- |");
            foreach (var (id, element) in disabledText.Take(20))
            {
                markdown.AppendLine(
                    $"| `{id}` | {element.Type}`{element.Name}` | {Escape(element.Text)} | " +
                    $"{element.Contrast:0.00}:1 | `{element.Foreground}` / `{element.Background}` |");
            }
        }

        markdown.AppendLine();
        markdown.AppendLine("## Interactive targets below 24×24 DIP");
        markdown.AppendLine();
        var tiny = results
            .SelectMany(result => result.Elements
                .Where(IsTinyTarget)
                .Select(element => (result.Id, Element: element)))
            .GroupBy(item => $"{item.Element.Type}:{item.Element.Name}")
            .Select(group => new
            {
                Key = group.Key,
                Width = group.Min(item => item.Element.Bounds.Width),
                Height = group.Min(item => item.Element.Bounds.Height),
                Screens = group.Select(item => item.Id).Distinct().ToArray(),
            })
            .OrderBy(item => item.Width * item.Height)
            .ToArray();

        if (tiny.Length == 0)
        {
            markdown.AppendLine("None.");
        }
        else
        {
            markdown.AppendLine("| Control | Smallest size | Captures |");
            markdown.AppendLine("| --- | --- | --- |");
            foreach (var item in tiny)
                markdown.AppendLine($"| {item.Key} | {item.Width:0}×{item.Height:0} | {string.Join(", ", item.Screens.Select(id => $"`{id}`"))} |");
        }

        markdown.AppendLine();
        markdown.AppendLine("## Text that does not fit its box (ellipsis or hard clip)");
        markdown.AppendLine();
        var truncatedItems = results
            .SelectMany(result => result.Elements
                .Where(element => element.Truncated)
                .Select(element => (result.Id, Element: element)))
            .ToArray();

        if (truncatedItems.Length == 0)
        {
            markdown.AppendLine("None.");
        }
        else
        {
            markdown.AppendLine("| Capture | Element | Mode | Text | Box |");
            markdown.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var (id, element) in truncatedItems.Take(40))
            {
                markdown.AppendLine(
                    $"| `{id}` | {element.Type} `{element.Name}` | {element.Note} | {Escape(element.Text)} | " +
                    $"{element.Bounds.Width:0}×{element.Bounds.Height:0} |");
            }

            if (truncatedItems.Length > 40)
                markdown.AppendLine($"| … | {truncatedItems.Length - 40} more | | |");
        }

        markdown.AppendLine();
        markdown.AppendLine("## Elements clipped by layout");
        markdown.AppendLine();
        var clipped = results
            .SelectMany(result => result.Elements
                .Where(element => element.Clipped && !element.Scrolled && element.Opacity > 0.05)
                .Select(element => (result.Id, Element: element)))
            .ToArray();
        if (clipped.Length == 0)
        {
            markdown.AppendLine("None.");
        }
        else
        {
            markdown.AppendLine("| Capture | Element | Text | Box |");
            markdown.AppendLine("| --- | --- | --- | --- |");
            foreach (var (id, element) in clipped.Take(30))
            {
                markdown.AppendLine(
                    $"| `{id}` | {element.Type} `{element.Name}` | {Escape(element.Text)} | " +
                    $"{element.Bounds.Width:0}×{element.Bounds.Height:0} |");
            }
        }

        markdown.AppendLine();
        markdown.AppendLine("## Elements painted outside the captured frame");
        markdown.AppendLine();
        var outside = results
            .SelectMany(result => result.Elements
                .Where(element => !element.Scrolled &&
                                  (element.Bounds.Left < -0.5 || element.Bounds.Top < -0.5 ||
                                   element.Bounds.Right > result.Width + 0.5 ||
                                   element.Bounds.Bottom > result.Height + 0.5))
                .Select(element => (result.Id, Element: element, result.Width, result.Height)))
            .ToArray();
        markdown.AppendLine(outside.Length == 0
            ? "None."
            : string.Join(Environment.NewLine, outside.Take(20).Select(item =>
                $"- `{item.Id}` — {item.Element.Type} `{item.Element.Name}` at " +
                $"({item.Element.Bounds.X:0},{item.Element.Bounds.Y:0}) " +
                $"{item.Element.Bounds.Width:0}×{item.Element.Bounds.Height:0} " +
                $"inside a {item.Width:0}×{item.Height:0} frame")));

        File.WriteAllText(Path.Combine(directory, "audit.md"), markdown.ToString());
    }

    internal static bool FailsContrast(ElementInfo element) =>
        element.Contrast is { } ratio && ratio < (IsLargeText(element) ? 3.0 : 4.5);

    private static bool IsLargeText(ElementInfo element) =>
        element.FontSize >= 18 * 96.0 / 72 ||
        (element.FontSize >= 14 * 96.0 / 72 && element.FontWeight >= FontWeights.Bold.ToOpenTypeWeight());

    private static bool IsTinyTarget(ElementInfo element) =>
        element.Kind == "Control" &&
        element.Opacity > 0.05 &&
        (element.Bounds.Width < 23.5 || element.Bounds.Height < 23.5);

    private static string Escape(string? text) =>
        string.IsNullOrEmpty(text) ? "—" : text.Replace("|", "\\|");
}
