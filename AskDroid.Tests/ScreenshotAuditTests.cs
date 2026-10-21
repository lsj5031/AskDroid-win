using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AskDroid.Screenshots;
using Xunit;

namespace AskDroid.Tests;

public sealed class ScreenshotAuditTests
{
    [Theory]
    [InlineData(14, 600, 4.0, true)]
    [InlineData(18.66, 400, 4.0, true)]
    [InlineData(23.99, 400, 4.0, true)]
    [InlineData(24, 400, 4.0, false)]
    [InlineData(18.66, 700, 4.0, true)]
    [InlineData(14 * 96.0 / 72, 700, 4.0, false)]
    [InlineData(20, 600, 4.0, true)]
    [InlineData(24, 400, 2.99, true)]
    [InlineData(14, 400, 4.5, false)]
    public void Contrast_UsesPointThresholdsConvertedToDips(
        double size, int weight, double ratio, bool fails)
    {
        var element = new ElementInfo(
            "test", "Text", "TextBlock", "label", new Rect(0, 0, 100, 30),
            size, weight, "Label", "", "", 1, true, false, false, false, ratio, "");

        Assert.Equal(fails, Audit.FailsContrast(element));
    }

    [Theory]
    [InlineData(TextWrapping.Wrap, TextTrimming.CharacterEllipsis, 32, true)]
    [InlineData(TextWrapping.Wrap, TextTrimming.None, 32, true)]
    [InlineData(TextWrapping.WrapWithOverflow, TextTrimming.CharacterEllipsis, 32, true)]
    [InlineData(TextWrapping.Wrap, TextTrimming.None, 500, false)]
    [InlineData(TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 32, true)]
    public void Truncation_ChecksWrappedHeightAndUnwrappedWidth(
        TextWrapping wrapping, TextTrimming trimming, double maxHeight, bool truncated)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var block = new TextBlock
                {
                    Text = "A long status message that wraps across several lines and must not silently disappear.",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 12,
                    Padding = new Thickness(4),
                    TextWrapping = wrapping,
                    TextTrimming = trimming,
                    MaxHeight = maxHeight,
                };
                block.Measure(new Size(120, double.PositiveInfinity));
                block.Arrange(new Rect(0, 0, 120, block.DesiredSize.Height));

                Assert.Equal(truncated, Capture.IsTruncated(block));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Text measurement test did not finish.");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
