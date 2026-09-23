using System.Windows;
using System.Windows.Media;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public sealed class AppThemeTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void ShouldUseLightTheme_MatchesWindowsSetting(int? setting, bool expected)
    {
        Assert.Equal(expected, AppTheme.ShouldUseLightTheme(setting));
    }

    [Fact]
    public void ApplyTheme_ReappliesLightAfterDarkWithoutReplacingSharedBrushes()
    {
        var panelBrush = new SolidColorBrush(Colors.White);
        var codeBrush = new SolidColorBrush(Colors.GhostWhite);
        var resources = new ResourceDictionary
        {
            ["PanelBrush"] = panelBrush,
            ["CodeBackgroundBrush"] = codeBrush,
            ["LightPalette"] = Palette(
                ("PanelBrush", Colors.White),
                ("CodeBackgroundBrush", Colors.GhostWhite)),
            ["DarkPalette"] = Palette(
                ("PanelBrush", Colors.Black),
                ("CodeBackgroundBrush", Colors.DarkSlateGray)),
        };

        AppTheme.ApplyTheme(resources, useLightTheme: false);

        Assert.Same(panelBrush, resources["PanelBrush"]);
        Assert.Same(codeBrush, resources["CodeBackgroundBrush"]);
        Assert.Equal(Colors.Black, panelBrush.Color);
        Assert.Equal(Colors.DarkSlateGray, codeBrush.Color);

        AppTheme.ApplyTheme(resources, useLightTheme: true);

        Assert.Same(panelBrush, resources["PanelBrush"]);
        Assert.Same(codeBrush, resources["CodeBackgroundBrush"]);
        Assert.Equal(Colors.White, panelBrush.Color);
        Assert.Equal(Colors.GhostWhite, codeBrush.Color);
    }

    [Fact]
    public void ApplyTheme_ReplacesFrozenApplicationBrushes()
    {
        var frozen = new SolidColorBrush(Colors.White);
        frozen.Freeze();
        var resources = new ResourceDictionary
        {
            ["PanelBrush"] = frozen,
            ["LightPalette"] = Palette(("PanelBrush", Colors.White)),
            ["DarkPalette"] = Palette(("PanelBrush", Colors.Black)),
        };

        AppTheme.ApplyTheme(resources, useLightTheme: false);

        var replacement = Assert.IsType<SolidColorBrush>(resources["PanelBrush"]);
        Assert.NotSame(frozen, replacement);
        Assert.Equal(Colors.Black, replacement.Color);
    }

    private static ResourceDictionary Palette(params (string Key, Color Color)[] entries)
    {
        var palette = new ResourceDictionary();
        foreach (var (key, color) in entries)
            palette[key] = new SolidColorBrush(color);
        return palette;
    }
}
