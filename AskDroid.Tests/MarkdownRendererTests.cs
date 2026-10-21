using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AskDroid.Views;
using Xunit;
using DocumentList = System.Windows.Documents.List;

namespace AskDroid.Tests;

public class MarkdownRendererTests
{
    [Fact]
    public void Render_PlainProseSkipsInlineParsingAndKeepsOneRun()
    {
        var document = MarkdownRenderer.Render("Plain prose without any inline markers.", null);

        var paragraph = Assert.IsType<Paragraph>(Assert.Single(document.Blocks));
        var run = Assert.IsType<Run>(paragraph.Inlines.FirstInline);
        Assert.Equal("Plain prose without any inline markers.", run.Text);
        Assert.IsType<LineBreak>(paragraph.Inlines.LastInline);
    }

    [Fact]
    public void Render_ConsecutiveOrderedItemsShareOneNumberedList()
    {
        var codeFont = new FontFamily("Test Code Font");
        var document = MarkdownRenderer.Render(
            "1. first\n2. **second**\n3. `third`",
            null,
            codeFontFamily: codeFont);

        var list = Assert.IsType<DocumentList>(Assert.Single(document.Blocks));
        Assert.Equal(TextMarkerStyle.Decimal, list.MarkerStyle);
        Assert.Equal(3, list.ListItems.Count);

        var items = list.ListItems.Cast<ListItem>().ToArray();
        Assert.All(items, item =>
        {
            var paragraph = Assert.IsType<Paragraph>(Assert.Single(item.Blocks));
            Assert.Equal(new Thickness(0), paragraph.Margin);
        });
        Assert.IsType<Bold>(Assert.Single(((Paragraph)items[1].Blocks.FirstBlock!).Inlines));
        var code = Assert.IsType<Run>(Assert.Single(((Paragraph)items[2].Blocks.FirstBlock!).Inlines));
        Assert.Same(codeFont, code.FontFamily);
    }

    [Fact]
    public void Render_ConsecutiveBulletsShareOneCompactList()
    {
        var document = MarkdownRenderer.Render("- first\n* *second*\n- third", null);

        var list = Assert.IsType<DocumentList>(Assert.Single(document.Blocks));
        Assert.Equal(TextMarkerStyle.Disc, list.MarkerStyle);
        Assert.Equal(new Thickness(0, 0, 0, 6), list.Margin);
        Assert.Equal(3, list.ListItems.Count);
        Assert.All(list.ListItems.Cast<ListItem>(), item =>
        {
            var paragraph = Assert.IsType<Paragraph>(Assert.Single(item.Blocks));
            Assert.Equal(new Thickness(0), paragraph.Margin);
        });
        var second = (Paragraph)list.ListItems.ElementAt(1).Blocks.FirstBlock!;
        Assert.IsType<Italic>(Assert.Single(second.Inlines));
    }

    [Fact]
    public void Render_ListTypeAndBlockBoundariesStartNewLists()
    {
        const string markdown = "1. one\n2. two\n- bullet\n* another\nplain text\n- after text\n\n- after blank\n1. reset";

        var blocks = MarkdownRenderer.Render(markdown, null).Blocks.Cast<Block>().ToArray();

        Assert.Collection(
            blocks,
            block => AssertList(block, TextMarkerStyle.Decimal, 2),
            block => AssertList(block, TextMarkerStyle.Disc, 2),
            block => Assert.IsType<Paragraph>(block),
            block => AssertList(block, TextMarkerStyle.Disc, 1),
            block => AssertList(block, TextMarkerStyle.Disc, 1),
            block => AssertList(block, TextMarkerStyle.Decimal, 1));
    }

    [Fact]
    public void Render_CodeBlockEndsTheActiveList()
    {
        const string markdown = "- before\n```\ncode\n```\n- after";

        var blocks = MarkdownRenderer.Render(markdown, null).Blocks.Cast<Block>().ToArray();

        Assert.Collection(
            blocks,
            block => AssertList(block, TextMarkerStyle.Disc, 1),
            block => Assert.IsType<Paragraph>(block),
            block => AssertList(block, TextMarkerStyle.Disc, 1));
    }

    [Fact]
    public void Render_CodeBlocksUseProvidedThemeBrushAndFontWithoutApplication()
    {
        var codeBackground = new SolidColorBrush(Colors.CornflowerBlue);
        var codeFont = new FontFamily("Test Code Font");

        var blocks = MarkdownRenderer.Render(
            "```\nclosed();\n```\n\n```\nunclosed();",
            null,
            codeBackground,
            codeFont).Blocks.Cast<Block>().ToArray();

        Assert.Equal(2, blocks.Length);
        Assert.All(blocks, block =>
        {
            var paragraph = Assert.IsType<Paragraph>(block);
            Assert.Same(codeBackground, paragraph.Background);
            Assert.Same(codeFont, paragraph.FontFamily);
        });
    }

