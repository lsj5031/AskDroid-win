using System.Runtime.InteropServices;

namespace AskDroid.Services;

/// <summary>
/// Hides the window from screen captures while a run is streaming.
/// Uses WDA_EXCLUDEFROMCAPTURE (Win10 2004+) and silently falls back to
/// WDA_NONE on older systems.
/// </summary>
internal static class ScreenShield
{
    internal const int WDA_NONE = 0x0;
    internal const int WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, int affinity);

    /// <summary>Applies a display affinity to a window; degrades to WDA_NONE when unsupported.</summary>
    internal static void Apply(nint hwnd, int affinity)
    {
        try
        {
            if (!SetWindowDisplayAffinity(hwnd, affinity) && affinity != WDA_NONE)
                _ = SetWindowDisplayAffinity(hwnd, WDA_NONE);
        }
        catch
        {
            // Best effort only; the capture shield is optional.
        }
    }

    internal static void Remove(nint hwnd) => SetWindowDisplayAffinity(hwnd, WDA_NONE);

    internal static bool ShouldApply(bool running, bool enabled) => running && enabled;
}
