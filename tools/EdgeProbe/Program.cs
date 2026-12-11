using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AskDroid.Services;
using AskDroid.Views;

namespace AskDroid.EdgeProbe;

/// <summary>
/// Captures the real HUD over a controlled backdrop and measures the pixels
/// outside the panel on all four sides. The offscreen screenshot harness pads
/// the root margin, so it cannot see a shadow clipped by the window bounds;
/// this probe photographs the window at its true size instead.
/// </summary>
internal static class Program
{
    private static readonly Color LightBackdrop = Color.FromRgb(0xEC, 0xEF, 0xF3);
    private static readonly Color DarkBackdrop = Color.FromRgb(0x14, 0x16, 0x18);

    private static Window? _backdrop;

    [STAThread]
    private static int Main(string[] args)
    {
        var tag = args.Length > 0 ? args[0] : "current";
        var outputDirectory = Path.Combine(FindRepositoryRoot(), "docs", "screenshots");
        Directory.CreateDirectory(outputDirectory);

        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            Resources = new ResourceDictionary
            {
                Source = new Uri("/AskDroid;component/AppResources.xaml", UriKind.Relative),
            },
        };
        AppTheme.ApplyTheme(app.Resources, useLightTheme: true);

        var backdrop = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = new SolidColorBrush(LightBackdrop),
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = SystemParameters.VirtualScreenWidth,
            Height = SystemParameters.VirtualScreenHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        backdrop.Show();
        Pump(backdrop, 400);

        var hud = new HudWindow { WindowStartupLocation = WindowStartupLocation.Manual };
        hud.Show();
        hud.Activate();
        Pump(hud, 900);
        _backdrop = backdrop;
        PlaceBehind(hud);

        Console.WriteLine($"   backdrop L{backdrop.Left:0} T{backdrop.Top:0} " +
                          $"W{backdrop.ActualWidth:0} H{backdrop.ActualHeight:0} visible={backdrop.IsVisible}; " +
                          $"hud L{hud.Left:0} T{hud.Top:0} W{hud.ActualWidth:0} H{hud.ActualHeight:0}");

        Report(tag, "hud-default", hud, LightBackdrop, outputDirectory);

        hud.WindowState = WindowState.Maximized;
        Pump(hud, 700);
        Report(tag, "hud-maximized", hud, LightBackdrop, outputDirectory);

        backdrop.Background = new SolidColorBrush(DarkBackdrop);
        Pump(hud, 500);
        Report(tag, "hud-maximized-dark", hud, DarkBackdrop, outputDirectory);

        hud.WindowState = WindowState.Normal;
        Pump(hud, 700);
        Report(tag, "hud-default-dark", hud, DarkBackdrop, outputDirectory);

