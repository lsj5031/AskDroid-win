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

    public static FlowDocument Render(
        string markdown,
        Brush? defaultBrush,
        Brush? codeBackgroundBrush = null,
        FontFamily? codeFontFamily = null)
    {
        codeBackgroundBrush ??= FindApplicationResource<Brush>("CodeBackgroundBrush");
        codeFontFamily ??= FindApplicationResource<FontFamily>("CodeFontFamily");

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
        List? list = null;
        var inCodeBlock = false;
        var code = new StringBuilder();

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                paragraph = null;
                list = null;
                if (inCodeBlock)
                {
                    document.Blocks.Add(CreateCodeBlock(
                        code.ToString(),
                        codeBackgroundBrush,
                        codeFontFamily));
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

            if (TryAddSpecialLine(
                    document,
                    line,
                    defaultBrush,
                    codeFontFamily,
                    ref list))
            {
                paragraph = null;
                continue;
            }

            list = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                paragraph = null;
                continue;
            }

            paragraph ??= new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            AddInline(paragraph.Inlines, line, defaultBrush, codeFontFamily);
            paragraph.Inlines.Add(new LineBreak());
            if (!document.Blocks.Contains(paragraph))
                document.Blocks.Add(paragraph);
        }

        if (inCodeBlock && code.Length > 0)
            document.Blocks.Add(CreateCodeBlock(
                code.ToString(),
                codeBackgroundBrush,
                codeFontFamily));

        return document;
    }

    private static bool TryAddSpecialLine(
        FlowDocument document,
        string line,
        Brush? brush,
        FontFamily? codeFontFamily,
        ref List? list)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
            trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            AddListItem(
                document,
                ref list,
                TextMarkerStyle.Disc,
                trimmed[2..],
                brush,
                codeFontFamily);
            return true;
        }

        if (Regex.IsMatch(trimmed, @"^\d+\.\s"))
        {
            var text = trimmed[(trimmed.IndexOf('.') + 2)..];
            AddListItem(
                document,
                ref list,
                TextMarkerStyle.Decimal,
                text,
                brush,
                codeFontFamily);
            return true;
        }

        list = null;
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

        return false;
    }

    private static void AddListItem(
        FlowDocument document,
        ref List? list,
        TextMarkerStyle markerStyle,
        string text,
        Brush? brush,
        FontFamily? codeFontFamily)
    {
        if (list is null || list.MarkerStyle != markerStyle)
        {
            list = new List
            {
                MarkerStyle = markerStyle,
                Margin = new Thickness(0, 0, 0, 6),
            };
            document.Blocks.Add(list);
        }

        var itemParagraph = new Paragraph { Margin = new Thickness(0) };
        AddInline(itemParagraph.Inlines, text, brush, codeFontFamily);
        list.ListItems.Add(new ListItem(itemParagraph));
    }

    private static void AddInline(
        InlineCollection inlines,
        string text,
        Brush? brush,
        FontFamily? codeFontFamily)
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
            {
                var codeRun = new Run(match.Groups[6].Value) { Foreground = brush };
                if (codeFontFamily is not null)
                    codeRun.FontFamily = codeFontFamily;
                inlines.Add(codeRun);
            }

            position = match.Index + match.Length;
        }

        if (position < text.Length)
            inlines.Add(new Run(text[position..]) { Foreground = brush });
    }

    [GeneratedRegex(@"(\*\*(.+?)\*\*)|(\*(.+?)\*)|(`(.+?)`)")]
    private static partial Regex InlineMarkdown();

    private static Paragraph CreateCodeBlock(
        string code,
        Brush? background,
        FontFamily? fontFamily)
    {
        var paragraph = new Paragraph(new Run(code))
        {
            Padding = new Thickness(8),
        };
        if (background is not null)
            paragraph.Background = background;
        if (fontFamily is not null)
            paragraph.FontFamily = fontFamily;
        return paragraph;
    }

    private static T? FindApplicationResource<T>(object key) where T : class
    {
        try
        {
            return Application.Current?.TryFindResource(key) as T;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