    [Fact]
    public void Render_FencedCodeKeepsSurroundingParagraphsInDocumentOrder()
    {
        var blocks = MarkdownRenderer.Render(
            "before\n```\ncode\n```\nafter",
            null,
            Brushes.LightGray,
            new FontFamily("Test Code Font")).Blocks.Cast<Paragraph>().ToArray();

        Assert.Equal(3, blocks.Length);
        Assert.Equal("before", new TextRange(blocks[0].ContentStart, blocks[0].ContentEnd).Text.Trim());
        Assert.Equal("code", new TextRange(blocks[1].ContentStart, blocks[1].ContentEnd).Text.Trim());
        Assert.Equal("after", new TextRange(blocks[2].ContentStart, blocks[2].ContentEnd).Text.Trim());
    }

    [Fact]
    public void Render_GfmTableCreatesAlignedRowsWithInlineFormatting()
    {
        const string markdown = """
            Intro

            | 帖子说法 | 数据印证 |
            | :--- | ---: |
            | **中高级开发也在失业** | `Indeed|BLS` 显示下降 19% |
            | 学历\|经验 | 部分成立 |

            After
            """;
        var border = new SolidColorBrush(Colors.Gray);

        var blocks = MarkdownRenderer.Render(
            markdown,
            Brushes.Black,
            tableBorderBrush: border).Blocks.Cast<Block>().ToArray();

        Assert.Collection(
            blocks,
            block => Assert.IsType<Paragraph>(block),
            block =>
            {
                var table = Assert.IsType<Table>(block);
                Assert.Equal(2, table.Columns.Count);
                var rows = Assert.Single(table.RowGroups).Rows.Cast<TableRow>().ToArray();
                Assert.Equal(3, rows.Length);

                var headerLeft = Assert.IsType<Paragraph>(Assert.Single(rows[0].Cells[0].Blocks));
                var headerRight = Assert.IsType<Paragraph>(Assert.Single(rows[0].Cells[1].Blocks));
                Assert.Equal(TextAlignment.Left, headerLeft.TextAlignment);
                Assert.Equal(TextAlignment.Right, headerRight.TextAlignment);
                Assert.IsType<Bold>(Assert.Single(headerLeft.Inlines));

                var firstValue = Assert.IsType<Paragraph>(Assert.Single(rows[1].Cells[0].Blocks));
                Assert.IsType<Bold>(Assert.Single(firstValue.Inlines));
                var evidence = Assert.IsType<Paragraph>(Assert.Single(rows[1].Cells[1].Blocks));
                Assert.Contains(evidence.Inlines.Cast<Inline>(), inline =>
                    inline is Run run && run.Text == "Indeed|BLS");

                var escapedPipe = Assert.IsType<Paragraph>(Assert.Single(rows[2].Cells[0].Blocks));
                Assert.Equal(
                    "学历|经验",
                    new TextRange(escapedPipe.ContentStart, escapedPipe.ContentEnd).Text.Trim());
                Assert.Same(border, rows[0].Cells[0].BorderBrush);
            },
            block => Assert.IsType<Paragraph>(block));
    }

    [Fact]
    public void Render_PipeTextWithoutDelimiterRowRemainsAParagraph()
    {
        var blocks = MarkdownRenderer.Render(
            "This | is ordinary prose\nnot | a delimiter",
            Brushes.Black).Blocks.Cast<Block>().ToArray();

        Assert.IsType<Paragraph>(Assert.Single(blocks));
    }

    [Fact]
    public void Render_TableAcceptsSingleHyphenDelimiters()
    {
        var table = Assert.IsType<Table>(Assert.Single(MarkdownRenderer.Render(
            "| Left | Center | Right |\n|-|:-:|-:|\n| A | B | C |",
            Brushes.Black).Blocks));

        var rows = Assert.Single(table.RowGroups).Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal(TextAlignment.Left,
            Assert.IsType<Paragraph>(Assert.Single(rows[0].Cells[0].Blocks)).TextAlignment);
        Assert.Equal(TextAlignment.Center,
            Assert.IsType<Paragraph>(Assert.Single(rows[0].Cells[1].Blocks)).TextAlignment);
        Assert.Equal(TextAlignment.Right,
            Assert.IsType<Paragraph>(Assert.Single(rows[0].Cells[2].Blocks)).TextAlignment);
    }

