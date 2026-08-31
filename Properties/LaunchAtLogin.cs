using System;
using Microsoft.Win32;

namespace AskDroid.Properties
{
    /// <summary>
    /// Launch-at-login via the per-user HKCU\...\Run key, mirroring the
    /// original macOS launch-at-login helper.
    /// </summary>
    internal static class LaunchAtLogin
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AskDroid";

        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (key is null)
                    return;

                if (enabled)
                {
                    var exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe))
                    {
                        // Running via `dotnet run`: skip rather than persist a bogus entry.
                        return;
                    }

                    // /hidden mirrors the original: a login launch stays out of
                    // the way until the user presses the hotkey.
                    key.SetValue(ValueName, $"\"{exe}\" /hidden");
                }
                else
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }
            catch
            {
                // Best effort; the settings checkbox reflects actual state on next read.
            }
        }
    }
}
