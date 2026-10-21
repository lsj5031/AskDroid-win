using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AskDroid.Screenshots;

/// <summary>A window plus the root visual that should be photographed.</summary>
internal sealed class ScreenInstance(Window window, FrameworkElement root, Action? afterLayout = null)
{
    public Window Window { get; } = window;
    public FrameworkElement Root { get; } = root;
    public Action? AfterLayout { get; } = afterLayout;
}

internal sealed class CaptureOptions
{
    /// <summary>Exact client width in DIPs; null means "let the content decide" (SizeToContent width).</summary>
    public double? FixedWidth { get; init; }

    /// <summary>Exact client height in DIPs; null means SizeToContent height.</summary>
    public double? FixedHeight { get; init; }

    /// <summary>Clamp for SizeToContent height windows (for example Settings' MaxHeight).</summary>
    public double MaxHeight { get; init; } = double.PositiveInfinity;

    /// <summary>Extra breathing room so drop shadows are not cropped.</summary>
    public double Pad { get; init; } = 28;

    public double Scale { get; init; } = 1;

    public Color Desktop { get; init; } = Color.FromRgb(0xE9, 0xED, 0xF2);
}

internal sealed record ElementInfo(
    string Screen,
    string Kind,
    string Type,
    string Name,
    Rect Bounds,
    double FontSize,
    int FontWeight,
    string? Text,
    string Foreground,
    string Background,
    double Opacity,
    bool Enabled,
    bool Truncated,
    bool Clipped,
    bool Scrolled,
    double? Contrast,
    string Note);

internal sealed class CaptureResult
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Group { get; init; }
    public required string Notes { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
    public required string PngPath { get; init; }
    public required IReadOnlyList<ElementInfo> Elements { get; init; }
    public required double CaptureMs { get; init; }
    public required string Ascii { get; init; }
    public required long OpaquePixels { get; init; }
}

internal static class Capture
{
    public static CaptureResult CaptureScreen(
        string id,
        string title,
        string group,
        string notes,
        ScreenInstance instance,
        string outputDirectory,
        CaptureOptions options)
    {
        var stopwatch = Stopwatch.StartNew();
        var root = instance.Root;

        // Grow the root margin instead of the bitmap so effects (drop shadows)
        // that paint outside the layout bounds are not cut off.
        var margin = root.Margin;
        root.Margin = new Thickness(
            margin.Left + options.Pad,
            margin.Top + options.Pad,
            margin.Right + options.Pad,
            margin.Bottom + options.Pad);

        var measureWidth = options.FixedWidth is { } fixedWidth
            ? fixedWidth + options.Pad * 2
            : double.PositiveInfinity;
        var measureHeight = options.FixedHeight is { } fixedHeight
            ? fixedHeight + options.Pad * 2
            : double.IsPositiveInfinity(options.MaxHeight)
                ? double.PositiveInfinity
                : options.MaxHeight + options.Pad * 2;

        root.Measure(new Size(measureWidth, measureHeight));
        var desired = root.DesiredSize;

        var width = options.FixedWidth is { } requestedWidth
            ? requestedWidth + options.Pad * 2
            : desired.Width;
        var height = options.FixedHeight is { } requestedHeight
            ? requestedHeight + options.Pad * 2
            : Math.Min(desired.Height, measureHeight);

        // Second pass: star-sized rows only collapse correctly once the final
        // height is known, so measure again with the clamped extent.
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        instance.AfterLayout?.Invoke();
        root.UpdateLayout();

        // Arrange places root's own coordinate origin inside its margin, so
        // root-relative bounds need that offset to line up with the bitmap.
        var elements = Snapshot(id, root, options.Desktop, new Vector(root.Margin.Left, root.Margin.Top));

        var scale = options.Scale;
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(height * scale));
        var bitmap = new RenderTargetBitmap(
            pixelWidth, pixelHeight, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var stride = pixelWidth * 4;
        var premultiplied = new byte[stride * pixelHeight];
        bitmap.CopyPixels(premultiplied, stride, 0);

        var opaque = CompositeOver(premultiplied, pixelWidth, pixelHeight, options.Desktop);
        var frame = BitmapSource.Create(
            pixelWidth, pixelHeight, 96 * scale, 96 * scale,
            PixelFormats.Bgra32, null, opaque.Pixels, stride);
        frame.Freeze();

        Directory.CreateDirectory(outputDirectory);
        var fileName = id + ".png";
        using (var stream = File.Create(Path.Combine(outputDirectory, fileName)))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            encoder.Save(stream);
        }