    [Fact]
    public void Render_UnmatchedBacktickDoesNotConsumeFollowingTableCells()
    {
        var table = Assert.IsType<Table>(Assert.Single(MarkdownRenderer.Render(
            "| ` | Meaning |\n|-|-|\n| ` | grave key |",
            Brushes.Black).Blocks));

        var rows = Assert.Single(table.RowGroups).Rows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows.Cast<TableRow>(), row => Assert.Equal(2, row.Cells.Count));
        Assert.Equal("grave key", new TextRange(
            rows[1].Cells[1].ContentStart,
            rows[1].Cells[1].ContentEnd).Text.Trim());
    }

    [Fact]
    public void Render_NullDefaultBrushLeavesInlineTextFreeToInherit()
    {
        var paragraph = Assert.IsType<Paragraph>(Assert.Single(MarkdownRenderer.Render(
            "plain **bold** `code`",
            defaultBrush: null).Blocks));

        Assert.All(paragraph.Inlines.OfType<Run>(), run =>
            Assert.Equal(DependencyProperty.UnsetValue,
                run.ReadLocalValue(TextElement.ForegroundProperty)));
        var boldRun = Assert.IsType<Run>(Assert.Single(
            Assert.IsType<Bold>(paragraph.Inlines.OfType<Bold>().Single()).Inlines));
        Assert.Equal(DependencyProperty.UnsetValue,
            boldRun.ReadLocalValue(TextElement.ForegroundProperty));
    }

    [Fact]
    public void Render_BlockquoteDropsMarkersAndKeepsInlineFormatting()
    {
        const string markdown = """
            Here's a draft:

            > Hi Sue,
            >
            > Thanks for **confirming** the names.

            Next paragraph
            """;

        var blocks = MarkdownRenderer.Render(
            markdown,
            Brushes.Black,
            tableBorderBrush: Brushes.Gray).Blocks.Cast<Block>().ToArray();

        Assert.Collection(
            blocks,
            block => Assert.IsType<Paragraph>(block),
            block =>
            {
                var section = Assert.IsType<Section>(block);
                Assert.Equal(new Thickness(2, 0, 0, 0), section.BorderThickness);

                var quoted = section.Blocks.Cast<Block>().ToArray();
                Assert.Equal(2, quoted.Length);
                var greeting = Assert.IsType<Paragraph>(quoted[0]);
                Assert.Equal("Hi Sue,",
                    new TextRange(greeting.ContentStart, greeting.ContentEnd).Text.Trim());
                var body = Assert.IsType<Paragraph>(quoted[1]);
                Assert.Contains(body.Inlines.Cast<Inline>(), inline => inline is Bold);

                var text = new TextRange(section.ContentStart, section.ContentEnd).Text;
                Assert.DoesNotContain(">", text);
                Assert.Contains("Thanks for", text);
            },
            block => Assert.IsType<Paragraph>(block));
    }

    [Fact]
    public void Render_NestedBlockquoteNestsQuotedContent()
    {
        var section = Assert.IsType<Section>(Assert.Single(
            MarkdownRenderer.Render("> outer\n> > inner", Brushes.Black).Blocks));

        var blocks = section.Blocks.Cast<Block>().ToArray();
        Assert.IsType<Paragraph>(blocks[0]);
        var nested = Assert.IsType<Section>(blocks[1]);
        var inner = Assert.IsType<Paragraph>(Assert.Single(nested.Blocks));
        Assert.Equal("inner", new TextRange(inner.ContentStart, inner.ContentEnd).Text.Trim());
    }

    [Fact]
    public void StripQuoteMarkers_RemovesQuotePrefixesButLeavesCodeBlocksAlone()
    {
        const string markdown = "> quoted\n> > nested\n>\n\n```\n> keep this\n>\n```\n> after";

        var result = MarkdownRenderer.StripQuoteMarkers(markdown);

        Assert.Equal("quoted\nnested\n\n\n```\n> keep this\n>\n```\nafter", result);
    }

    [Fact]
    public void StripQuoteMarkers_KeepsCodeNestedInsideABlockquote()
    {
        const string markdown = "> ```\n> > keep this\n> ```";

        var result = MarkdownRenderer.StripQuoteMarkers(markdown);

        Assert.Equal("```\n> keep this\n```", result);
    }

    [Theory]
    [InlineData("```markdown\n> ```\n> literal quote\n> ```\n```")]
    [InlineData("~~~sh\n> output.txt\n~~~")]
    [InlineData("````markdown\n```\n> literal quote\n```\n````")]
    [InlineData("```\n~~~\n> literal quote\n~~~\n```")]
    [InlineData("```\n```not a closing fence\n> literal quote\n```")]
    public void StripQuoteMarkers_PreservesFencedCodeAndStripsFollowingQuote(string code)
    {
        Assert.Equal(code + "\nafter", MarkdownRenderer.StripQuoteMarkers(code + "\n> after"));
    }

    [Fact]
    public void StripQuoteMarkers_PreservesQuotedFencesInsideQuotedCode()
    {
        const string markdown = "> ```markdown\n> > ```\n> > literal quote\n> > ```\n> ```\n> after";

        Assert.Equal("```markdown\n> ```\n> literal quote\n> ```\n```\nafter",
            MarkdownRenderer.StripQuoteMarkers(markdown));
    }

    [Fact]
    public void StripQuoteMarkers_EndsUnclosedFenceWhenLeavingItsQuote()
    {
        const string markdown = "> ```\n> code\n\n> > nested quote";

        Assert.Equal("```\ncode\n\nnested quote", MarkdownRenderer.StripQuoteMarkers(markdown));
    }

    private static void AssertList(Block block, TextMarkerStyle markerStyle, int itemCount)
    {
        var list = Assert.IsType<DocumentList>(block);
        Assert.Equal(markerStyle, list.MarkerStyle);
        Assert.Equal(itemCount, list.ListItems.Count);
    }
}
