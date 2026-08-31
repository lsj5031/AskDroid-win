using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AskDroid.Services;

/// <summary>
/// Builds the tray HICON from the embedded Assets/AskDroid.ico. WPF-only apps
/// don't reference System.Drawing.Common, so the icon is decoded with WPF's
/// bitmap stack and converted to an HICON via CreateIconIndirect.
/// </summary>
internal static class AppIcon
{
    /// <summary>
    /// Returns a 32x32 HICON for the tray (the shell scales it to the tray size),
    /// or IntPtr.Zero on failure so callers can fall back to the default icon.
    /// </summary>
    public static IntPtr TryCreateTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/AskDroid.ico"));
            if (resource is null)
                return IntPtr.Zero;

            byte[] icoBytes;
            using (var buffer = new MemoryStream())
            {
                resource.Stream.CopyTo(buffer);
                icoBytes = buffer.ToArray();
            }

            var decoder = BitmapDecoder.Create(
                new MemoryStream(icoBytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            // Pick the 32px frame (or the closest size available).
            BitmapSource? best = null;
            foreach (var frame in decoder.Frames)
            {
                if (frame.PixelWidth == 32 && frame.PixelHeight == 32)
                {
                    best = frame;
                    break;
                }

                if (best is null ||
                    Math.Abs(frame.PixelWidth - 32) < Math.Abs(best.PixelWidth - 32))
                    best = frame;
            }

            if (best is null)
                return IntPtr.Zero;

            if (best.Format != PixelFormats.Bgra32)
                best = new FormatConvertedBitmap(best, PixelFormats.Bgra32, null, 0);

            int width = best.PixelWidth;
            int height = best.PixelHeight;
            int stride = width * 4;
            var pixels = new byte[stride * height];
            best.CopyPixels(pixels, stride, 0);

            // DIB sections store rows bottom-up; the decoded frame is top-down.
            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };

            IntPtr color = CreateDIBSection(IntPtr.Zero, ref info, DIB_RGB_COLORS,
                out IntPtr bits, IntPtr.Zero, 0);
            if (color == IntPtr.Zero)
                return IntPtr.Zero;

            IntPtr mask = CreateBitmap(width, height, 1, 1, IntPtr.Zero);
            if (mask == IntPtr.Zero)
            {
                DeleteObject(color);
                return IntPtr.Zero;
            }

            for (int y = 0; y < height; y++)
                Marshal.Copy(pixels, y * stride, bits + (height - 1 - y) * stride, stride);

            var iconInfo = new ICONINFO
            {
                fIcon = true,
                hbmMask = mask,
                hbmColor = color,
            };
            IntPtr handle = CreateIconIndirect(ref iconInfo);

            // CreateIconIndirect copies the bitmaps, so the originals can go.
            DeleteObject(color);
            DeleteObject(mask);
            return handle;
        }
        catch
        {
            return IntPtr.Zero; // caller falls back to the default tray icon
        }
    }

    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        // No color table: 32bpp BI_RGB DIBs don't need one.
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel,
        IntPtr colors);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
}
