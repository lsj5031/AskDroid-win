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
    private const uint MonitorDefaultToNearest = 0x00000002;

    private readonly AppSettings _loaded;

    // Test seams: a save failure cannot be produced by the real store because
    // AppSettingsService.Save already swallows I/O errors.
    internal Action<AppSettings> PersistSettings { get; set; } = AppSettingsService.Save;
    internal Action<bool> ApplyLaunchAtLogin { get; set; } = LaunchAtLogin.SetEnabled;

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

        BrowsePiButton.Click += (_, _) => PickFile(PiPathBox);
        BrowseDroidButton.Click += (_, _) => PickFile(DroidPathBox);
        BrowseWorkingDirButton.Click += (_, _) => PickFolder(WorkingDirBox);
        BrowseArchiveButton.Click += (_, _) => PickFolder(ArchiveBox);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseWith(false);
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

            if (TryPersist() is { } error)
            {
                // Persistence is best-effort, but an unexpected failure must not
                // escape this click handler and take the tray app down with it.
                MessageBox.Show(
                    this,
                    $"Could not save settings.{Environment.NewLine}{Environment.NewLine}{error}",
                    "AskDroid",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            CloseWith(true);
        };

        CancelButton.Click += (_, _) => CloseWith(false);
        CloseButton.Click += (_, _) => CloseWith(false);
    }

    /// <summary>
    /// Writes the current controls into the loaded settings. Returns the
    /// failure message instead of throwing so the Save click boundary can
    /// report it without terminating the tray app.
    /// </summary>
    internal string? TryPersist()
    {
        try
        {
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
            PersistSettings(_loaded);
            ApplyLaunchAtLogin(LaunchAtLoginBox.IsChecked == true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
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

    private void CloseWith(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // Shown non-modally (the screenshot harness renders it): close the
            // window instead of letting the click handler throw.
            Close();
        }
    }

    private void PickFile(TextBox target)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Executables (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == true)
                target.Text = dialog.FileName;
        }
        catch (Exception ex)
        {
            ShowPickerFailure(ex);
        }
    }

    private void PickFolder(TextBox target)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog(this) == true)
                target.Text = dialog.FolderName;
        }
        catch (Exception ex)
        {
            ShowPickerFailure(ex);
        }
    }

    private void ShowPickerFailure(Exception ex) =>
        MessageBox.Show(
            this,
            $"Could not open the picker.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
            "AskDroid",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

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
        if (!HotkeyManager.TryParse(hotkey, out var modifiers, out var virtualKey))
        {
            ShowHotkeyError("Use a modifier, or choose F1-F24, Pause, Print Screen, or Scroll Lock.");
            return false;
        }

        if (HotkeyManager.TryParse(_loaded.Hotkey, out var loadedModifiers, out var loadedVirtualKey) &&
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

    private bool CanRegisterHotkey(int modifiers, int virtualKey)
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
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int virtualKey);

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