        backdrop.Close();
        app.Shutdown();
        return 0;
    }

    private static void Report(string tag, string state, HudWindow hud, Color backdropColor, string outputDirectory)
    {
        var dpi = VisualTreeHelper.GetDpi(hud);
        var handle = new WindowInteropHelper(hud).Handle;
        GetWindowRect(handle, out var windowRect);

        var ring = 24;
        var screenLeft = (int)Math.Round(SystemParameters.VirtualScreenLeft * dpi.DpiScaleX);
        var screenTop = (int)Math.Round(SystemParameters.VirtualScreenTop * dpi.DpiScaleY);
        var screenRight = screenLeft + (int)Math.Round(SystemParameters.VirtualScreenWidth * dpi.DpiScaleX);
        var screenBottom = screenTop + (int)Math.Round(SystemParameters.VirtualScreenHeight * dpi.DpiScaleY);

        var captureLeft = Math.Max(screenLeft, windowRect.Left - ring);
        var captureTop = Math.Max(screenTop, windowRect.Top - ring);
        var captureRight = Math.Min(screenRight, windowRect.Right + ring);
        var captureBottom = Math.Min(screenBottom, windowRect.Bottom + ring);
        var capture = CaptureScreen(captureLeft, captureTop, captureRight - captureLeft, captureBottom - captureTop);

        PlaceBehind(hud);
        var panel = (FrameworkElement)hud.Content;
        var origin = panel.TransformToAncestor(hud).Transform(new Point(0, 0));
        var left = (int)Math.Round(origin.X * dpi.DpiScaleX) + (windowRect.Left - capture.Left);
        var top = (int)Math.Round(origin.Y * dpi.DpiScaleY) + (windowRect.Top - capture.Top);
        var width = (int)Math.Round(panel.RenderSize.Width * dpi.DpiScaleX);
        var height = (int)Math.Round(panel.RenderSize.Height * dpi.DpiScaleY);

        var path = Path.Combine(outputDirectory, $"edge-{tag}-{state}.png");
        Save(capture, path);

        Console.WriteLine();
        Console.WriteLine($"── {state} · {capture.Width}×{capture.Height} px at {dpi.DpiScaleX * 100:0}% · {Path.GetFileName(path)}");
        Console.WriteLine($"   window {windowRect.Right - windowRect.Left}×{windowRect.Bottom - windowRect.Top} px; " +
                          $"panel {width}×{height} px at ({left}, {top}) in the capture");

        var panelColor = Pixel(capture, left + width / 2, top + 6);
        var background = backdropColor;
        Console.WriteLine($"   panel {Hex(panelColor)}  backdrop {Hex(background)}  " +
                          $"panel inset {left - (windowRect.Left - capture.Left)} px / " +
                          $"{top - (windowRect.Top - capture.Top)} px from the window edge");

        var maxOffset = Math.Min(48, Math.Min(
            Math.Min(capture.Width - (left + width), left),
            Math.Min(capture.Height - (top + height), top)));

        var y0 = top + height / 3;
        var x0 = left + width / 3;

        Measure("LEFT", background, panelColor, maxOffset, distance => Row(capture, left - 1 - distance, y0, y0 + 24));
        Measure("RIGHT", background, panelColor, maxOffset, distance => Row(capture, left + width + distance, y0, y0 + 24));
        Measure("TOP", background, panelColor, maxOffset, distance => Column(capture, top - 1 - distance, x0, x0 + 24));
        Measure("BOTTOM", background, panelColor, maxOffset, distance => Column(capture, top + height + distance, x0, x0 + 24));
    }

    private static void Measure(string side, Color background, Color panel, int maxOffset, Func<int, Color?> sample)
    {
        var values = new List<string>();
        double peak = 0;
        var settledAt = -1;
        var atEdge = 0.0;

        // Offset 0 may still land on the panel because layout size rounds to
        // whole device pixels; start at the first pixel that is not panel.
        var start = 0;
        for (var k = 0; k <= 6; k++)
        {
            if (sample(k) is not { } probe)
                continue;
            if (Math.Abs(Luminance(probe) - Luminance(panel)) > 4)
            {
                start = k;
                break;
            }
        }

        for (var offset = start; offset <= start + maxOffset; offset++)
        {
            if (sample(offset) is not { } color)
                break;

            var delta = Luminance(color) - Luminance(background);
            if (Math.Abs(delta) > Math.Abs(peak))
                peak = delta;
            if (settledAt < 0 && Math.Abs(delta) <= 1.0)
                settledAt = offset;
            if (offset == start)
                atEdge = delta;

            values.Add($"{offset - start}:{delta:0.0}");
        }

        Console.WriteLine($"   {side,-6} peak {peak,6:0.0}  edge {atEdge,6:0.0}  " +
                          $"settles {(settledAt > 0 ? "+" + settledAt + "px" : "> " + maxOffset + "px")}");
        Console.WriteLine($"          {string.Join(" ", values)}");
    }

    private static Color? Row(Capture capture, int x, int y0, int y1)
    {
        if (x < 0 || x >= capture.Width)
            return null;

        return Average(Enumerable.Range(y0, y1 - y0 + 1)
            .Where(y => y >= 0 && y < capture.Height)
            .Select(y => Pixel(capture, x, y))
            .ToList());
    }

    private static Color? Column(Capture capture, int y, int x0, int x1)
    {
        if (y < 0 || y >= capture.Height)
            return null;

        return Average(Enumerable.Range(x0, x1 - x0 + 1)
            .Where(x => x >= 0 && x < capture.Width)
            .Select(x => Pixel(capture, x, y))
            .ToList());
    }

    private static Color? Average(List<Color> colors)
    {
        if (colors.Count == 0)
            return null;

        return Color.FromRgb(
            (byte)Math.Round(colors.Average(item => item.R)),
            (byte)Math.Round(colors.Average(item => item.G)),
            (byte)Math.Round(colors.Average(item => item.B)));
    }

    private static Color Pixel(Capture capture, int x, int y) =>
        Color.FromRgb(capture.Pixels[(y * capture.Width + x) * 4 + 2],
                      capture.Pixels[(y * capture.Width + x) * 4 + 1],
                      capture.Pixels[(y * capture.Width + x) * 4 + 0]);

    private static double Luminance(Color color) =>
        0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private sealed record Capture(int Left, int Top, int Width, int Height, byte[] Pixels);

    private static Capture CaptureScreen(int left, int top, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memoryDc = CreateCompatibleDC(screenDc);
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };

        var dib = CreateDIBSection(memoryDc, ref header, 0, out var bits, IntPtr.Zero, 0);
        var previous = SelectObject(memoryDc, dib);
        BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, 0x00CC0020 | 0x40000000);

        var pixels = new byte[width * height * 4];
        Marshal.Copy(bits, pixels, 0, pixels.Length);

        SelectObject(memoryDc, previous);
        DeleteObject(dib);
        DeleteDC(memoryDc);
        ReleaseDC(IntPtr.Zero, screenDc);

        return new Capture(left, top, width, height, pixels);
    }

    private static void Save(Capture capture, string path)
    {
        var bitmap = BitmapSource.Create(
            capture.Width, capture.Height, 96, 96, PixelFormats.Bgra32, null,
            capture.Pixels, capture.Width * 4);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Pump(Window window, int milliseconds)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    /// <summary>Puts the backdrop directly under the HUD without an Owner link.</summary>
    private static void PlaceBehind(Window hud)
    {
        if (_backdrop is null)
            return;

        SetWindowPos(new WindowInteropHelper(_backdrop).Handle, new WindowInteropHelper(hud).Handle,
            0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    private static string FindRepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, "AskDroid.csproj")))
                return directory;
            directory = Path.GetDirectoryName(directory);
        }

        return Directory.GetCurrentDirectory();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDc, IntPtr handle);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hDc, ref BITMAPINFOHEADER header, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);
}