        stopwatch.Stop();
        return new CaptureResult
        {
            Id = id,
            Title = title,
            Group = group,
            Notes = notes,
            Width = width,
            Height = height,
            PixelWidth = pixelWidth,
            PixelHeight = pixelHeight,
            PngPath = fileName,
            Elements = elements,
            CaptureMs = stopwatch.Elapsed.TotalMilliseconds,
            Ascii = ToAscii(opaque.Pixels, pixelWidth, pixelHeight, options.Desktop),
            OpaquePixels = opaque.NonBackgroundPixels,
        };
    }

    private sealed record OpaqueFrame(byte[] Pixels, long NonBackgroundPixels);

    private static OpaqueFrame CompositeOver(byte[] premultipliedBgra, int width, int height, Color background)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        long distinct = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * stride + x * 4;
                var alpha = premultipliedBgra[index + 3] / 255.0;
                var blue = alpha <= 0 ? 0 : premultipliedBgra[index + 0] / alpha;
                var green = alpha <= 0 ? 0 : premultipliedBgra[index + 1] / alpha;
                var red = alpha <= 0 ? 0 : premultipliedBgra[index + 2] / alpha;

                var outBlue = (byte)Math.Round(blue * alpha + background.B * (1 - alpha));
                var outGreen = (byte)Math.Round(green * alpha + background.G * (1 - alpha));
                var outRed = (byte)Math.Round(red * alpha + background.R * (1 - alpha));

                pixels[index + 0] = outBlue;
                pixels[index + 1] = outGreen;
                pixels[index + 2] = outRed;
                pixels[index + 3] = 255;

                if (Math.Abs(outRed - background.R) > 3 ||
                    Math.Abs(outGreen - background.G) > 3 ||
                    Math.Abs(outBlue - background.B) > 3)
                    distinct++;
            }
        }

        return new OpaqueFrame(pixels, distinct);
    }

    /// <summary>Coarse luminance preview used to eyeball a capture from the console.</summary>
    private static string ToAscii(byte[] bgra, int width, int height, Color background)
    {
        const int columns = 92;
        var rows = Math.Max(1, (int)Math.Round(columns * (height / (double)width) * 0.5));
        var builder = new System.Text.StringBuilder(rows * (columns + 1));
        var ramp = " .:-=+*#%@";

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var x = Math.Min(width - 1, column * width / columns);
                var y = Math.Min(height - 1, row * height / rows);
                var index = (y * width + x) * 4;
                var blue = bgra[index + 0] / 255.0;
                var green = bgra[index + 1] / 255.0;
                var red = bgra[index + 2] / 255.0;
                var luminance = 0.2126 * red + 0.7152 * green + 0.0722 * blue;

                var backgroundLuminance = (0.2126 * background.R + 0.7152 * background.G +
                    0.0722 * background.B) / 255.0;
                var delta = Math.Abs(luminance - backgroundLuminance);
                var level = (int)Math.Round(delta * (ramp.Length - 1) * 2.2);
                builder.Append(ramp[Math.Clamp(level, 0, ramp.Length - 1)]);
            }
            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static List<ElementInfo> Snapshot(
        string screen,
        FrameworkElement root,
        Color desktop,
        Vector frameOffset)
    {
        var items = new List<ElementInfo>();
        Walk(root, root, desktop, 1.0, false, screen, items);
        if (frameOffset != default)
        {
            for (var index = 0; index < items.Count; index++)
            {
                items[index] = items[index] with
                {
                    Bounds = new Rect(
                        items[index].Bounds.X + frameOffset.X,
                        items[index].Bounds.Y + frameOffset.Y,
                        items[index].Bounds.Width,
                        items[index].Bounds.Height),
                };
            }
        }

        return items;
    }

    private static void Walk(DependencyObject node, Visual root, Color background, double opacity,
        bool scrolled, string screen, List<ElementInfo> items)
    {
        if (node is FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible)
                return;
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return;
        }

        if (node is UIElement visual)
        {
            // IsVisible is false for a detached visual tree (nothing is on screen), so
            // visibility is tracked through the Visibility property instead.
            opacity *= visual.Opacity;
        }

        if (node is FrameworkElement frameworkElement)
        {
            var effectiveBackground = background;
            // Only containers propagate a backdrop. A Control.Background (a CheckBox,
            // for example) paints chrome around the glyph, not the text behind it.
            var brush = node switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                _ => null,
            };
            if (brush is SolidColorBrush { Color.A: > 0 } solid)
                effectiveBackground = Composite(solid.Color, background);

            if (TryDescribe(frameworkElement, root, screen, effectiveBackground, opacity, scrolled) is { } info &&
                info.Bounds.Width > 0 && info.Bounds.Height > 0)
            {
                items.Add(info);
            }

            background = effectiveBackground;
        }

        var isScrolled = scrolled || node is ScrollContentPresenter;
        var childCount = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(node, index);
            Walk(child, root, background, opacity, isScrolled, screen, items);
        }
    }

    private static ElementInfo? TryDescribe(FrameworkElement element, Visual root, string screen,
        Color background, double opacity, bool scrolled)
    {
        Rect bounds;
        try
        {
            bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var type = element.GetType().Name;
        var clipped = LayoutInformation.GetLayoutClip(element) is not null;

        if (element is RichTextBox richText)
        {
            var text = new TextRange(richText.Document.ContentStart, richText.Document.ContentEnd)
                .Text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length == 0)
                return null;

            var color = ResolveColor(richText.Foreground) ?? Colors.Black;
            var effective = Blend(color, background, opacity);
            return new ElementInfo(
                screen, "RichText", type, Name(element), bounds,
                richText.FontSize, richText.FontWeight.ToOpenTypeWeight(),
                Shorten(text), Hex(color), Hex(background), opacity,
                element.IsEnabled, false, clipped, scrolled,
                Ratio(effective, background), "document");
        }

        if (element is TextBlock textBlock && !string.IsNullOrWhiteSpace(textBlock.Text))
        {
            var color = ResolveColor(textBlock.Foreground) ?? Colors.Black;
            var effective = Blend(color, background, opacity);
            var truncated = IsTruncated(textBlock);
            return new ElementInfo(
                screen, "Text", type, Name(element), bounds,
                textBlock.FontSize, textBlock.FontWeight.ToOpenTypeWeight(),
                Shorten(textBlock.Text), Hex(color), Hex(background), opacity,
                element.IsEnabled, truncated, clipped, scrolled,
                Ratio(effective, background), $"{textBlock.TextWrapping}/{textBlock.TextTrimming}");
        }

        if (element is AccessText accessText && !string.IsNullOrWhiteSpace(accessText.Text))
        {
            var color = ResolveColor(accessText.Foreground) ?? Colors.Black;
            var effective = Blend(color, background, opacity);
            return new ElementInfo(
                screen, "Text", type, Name(element), bounds,
                accessText.FontSize, accessText.FontWeight.ToOpenTypeWeight(),
                Shorten(accessText.Text), Hex(color), Hex(background), opacity,
                element.IsEnabled, false, clipped, scrolled,
                Ratio(effective, background), "access");
        }

        if (element is Button or CheckBox or ComboBox or TextBox or ListBoxItem or ToggleButton or RepeatButton)
        {
            return new ElementInfo(
                screen, "Control", type, Name(element), bounds,
                element is Control control ? control.FontSize : 0,
                element is Control weighted ? weighted.FontWeight.ToOpenTypeWeight() : 400,
                element switch
                {
                    ContentControl { Content: string text } => Shorten(text),
                    TextBox box => Shorten(box.Text),
                    _ => null,
                },
                string.Empty, Hex(background), opacity, element.IsEnabled,
                false, clipped, scrolled, null, string.Empty);
        }

        return null;
    }

    public static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                return match;
            if (FindDescendant<T>(child) is { } nested)
                return nested;
        }

        return null;
    }

    /// <summary>
    /// Flags text that does not fit its box: either the ellipsis is doing its job,
    /// or — with TextTrimming disabled — the glyphs are hard-clipped mid-character.
    /// </summary>
    internal static bool IsTruncated(TextBlock block)
    {
        if (block.ActualWidth <= 0 ||
            string.IsNullOrWhiteSpace(block.Text))
            return false;

        var available = new Rect(block.RenderSize);
        if (LayoutInformation.GetLayoutClip(block) is { } clip)
            available.Intersect(clip.Bounds);
        if (available.IsEmpty || available.Width <= 0 || available.Height <= 0)
            return true;

        // Re-measure without trimming or a height cap, but keep the actual wrapping
        // width. A two-line status can fit horizontally and still lose later lines.
        var measured = new TextBlock
        {
            Text = block.Text,
            FontFamily = block.FontFamily,
            FontSize = block.FontSize,
            FontStyle = block.FontStyle,
            FontWeight = block.FontWeight,
            FontStretch = block.FontStretch,
            FlowDirection = block.FlowDirection,
            Language = block.Language,
            Padding = block.Padding,
            TextWrapping = block.TextWrapping,
            TextTrimming = TextTrimming.None,
            LineHeight = block.LineHeight,
            LineStackingStrategy = block.LineStackingStrategy,
        };
        TextOptions.SetTextFormattingMode(measured, TextOptions.GetTextFormattingMode(block));
        Typography.SetNumeralAlignment(measured, Typography.GetNumeralAlignment(block));
        measured.Measure(new Size(
            block.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : available.Width,
            double.PositiveInfinity));

        return measured.DesiredSize.Width > available.Width + 1.5 ||
               measured.DesiredSize.Height > available.Height + 1.5;
    }

    public static Color? ResolveColor(Brush? brush) =>
        brush is SolidColorBrush solid ? solid.Color : null;

    public static Color Composite(Color foreground, Color background)
    {
        var alpha = foreground.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(foreground.R * alpha + background.R * (1 - alpha)),
            (byte)Math.Round(foreground.G * alpha + background.G * (1 - alpha)),
            (byte)Math.Round(foreground.B * alpha + background.B * (1 - alpha)));
    }

    /// <summary>Text drawn with an element opacity blends the glyph toward the backdrop.</summary>
    public static Color Blend(Color foreground, Color background, double opacity)
    {
        // Composite already resolves the brush alpha into an opaque color; only
        // the element opacity is left to apply here.
        var color = Composite(foreground, background);
        var alpha = Math.Clamp(opacity, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(color.R * alpha + background.R * (1 - alpha)),
            (byte)Math.Round(color.G * alpha + background.G * (1 - alpha)),
            (byte)Math.Round(color.B * alpha + background.B * (1 - alpha)));
    }

    public static double Ratio(Color foreground, Color background)
    {
        var first = Luminance(foreground);
        var second = Luminance(background);
        var lighter = Math.Max(first, second);
        var darker = Math.Min(first, second);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var channel = value / 255.0;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    public static string Hex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string Name(FrameworkElement element) => string.IsNullOrEmpty(element.Name) ? "-" : element.Name;

    private static string Shorten(string text)
    {
        var collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 140 ? collapsed : collapsed[..140] + "…";
    }
}
