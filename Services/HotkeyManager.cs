using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace AskDroid.Services;

/// <summary>
/// Registers a global keyboard hotkey against a hidden message-only window
/// and translates WM_HOTKEY into a .NET event.
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    public const int WM_HOTKEY = 0x0312;

    private const int MOD_ALT = 0x0001;
    private const int MOD_CONTROL = 0x0002;
    private const int MOD_SHIFT = 0x0004;
    private const int MOD_WIN = 0x0008;

    private const int HOTKEY_ID = 0xA5D0; // arbitrary per-process id

    private readonly HwndSource _source;
    private bool _registered;

    /// <summary>Raised whenever the registered global hotkey is pressed.</summary>
    public event Action? Pressed;

    public HotkeyManager()
    {
        var parameters = new HwndSourceParameters("AskDroidHotkey", 0, 0)
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: message-only window
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    /// <summary>
    /// Registers a combo like "Ctrl+Alt+D". Returns false if the combo could
    /// not be registered (already owned by another process, invalid, etc.).
    /// </summary>
    public bool TryRegister(string combo)
    {
        if (_registered)
            Unregister();

        if (!TryParse(combo, out var mods, out var vk))
            return false;

        _registered = RegisterHotKey(_source.Handle, HOTKEY_ID, mods, vk);
        return _registered;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private void Unregister()
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HOTKEY_ID);
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            Pressed?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static bool TryParse(string combo, out int modifiers, out int virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(combo))
            return false;

        foreach (var raw in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= MOD_CONTROL;
                    break;
                case "alt":
                    modifiers |= MOD_ALT;
                    break;
                case "shift":
                    modifiers |= MOD_SHIFT;
                    break;
                case "win":
                case "windows":
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (raw.Length == 1)
                    {
                        virtualKey = char.ToUpperInvariant(raw[0]);
                        break;
                    }

                    if (!Enum.TryParse(raw, ignoreCase: true, out Key key))
                        return false;

                    virtualKey = KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }

        return virtualKey != 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
