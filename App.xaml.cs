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
        // Tray events arrive inside the shell notification window's native hook.
        // Defer them so a modal Settings dialog or Quit cannot reenter (or
        // dispose) that window while the shell callback is still on the stack.
        _tray.Clicked += () => PostToUi(ToggleHud);
        _tray.ToggleRequested += () => PostToUi(ToggleHud);
        _tray.SettingsRequested += () => PostToUi(OpenSettingsWindow);
        _tray.QuitRequested += () => PostToUi(Quit);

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

    private void PostToUi(Action action)
    {
        if (_shuttingDown || Dispatcher.HasShutdownStarted)
            return;

        try
        {
            Dispatcher.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // The dispatcher began shutting down between the check and the post.
        }
    }

    private void Quit()
    {
        // Stop late tray/hotkey events immediately; OnExit also sets this flag
        // before disposing the windows and native helpers.
        _shuttingDown = true;
        Shutdown();
    }

    private void ToggleHud()
    {
        if (_shuttingDown || _hud is null || _hud.IsClosed)
            return;
        _hud.ToggleFromHotkey();
    }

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
        if (_shuttingDown || _hud is null || _hud.IsClosed)
            return;

        try
        {
            var settings = new SettingsWindow { Owner = _hud };
            settings.ShowDialog();
        }
        catch (Exception ex)
        {
            // A settings failure (including a XAML/resource problem while the
            // window loads) must not escape the tray callback and terminate
            // the app. The HUD stays usable; the user can retry.
            MessageBox.Show(
                $"Could not open Settings.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "AskDroid", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ReloadFromSettings();
    }

    private void ReloadFromSettings()
    {
        if (_shuttingDown || _hud is null || _hud.IsClosed)
            return;

        try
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
            _hud.ReloadSettings();
            _hud.ReconcileScreenShield();
        }
        catch (Exception ex)
        {
            // The file is saved; a failure while applying it (for example a
            // window handle going away) must not terminate the app.
            MessageBox.Show(
                $"Settings were saved, but could not be applied.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "AskDroid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
