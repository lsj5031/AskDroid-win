using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AskDroid.Services;

internal static class AppTheme
{
    private const string PersonalizeKey =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    internal static bool ShouldUseLightTheme(int? appsUseLightTheme) =>
        appsUseLightTheme is not 0;

    public static void ApplySystemTheme(ResourceDictionary resources)
    {
        var useLightTheme = true;
        try
        {
            useLightTheme = ShouldUseLightTheme(ReadAppsUseLightTheme());
        }
        catch
        {
            // Windows theme lookup is best-effort; light is the safe default.
        }

        ApplyTheme(resources, useLightTheme);
    }

    internal static void ApplyTheme(ResourceDictionary resources, bool useLightTheme)
    {
        try
        {
            var paletteKey = useLightTheme ? "LightPalette" : "DarkPalette";
            if (resources[paletteKey] is not ResourceDictionary palette)
                return;

            foreach (var key in palette.Keys)
            {
                var paletteValue = palette[key];
                if (resources[key] is SolidColorBrush currentBrush &&
                    paletteValue is SolidColorBrush paletteBrush &&
                    !currentBrush.IsFrozen)
                {
                    currentBrush.Color = paletteBrush.Color;
                    continue;
                }

                resources[key] = paletteValue is Freezable freezable
                    ? freezable.CloneCurrentValue()
                    : paletteValue;
            }
        }
        catch
        {
            // A malformed or unavailable palette must not prevent app startup.
        }
    }

    private static int? ReadAppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        var value = key?.GetValue("AppsUseLightTheme");

        return value switch
        {
            int number => number,
            null => null,
            _ => Convert.ToInt32(value),
        };
    }
}
