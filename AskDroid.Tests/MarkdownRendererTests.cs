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

    private static void AssertList(Block block, TextMarkerStyle markerStyle, int itemCount)
    {
        var list = Assert.IsType<DocumentList>(block);
        Assert.Equal(markerStyle, list.MarkerStyle);
        Assert.Equal(itemCount, list.ListItems.Count);
    }
}
