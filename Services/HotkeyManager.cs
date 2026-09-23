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

    private const int FirstHotkeyId = 0xA5D0; // arbitrary per-process id

    private readonly HwndSource _source;
    private readonly HotkeyRegistrationState _registration = new(FirstHotkeyId);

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
    /// The currently registered hotkey is only released once the new one is
    /// confirmed, so a failed re-registration never leaves the app hotkey-dead.
    /// </summary>
    public bool TryRegister(string combo)
    {
        if (!TryParse(combo, out var mods, out var vk))
            return false;

        // RegisterHotKey does not replace a registration when the same
        // window/ID is supplied. Use a fresh ID so the old registration can
        // remain alive until the new one is confirmed.
        return _registration.TryReplace(
            mods,
            vk,
            (id, modifiers, virtualKey) =>
                RegisterHotKey(_source.Handle, id, modifiers, virtualKey),
            id => UnregisterHotKey(_source.Handle, id));
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private void Unregister()
    {
        _registration.Unregister(id => UnregisterHotKey(_source.Handle, id));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _registration.ActiveId is { } id && wParam.ToInt32() == id)
        {
            Pressed?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    internal static bool TryParse(string combo, out int modifiers, out int virtualKey)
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
                    if (virtualKey != 0)
                        return false;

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

        return virtualKey != 0 &&
            (modifiers != 0 || IsSafeUnmodifiedKey(KeyInterop.KeyFromVirtualKey(virtualKey)));
    }

    internal static bool IsSafeUnmodifiedKey(Key key) =>
        key >= Key.F1 && key <= Key.F24 ||
        key is Key.Pause or Key.PrintScreen or Key.Scroll;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

internal sealed class HotkeyRegistrationState(int firstId)
{
    private int _nextId = firstId;
    private int _modifiers;
    private int _virtualKey;

    public int? ActiveId { get; private set; }

    public bool TryReplace(
        int modifiers,
        int virtualKey,
        Func<int, int, int, bool> register,
        Func<int, bool> unregister)
    {
        if (ActiveId is not null && _modifiers == modifiers && _virtualKey == virtualKey)
            return true;

        var newId = _nextId++;
        if (!register(newId, modifiers, virtualKey))
            return false;

        if (ActiveId is { } oldId)
            unregister(oldId);

        ActiveId = newId;
        _modifiers = modifiers;
        _virtualKey = virtualKey;
        return true;
    }

    public void Unregister(Func<int, bool> unregister)
    {
        if (ActiveId is not { } id)
            return;

        unregister(id);
        ActiveId = null;
    }
}
