using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AskDroid.Screenshots;

/// <summary>
/// Tiles every capture into one labelled sheet so the whole product can be
/// reviewed without opening 50 files.
/// </summary>
internal static class ContactSheet
{
    private const int Columns = 4;
    private const double CellWidth = 392;
    private const double ImageWidth = 368;
    private const double LabelHeight = 30;
    private const double Margin = 12;

    public static void Write(IReadOnlyList<CaptureResult> results, string directory)
    {
        if (results.Count == 0)
            return;

        var thumbs = results
            .Select(result => (Result: result, Source: Load(result, directory)))
            .Where(item => item.Source is not null)
            .Select(item => (item.Result, Source: item.Source!))
            .ToArray();
        if (thumbs.Length == 0)
            return;

        var widths = new double[thumbs.Length];
        var heights = new double[thumbs.Length];
        for (var index = 0; index < thumbs.Length; index++)
        {
            widths[index] = thumbs[index].Source.PixelWidth * 96.0 / thumbs[index].Source.DpiX;
            heights[index] = thumbs[index].Source.PixelHeight * 96.0 / thumbs[index].Source.DpiY;
        }

        var rows = (int)Math.Ceiling(thumbs.Length / (double)Columns);
        var top = Margin;
        var rowTops = new double[rows];
        for (var row = 0; row < rows; row++)
        {
            rowTops[row] = top;
            var tallest = 0.0;
            for (var column = 0; column < Columns; column++)
            {
                var index = row * Columns + column;
                if (index < heights.Length)
                    tallest = Math.Max(tallest, heights[index]);
            }
            top += tallest + LabelHeight + Margin;
        }

        var sheetHeight = top;
        var sheetWidth = CellWidth * Columns + Margin * 2;

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(
                new SolidColorBrush(Color.FromRgb(0x20, 0x22, 0x26)),
                null,
                new Rect(0, 0, sheetWidth, sheetHeight));

            var labelBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEA));
            var groupBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAD));

            for (var index = 0; index < thumbs.Length; index++)
            {
                var row = index / Columns;
                var column = index % Columns;
                var left = Margin + column * CellWidth;
                var height = heights[index];
                var imageTop = rowTops[row];

                context.DrawImage(
                    thumbs[index].Source,
                    new Rect(left, imageTop, widths[index], height));

                var label = new FormattedText(
                    thumbs[index].Result.Id,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"),
                    11,
                    labelBrush,
                    1.0);
                context.DrawText(label, new Point(left + 2, imageTop + height + 6));

                var detail = new FormattedText(
                    $"{thumbs[index].Result.Group} · {thumbs[index].Result.Width:0}×{thumbs[index].Result.Height:0} DIP",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),
                    10,
                    groupBrush,
                    1.0);
                context.DrawText(detail, new Point(left + 2, imageTop + height + 18));
            }
        }

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(sheetWidth), (int)Math.Ceiling(sheetHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        using var stream = File.Create(Path.Combine(directory, "contact-sheet.png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static BitmapSource? Load(CaptureResult result, string directory)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.Combine(directory, result.PngPath), UriKind.Absolute);
            if (result.Width > ImageWidth)
            {
                // DecodePixelWidth is physical pixels: a 150% capture carries
                // that many more pixels per DIP than a 96 DPI one.
                var pixelsPerDip = result.PixelWidth / result.Width;
                image.DecodePixelWidth = Math.Max(1, (int)Math.Round(ImageWidth * pixelsPerDip));
            }
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
