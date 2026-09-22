using System.Linq;
using System.Windows.Documents;
using System.Windows.Media;
using AskDroid.Views;
using Xunit;

namespace AskDroid.Tests;

public sealed class HudWindowTests
{
    [Fact]
    public void AppendStreamingRun_CoalescesOnlyAdjacentTextWithTheSameBrush()
    {
        var paragraph = new Paragraph();
        var normal = new SolidColorBrush(Colors.Black);
        var dim = new SolidColorBrush(Colors.Gray);

        HudWindow.AppendStreamingRun(paragraph, "first", normal);
        HudWindow.AppendStreamingRun(paragraph, " second", normal);
        HudWindow.AppendStreamingRun(paragraph, " aside", dim);
        HudWindow.AppendStreamingRun(paragraph, " resumed", normal);

        var runs = paragraph.Inlines.Cast<Run>().ToArray();
        Assert.Equal(3, runs.Length);
        Assert.Equal("first second", runs[0].Text);
        Assert.Same(normal, runs[0].Foreground);
        Assert.Equal(" aside", runs[1].Text);
        Assert.Same(dim, runs[1].Foreground);
        Assert.Equal(" resumed", runs[2].Text);
        Assert.Same(normal, runs[2].Foreground);
    }
}
