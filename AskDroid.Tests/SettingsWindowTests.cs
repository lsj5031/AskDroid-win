using AskDroid.Views;
using System.Windows.Input;
using Xunit;

namespace AskDroid.Tests;

public class SettingsWindowTests
{
    [Theory]
    [InlineData("Ctrl+Alt+D")]
    [InlineData("Windows+Shift+F12")]
    [InlineData("Control+1")]
    [InlineData("Ctrl+Enter")]
    public void HotkeyParser_AcceptsModifiedSingleKeys(string hotkey)
    {
        Assert.True(SettingsWindow.TryParseHotkey(hotkey, out var modifiers, out var virtualKey));
        Assert.NotEqual(0u, modifiers);
        Assert.NotEqual(0u, virtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("D")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+D+E")]
    [InlineData("Ctrl+NotAKey")]
    public void HotkeyParser_RejectsInvalidOrUnmodifiedValues(string hotkey)
    {
        Assert.False(SettingsWindow.TryParseHotkey(hotkey, out _, out _));
    }

    [Theory]
    [InlineData(Key.Tab, ModifierKeys.None)]
    [InlineData(Key.Tab, ModifierKeys.Shift)]
    [InlineData(Key.Enter, ModifierKeys.None)]
    [InlineData(Key.Escape, ModifierKeys.None)]
    public void HotkeyCapture_PassesThroughNavigationAndWindowKeys(
        Key key,
        ModifierKeys modifiers)
    {
        Assert.False(SettingsWindow.ShouldCaptureHotkeyKey(key, modifiers));
    }

    [Theory]
    [InlineData(Key.Enter, ModifierKeys.Control)]
    [InlineData(Key.D, ModifierKeys.Control | ModifierKeys.Alt)]
    [InlineData(Key.LeftCtrl, ModifierKeys.Control)]
    [InlineData(Key.A, ModifierKeys.None)]
    public void HotkeyCapture_HandlesModifiedEnterAndExistingCaptureCases(
        Key key,
        ModifierKeys modifiers)
    {
        Assert.True(SettingsWindow.ShouldCaptureHotkeyKey(key, modifiers));
    }
}
