using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using AskDroid.Properties;
using AskDroid.Services;

namespace AskDroid.Views;

public partial class SettingsWindow : Window
{
    private const string DefaultHotkey = "Ctrl+Alt+D";
    private const int ProbeHotkeyId = 0xA5F0;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly AppSettings _loaded;

    public SettingsWindow()
    {
        InitializeComponent();

        _loaded = AppSettingsService.Load();
        HotkeyBox.Text = _loaded.Hotkey;
        SelectCombo(EngineBox, _loaded.Engine);
        PiPathBox.Text = _loaded.PiPath;
        DroidPathBox.Text = _loaded.DroidPath;
        WorkingDirBox.Text = _loaded.WorkingDirectory;
        ModelBox.Text = _loaded.Model;
        SelectCombo(ReasoningBox, _loaded.Reasoning);
        SelectCombo(AutonomyBox, _loaded.Autonomy);
        ArchiveBox.Text = _loaded.ArchiveFolder;
        ShieldBox.IsChecked = _loaded.Shield;
        TopmostBox.IsChecked = _loaded.Topmost;
        LaunchAtLoginBox.IsChecked = LaunchAtLogin.IsEnabled();

        EngineBox.SelectionChanged += (_, _) => RefreshEngineControls();
        RefreshEngineControls();
        SourceInitialized += (_, _) => ConstrainToWorkArea();

        BrowsePiButton.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Executables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == true)
                PiPathBox.Text = dialog.FileName;
        };

        BrowseDroidButton.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Executables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == true)
                DroidPathBox.Text = dialog.FileName;
        };

        BrowseWorkingDirButton.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog(this) == true)
                WorkingDirBox.Text = dialog.FolderName;
        };

        BrowseArchiveButton.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog(this) == true)
                ArchiveBox.Text = dialog.FolderName;
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        };

        HotkeyBox.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            if (!ShouldCaptureHotkeyKey(key, modifiers))
                return;

            e.Handled = true;

            if (key is Key.LeftCtrl or Key.RightCtrl or
                Key.LeftAlt or Key.RightAlt or
                Key.LeftShift or Key.RightShift or
                Key.LWin or Key.RWin)
                return; // waiting for the non-modifier part of the combo

            if (modifiers == ModifierKeys.None)
            {
                ShowHotkeyError("Include Ctrl, Alt, Shift, or Win in the hotkey.");
                return;
            }

            var combo = new StringBuilder();
            if (modifiers.HasFlag(ModifierKeys.Control)) combo.Append("Ctrl+");
            if (modifiers.HasFlag(ModifierKeys.Alt)) combo.Append("Alt+");
            if (modifiers.HasFlag(ModifierKeys.Shift)) combo.Append("Shift+");
            if (modifiers.HasFlag(ModifierKeys.Windows)) combo.Append("Win+");
            combo.Append(key);

            HotkeyBox.Text = combo.ToString();
            ValidateHotkey();
        };

        ResetHotkeyButton.Click += (_, _) =>
        {
            HotkeyBox.Text = DefaultHotkey;
            ValidateHotkey();
        };

        SaveButton.Click += (_, _) =>
        {
            if (!ValidateHotkey())
            {
                HotkeyBox.Focus();
                HotkeyBox.BringIntoView();
                return;
            }

            _loaded.Hotkey = HotkeyBox.Text.Trim();
            _loaded.Engine = SelectedComboValue(EngineBox);
            _loaded.PiPath = PiPathBox.Text.Trim();
            _loaded.DroidPath = DroidPathBox.Text.Trim();
            _loaded.WorkingDirectory = WorkingDirBox.Text.Trim();
            _loaded.Model = ModelBox.Text.Trim();
            _loaded.Reasoning = SelectedComboValue(ReasoningBox);
            _loaded.Autonomy = SelectedComboValue(AutonomyBox);
            _loaded.ArchiveFolder = ArchiveBox.Text.Trim();
            _loaded.Shield = ShieldBox.IsChecked == true;
            _loaded.Topmost = TopmostBox.IsChecked == true;
            AppSettingsService.Save(_loaded);
            LaunchAtLogin.SetEnabled(LaunchAtLoginBox.IsChecked == true);
            DialogResult = true;
        };

        CancelButton.Click += (_, _) => DialogResult = false;
        CloseButton.Click += (_, _) => DialogResult = false;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.ButtonState != MouseButtonState.Pressed ||
            CloseButton.IsMouseOver)
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The mouse can be released before WPF starts the native drag.
        }
    }

    private static void SelectCombo(ComboBox box, string value)
    {
        box.SelectedItem = box.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => (item.Tag as string ?? string.Empty) == value.Trim().ToLowerInvariant())
            ?? box.Items.OfType<ComboBoxItem>().First();
    }

    private static string SelectedComboValue(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    private void RefreshEngineControls()
    {
        var isDroid = SelectedComboValue(EngineBox) == "droid";
        PiPathPanel.Visibility = isDroid ? Visibility.Collapsed : Visibility.Visible;
        DroidPathPanel.Visibility = isDroid ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in ReasoningBox.Items.OfType<ComboBoxItem>())
        {
            var value = item.Tag as string ?? string.Empty;
            item.Visibility = !isDroid || value is "" or "low" or "medium" or "high"
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        if (isDroid && DroidProtocol.ReasoningValue(SelectedComboValue(ReasoningBox)) is null)
            SelectCombo(ReasoningBox, string.Empty);
        AutonomyLabel.Visibility = isDroid ? Visibility.Visible : Visibility.Collapsed;
        AutonomyBox.Visibility = isDroid ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static bool ShouldCaptureHotkeyKey(Key key, ModifierKeys modifiers) =>
        key switch
        {
            Key.Escape or Key.Tab => false,
            Key.Enter => modifiers != ModifierKeys.None,
            _ => true,
        };

    private bool ValidateHotkey()
    {
        var hotkey = HotkeyBox.Text.Trim();
        if (!TryParseHotkey(hotkey, out var modifiers, out var virtualKey))
        {
            ShowHotkeyError("Choose a key combination containing Ctrl, Alt, Shift, or Win.");
            return false;
        }

        if (TryParseHotkey(_loaded.Hotkey, out var loadedModifiers, out var loadedVirtualKey) &&
            modifiers == loadedModifiers && virtualKey == loadedVirtualKey)
        {
            ClearHotkeyError();
            return true;
        }

        if (!CanRegisterHotkey(modifiers, virtualKey))
        {
            ShowHotkeyError($"{hotkey} is already in use. Choose another combination.");
            return false;
        }

        ClearHotkeyError();
        return true;
    }

    private bool CanRegisterHotkey(uint modifiers, uint virtualKey)
    {
        var registered = false;
        try
        {
            var handle = new WindowInteropHelper(this).EnsureHandle();
            registered = RegisterHotKey(handle, ProbeHotkeyId, modifiers, virtualKey);
            return registered;
        }
        finally
        {
            if (registered)
                UnregisterHotKey(new WindowInteropHelper(this).Handle, ProbeHotkeyId);
        }
    }

    private void ShowHotkeyError(string message)
    {
        HotkeyError.Text = message;
        HotkeyError.Visibility = Visibility.Visible;
    }

    private void ClearHotkeyError()
    {
        HotkeyError.Text = string.Empty;
        HotkeyError.Visibility = Visibility.Collapsed;
    }

    internal static bool TryParseHotkey(string combo, out uint modifiers, out uint virtualKey)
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
                    modifiers |= ModControl;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                case "win":
                case "windows":
                    modifiers |= ModWin;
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

                    virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }

        return modifiers != 0 && virtualKey != 0;
    }

    private void ConstrainToWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return;

        var workHeight = info.WorkArea.Bottom - info.WorkArea.Top;
        var source = HwndSource.FromHwnd(handle);
        var workHeightDip = source?.CompositionTarget?.TransformFromDevice
            .Transform(new Point(0, workHeight)).Y ?? workHeight;
        MaxHeight = Math.Max(MinHeight, Math.Min(MaxHeight, workHeightDip - 24));
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectInt Monitor;
        public RectInt WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectInt
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
