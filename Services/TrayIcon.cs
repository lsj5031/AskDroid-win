using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AskDroid.Services
{
    /// <summary>
    /// A compact Win32 Shell_NotifyIcon wrapper. Left-click raises Clicked;
    /// right-click shows a small context menu (Toggle HUD / Settings / Quit).
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const uint NIM_ADD = 0x0;
        private const uint NIM_DELETE = 0x2;
        private const uint NIF_MESSAGE = 0x01;
        private const uint NIF_ICON = 0x02;
        private const uint NIF_TIP = 0x04;

        private const uint WM_APP_TRAY_CALLBACK = 0x8000 + 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private const uint MF_STRING = 0x0;
        private const uint MF_SEPARATOR = 0x800;
        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;

        private const int ID_TOGGLE = 1;
        private const int ID_SETTINGS = 2;
        private const int ID_QUIT = 3;

        private readonly IntPtr _window;
        private readonly HwndSource _source;
        private NOTIFYICONDATA _data;
        private bool _added;
        private bool _disposed;

        public event Action? Clicked;
        public event Action? ToggleRequested;
        public event Action? SettingsRequested;
        public event Action? QuitRequested;

        /// <param name="iconHandle">HICON for the tray; falls back to the default app icon when zero.</param>
        public TrayIcon(IntPtr iconHandle)
        {
            var parameters = new HwndSourceParameters("AskDroidTray", 0, 0)
            {
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE: message-only window
            };

            _source = new HwndSource(parameters);
            _window = _source.Handle;
            _source.AddHook(WndProc);

            _data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _window,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_APP_TRAY_CALLBACK,
                hIcon = iconHandle != IntPtr.Zero
                    ? iconHandle
                    : LoadIcon(IntPtr.Zero, new IntPtr(32512)), // IDI_APPLICATION
                szTip = "AskDroid",
            };

            _added = Shell_NotifyIcon(NIM_ADD, ref _data);
        }

        public bool IsVisible => _added;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_APP_TRAY_CALLBACK)
                return IntPtr.Zero;

            switch (lParam.ToInt32())
            {
                case WM_LBUTTONUP:
                    Clicked?.Invoke();
                    handled = true;
                    break;

                case WM_RBUTTONUP:
                    ShowContextMenu();
                    handled = true;
                    break;
            }

            return IntPtr.Zero;
        }

        private void ShowContextMenu()
        {
            // The window must be foreground for TrackPopupMenu to dismiss on outside clicks.
            SetForegroundWindow(_window);

            var menu = CreatePopupMenu();
            AppendMenu(menu, MF_STRING, ID_TOGGLE, "Toggle HUD");
            AppendMenu(menu, MF_STRING, ID_SETTINGS, "Settings…");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, ID_QUIT, "Quit");

            GetCursorPos(out var point);

            var command = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON,
                point.X, point.Y, _window, IntPtr.Zero);
            DestroyMenu(menu);

            switch (command)
            {
                case ID_TOGGLE:
                    ToggleRequested?.Invoke();
                    break;
                case ID_SETTINGS:
                    SettingsRequested?.Invoke();
                    break;
                case ID_QUIT:
                    QuitRequested?.Invoke();
                    break;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_added)
                Shell_NotifyIcon(NIM_DELETE, ref _data);
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool AppendMenu(IntPtr menu, uint flags, nint id, string? text);

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr menu);

        [DllImport("user32.dll")]
        private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }
    }
}
