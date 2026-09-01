using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace AskDroid.Views;

/// <summary>
/// Small dependency-free Markdown renderer for the HUD answer surface.
/// Streaming updates are batched by HudWindow before this is called.
/// </summary>
internal static partial class MarkdownRenderer
{
    private static readonly Regex InlinePattern = InlineMarkdown();

    public static FlowDocument Render(string markdown, Brush? defaultBrush)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontSize = 14,
            LineHeight = 21,
        };

        if (string.IsNullOrEmpty(markdown))
            return document;

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        Paragraph? paragraph = null;
        var inCodeBlock = false;
        var code = new StringBuilder();

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inCodeBlock)
                {
                    document.Blocks.Add(new Paragraph(new Run(code.ToString()))
                    {
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        Background = new SolidColorBrush(Color.FromArgb(18, 27, 38, 53)),
                        Padding = new Thickness(8),
                    });
                    code.Clear();
                }
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                code.AppendLine(line);
                continue;
            }

            if (TryAddSpecialLine(document, line, defaultBrush))
            {
                paragraph = null;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                paragraph = null;
                continue;
            }

            paragraph ??= new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            AddInline(paragraph.Inlines, line, defaultBrush);
            paragraph.Inlines.Add(new LineBreak());
            if (!document.Blocks.Contains(paragraph))
                document.Blocks.Add(paragraph);
        }

        if (inCodeBlock && code.Length > 0)
            document.Blocks.Add(new Paragraph(new Run(code.ToString()))
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                Padding = new Thickness(8),
            });

        return document;
    }

    private static bool TryAddSpecialLine(FlowDocument document, string line, Brush? brush)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            document.Blocks.Add(new Paragraph(new Bold(new Run(trimmed[2..])))
            {
                FontSize = 20,
                Margin = new Thickness(0, 0, 0, 8),
                Foreground = brush,
            });
            return true;
        }

        if (trimmed.StartsWith("## ", StringComparison.Ordinal) ||
            trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            var text = trimmed[(trimmed.IndexOf(' ') + 1)..];
            document.Blocks.Add(new Paragraph(new Bold(new Run(text)))
            {
                FontSize = trimmed.StartsWith("## ", StringComparison.Ordinal) ? 17 : 15,
                Margin = new Thickness(0, 4, 0, 6),
                Foreground = brush,
            });
            return true;
        }

        if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
            trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            var itemParagraph = new Paragraph();
            AddInline(itemParagraph.Inlines, trimmed[2..], brush);
            var listItem = new ListItem(itemParagraph);
            var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 6) };
            list.ListItems.Add(listItem);
            document.Blocks.Add(list);
            return true;
        }

        if (Regex.IsMatch(trimmed, @"^\d+\.\s"))
        {
            var text = trimmed[(trimmed.IndexOf('.') + 2)..];
            var itemParagraph = new Paragraph();
            AddInline(itemParagraph.Inlines, text, brush);
            var listItem = new ListItem(itemParagraph);
            var list = new List { MarkerStyle = TextMarkerStyle.Decimal, Margin = new Thickness(0, 0, 0, 6) };
            list.ListItems.Add(listItem);
            document.Blocks.Add(list);
            return true;
        }

        return false;
    }

    private static void AddInline(InlineCollection inlines, string text, Brush? brush)
    {
        var position = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > position)
                inlines.Add(new Run(text[position..match.Index]) { Foreground = brush });

            if (match.Groups[1].Success)
                inlines.Add(new Bold(new Run(match.Groups[2].Value)) { Foreground = brush });
            else if (match.Groups[3].Success)
                inlines.Add(new Italic(new Run(match.Groups[4].Value)) { Foreground = brush });
            else
                inlines.Add(new Run(match.Groups[6].Value)
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    Foreground = brush,
                });

            position = match.Index + match.Length;
        }

        if (position < text.Length)
            inlines.Add(new Run(text[position..]) { Foreground = brush });
    }

    [GeneratedRegex(@"(\*\*(.+?)\*\*)|(\*(.+?)\*)|(`(.+?)`)")]
    private static partial Regex InlineMarkdown();
}
