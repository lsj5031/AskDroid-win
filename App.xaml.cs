using System;
using System.IO;
using System.Windows;
using AskDroid.Services;
using AskDroid.Views;
using Microsoft.Win32;

namespace AskDroid;

public partial class App : Application
{
    private SingleInstanceCoordinator? _singleInstance;
    private TrayIcon? _tray;
    private HotkeyManager? _hotkey;
    private HudWindow? _hud;
    private IntPtr _trayIconHandle; // owned HICON passed to the tray
    private bool _shuttingDown;
    private bool _listeningForThemeChanges;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Log any unhandled dispatcher exception with its managed stack before
        // the process dies, so runtime crashes are diagnosable.
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AskDroid", "crash.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]{Environment.NewLine}{args.Exception}{Environment.NewLine}{Environment.NewLine}");
            }
            catch
            {
                // Logging is best-effort; the crash proceeds either way.
            }
        };

        try
        {
            _singleInstance = SingleInstanceCoordinator.Create();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"AskDroid could not initialize its single-instance channel.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "AskDroid", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SignalExistingInstance();
            Shutdown();
            return;
        }

        AppTheme.ApplySystemTheme(Resources);
        SubscribeToThemeChanges();

        var settings = AppSettingsService.Load();

        _trayIconHandle = AppIcon.TryCreateTrayIcon();
        _tray = new TrayIcon(_trayIconHandle);
        _tray.Clicked += ToggleHud;
        _tray.ToggleRequested += ToggleHud;
        _tray.SettingsRequested += OpenSettingsWindow;
        _tray.QuitRequested += () => Shutdown();

        _hotkey = new HotkeyManager();
        _hotkey.Pressed += ToggleHud;

        if (!_hotkey.TryRegister(settings.Hotkey))
        {
            MessageBox.Show(
                $"Could not register the global hotkey \"{settings.Hotkey}\". " +
                "Another app may own it - pick a different combo in Settings.",
                "AskDroid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        _hud = new HudWindow();
        _hud.SettingsRequested += (_, _) => ReloadFromSettings();

        // Login launches (LaunchAtLogin writes "/hidden") stay out of the way
        // until the hotkey is pressed, like the original.
        var startHidden = e.Args.Any(arg =>
            string.Equals(arg, "/hidden", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "--hidden", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "-hidden", StringComparison.OrdinalIgnoreCase));
        if (!startHidden)
            _hud.Show();

        _singleInstance.StartListening(() => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_shuttingDown)
                ToggleHud();
        })));
    }

    private void ToggleHud() => _hud?.ToggleFromHotkey();

    private void SubscribeToThemeChanges()
    {
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _listeningForThemeChanges = true;
        }
        catch
        {
            // SystemEvents can be unavailable in non-interactive sessions.
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General ||
            _shuttingDown || Dispatcher.HasShutdownStarted)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_shuttingDown)
                    AppTheme.ApplySystemTheme(Resources);
            }));
        }
        catch
        {
            // The dispatcher may be shutting down while Windows raises the event.
        }
    }

    private void OpenSettingsWindow()
    {
        var settings = new SettingsWindow { Owner = _hud };
        settings.ShowDialog();
        ReloadFromSettings();
    }

    private void ReloadFromSettings()
    {
        var loaded = AppSettingsService.Load();

        // Surface a conflicting hotkey instead of silently going hotkey-dead.
        if (_hotkey is not null && !_hotkey.TryRegister(loaded.Hotkey))
        {
            MessageBox.Show(
                $"Could not register the global hotkey \"{loaded.Hotkey}\". " +
                "Another app may own it — pick a different combo in Settings.",
                "AskDroid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Push the full settings into the HUD so model/reasoning/autonomy/path
        // changes reach the next run, not just Topmost.
        _hud?.ReloadSettings();
        _hud?.ReconcileScreenShield();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        if (_listeningForThemeChanges)
        {
            try
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            }
            catch
            {
                // Shutdown should continue even if SystemEvents is unavailable.
            }
        }

        _singleInstance?.Dispose();

        // Dispose the HUD (and thus any in-flight engine) before the tray
        // so a quit mid-run kills droid's child process tree instead of orphaning it.
        _hud?.Shutdown();
        _hotkey?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
