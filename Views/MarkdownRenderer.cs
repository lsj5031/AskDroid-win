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
        FontFamily? codeFontFamily = null,
        Brush? tableBorderBrush = null)
    {
        codeBackgroundBrush ??= FindApplicationResource<Brush>("CodeBackgroundBrush");
        codeFontFamily ??= FindApplicationResource<FontFamily>("CodeFontFamily");
        tableBorderBrush ??= FindApplicationResource<Brush>("FieldBorderBrush");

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

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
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

            if (TryCreateTable(
                    lines,
                    lineIndex,
                    defaultBrush,
                    tableBorderBrush,
                    codeFontFamily,
                    out var table,
                    out var consumedLines))
            {
                paragraph = null;
                list = null;
                document.Blocks.Add(table);
                lineIndex += consumedLines - 1;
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

    private static bool TryCreateTable(
        string[] lines,
        int startIndex,
        Brush? brush,
        Brush? borderBrush,
        FontFamily? codeFontFamily,
        out Table table,
        out int consumedLines)
    {
        table = null!;
        consumedLines = 0;
        if (startIndex + 1 >= lines.Length)
            return false;

        var headers = ParseTableCells(lines[startIndex], out var headerHasSeparator);
        var delimiters = ParseTableCells(lines[startIndex + 1], out var delimiterHasSeparator);
        if ((!headerHasSeparator && !delimiterHasSeparator) ||
            headers.Count == 0 ||
            headers.Count != delimiters.Count)
            return false;

        var alignments = new TextAlignment[delimiters.Count];
        for (var column = 0; column < delimiters.Count; column++)
        {
            if (!TryParseTableAlignment(delimiters[column], out alignments[column]))
                return false;
        }

        var rows = new List<IReadOnlyList<string>>();
        var lineIndex = startIndex + 2;
        while (lineIndex < lines.Length && !string.IsNullOrWhiteSpace(lines[lineIndex]))
        {
            var cells = ParseTableCells(lines[lineIndex], out var hasSeparator);
            if (!hasSeparator)
                break;
            rows.Add(cells);
            lineIndex++;
        }

        table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 4, 0, 10),
        };
        for (var column = 0; column < headers.Count; column++)
            table.Columns.Add(new TableColumn());

        var rowGroup = new TableRowGroup();
        table.RowGroups.Add(rowGroup);
        AddTableRow(
            rowGroup,
            headers,
            headers.Count,
            alignments,
            brush,
            borderBrush,
            codeFontFamily,
            isHeader: true);
        foreach (var row in rows)
        {
            AddTableRow(
                rowGroup,
                row,
                headers.Count,
                alignments,
                brush,
                borderBrush,
                codeFontFamily,
                isHeader: false);
        }

        consumedLines = lineIndex - startIndex;
        return true;
    }

    private static void AddTableRow(
        TableRowGroup rowGroup,
        IReadOnlyList<string> values,
        int columnCount,
        IReadOnlyList<TextAlignment> alignments,
        Brush? brush,
        Brush? borderBrush,
        FontFamily? codeFontFamily,
        bool isHeader)
    {
        var row = new TableRow();
        for (var column = 0; column < columnCount; column++)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                TextAlignment = alignments[column],
            };
            var value = column < values.Count ? values[column] : string.Empty;
            if (isHeader)
            {
                var bold = new Bold();
                AddInline(bold.Inlines, value, brush, codeFontFamily);
                paragraph.Inlines.Add(bold);
            }
            else
            {
                AddInline(paragraph.Inlines, value, brush, codeFontFamily);
            }

            var cell = new TableCell(paragraph)
            {
                Padding = new Thickness(7, 5, 7, 5),
            };
            if (borderBrush is not null)
            {
                cell.BorderBrush = borderBrush;
                cell.BorderThickness = new Thickness(
                    0,
                    0,
                    column < columnCount - 1 ? 1 : 0,
                    1);
            }
            row.Cells.Add(cell);
        }
        rowGroup.Rows.Add(row);
    }

    private static List<string> ParseTableCells(string line, out bool hasSeparator)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var trimmed = line.Trim();
        var inCode = false;
        hasSeparator = false;

        for (var index = 0; index < trimmed.Length; index++)
        {
            var character = trimmed[index];
            if (character == '\\' &&
                index + 1 < trimmed.Length &&
                trimmed[index + 1] == '|')
            {
                cell.Append('|');
                index++;
                continue;
            }

            if (character == '`')
            {
                inCode = !inCode;
                cell.Append(character);
                continue;
            }

            if (character == '|' && !inCode)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                hasSeparator = true;
                continue;
            }

            cell.Append(character);
        }
        cells.Add(cell.ToString().Trim());

        if (trimmed.StartsWith('|') && cells.Count > 0 && cells[0].Length == 0)
            cells.RemoveAt(0);
        if (EndsWithUnescapedPipe(trimmed) && cells.Count > 0 && cells[^1].Length == 0)
            cells.RemoveAt(cells.Count - 1);
        return cells;
    }

    private static bool EndsWithUnescapedPipe(string text)
    {
        if (!text.EndsWith('|'))
            return false;

        var slashCount = 0;
        for (var index = text.Length - 2; index >= 0 && text[index] == '\\'; index--)
            slashCount++;
        return slashCount % 2 == 0;
    }

    private static bool TryParseTableAlignment(string delimiter, out TextAlignment alignment)
    {
        var value = delimiter.Trim();
        var alignLeft = value.StartsWith(':');
        var alignRight = value.EndsWith(':');
        var start = alignLeft ? 1 : 0;
        var end = alignRight ? value.Length - 1 : value.Length;
        if (end - start < 3)
        {
            alignment = TextAlignment.Left;
            return false;
        }
        for (var index = start; index < end; index++)
        {
            if (value[index] != '-')
            {
                alignment = TextAlignment.Left;
                return false;
            }
        }

        alignment = alignLeft && alignRight
            ? TextAlignment.Center
            : alignRight
                ? TextAlignment.Right
                : TextAlignment.Left;
        return true;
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
