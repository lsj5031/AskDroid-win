using AskDroid.Views;
using AskDroid.Services;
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
    [InlineData("Alt+Back")]
    [InlineData("F1")]
    [InlineData("F12")]
    [InlineData("F24")]
    [InlineData("Pause")]
    [InlineData("PrintScreen")]
    [InlineData("Scroll")]
    public void HotkeyParser_AcceptsSingleKeysWithOrWithoutModifiers(string hotkey)
    {
        Assert.True(HotkeyManager.TryParse(hotkey, out _, out var virtualKey));
        Assert.NotEqual(0, virtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+D+E")]
    [InlineData("Ctrl+NotAKey")]
    [InlineData("D")]
    [InlineData("1")]
    [InlineData("Space")]
    [InlineData("Back")]
    [InlineData("Delete")]
    [InlineData("Enter")]
    public void HotkeyParser_RejectsInvalidValues(string hotkey)
    {
        Assert.False(HotkeyManager.TryParse(hotkey, out _, out _));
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
