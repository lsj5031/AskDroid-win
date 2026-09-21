using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AskDroid.Properties;
using AskDroid.Services;

namespace AskDroid.Views;

public partial class SettingsWindow : Window
{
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
            if (e.Key == Key.Escape)
                return; // let Esc bubble up so the window closes

            e.Handled = true;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or
                Key.LeftAlt or Key.RightAlt or
                Key.LeftShift or Key.RightShift or
                Key.LWin or Key.RWin)
                return; // waiting for the non-modifier part of the combo

            var modifiers = Keyboard.Modifiers;
            if (modifiers == ModifierKeys.None)
                return; // combos must include a modifier

            var combo = new StringBuilder();
            if (modifiers.HasFlag(ModifierKeys.Control)) combo.Append("Ctrl+");
            if (modifiers.HasFlag(ModifierKeys.Alt)) combo.Append("Alt+");
            if (modifiers.HasFlag(ModifierKeys.Shift)) combo.Append("Shift+");
            if (modifiers.HasFlag(ModifierKeys.Windows)) combo.Append("Win+");
            combo.Append(key);

            HotkeyBox.Text = combo.ToString();
        };

        SaveButton.Click += (_, _) =>
        {
            AppSettingsService.Save(new AppSettings
            {
                Hotkey = HotkeyBox.Text.Trim(),
                Engine = SelectedComboValue(EngineBox),
                PiPath = PiPathBox.Text.Trim(),
                DroidPath = DroidPathBox.Text.Trim(),
                WorkingDirectory = WorkingDirBox.Text.Trim(),
                Model = ModelBox.Text.Trim(),
                Reasoning = SelectedComboValue(ReasoningBox),
                Autonomy = SelectedComboValue(AutonomyBox),
                ArchiveFolder = ArchiveBox.Text.Trim(),
                Shield = ShieldBox.IsChecked == true,
                Topmost = TopmostBox.IsChecked == true,
            });
            DialogResult = true;

            LaunchAtLogin.SetEnabled(LaunchAtLoginBox.IsChecked == true);
        };

        CloseButton.Click += (_, _) => DialogResult = false;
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
        foreach (var item in ReasoningBox.Items.OfType<ComboBoxItem>())
        {
            var value = item.Tag as string ?? string.Empty;
            item.Visibility = !isDroid || value is "" or "low" or "medium" or "high"
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        if (isDroid && DroidProtocol.ReasoningValue(SelectedComboValue(ReasoningBox)) is null)
            SelectCombo(ReasoningBox, string.Empty);
        AutonomyBox.IsEnabled = isDroid;
        AutonomyLabel.Opacity = isDroid ? 1 : 0.55;
    }
}
