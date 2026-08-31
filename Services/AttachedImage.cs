using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace AskDroid.Services;

/// <summary>
/// An image attached to a question: raw bytes plus the media type droid's
/// JSON-RPC protocol expects. Mirrors AttachedImage.swift from the original.
/// </summary>
internal sealed class AttachedImage
{
    public byte[] Data { get; }
    public string MediaType { get; }
    public string Filename { get; }

    public AttachedImage(byte[] data, string mediaType, string filename)
    {
        Data = data;
        MediaType = mediaType;
        Filename = filename;
    }

    public string FileExtension => MediaType switch
    {
        "image/jpeg" => "jpg",
        "image/gif" => "gif",
        "image/webp" => "webp",
        _ => "png",
    };

    /// <summary>Encodes a pasted clipboard bitmap as PNG, like the original's pasteboard path.</summary>
    public static AttachedImage? FromBitmapSource(BitmapSource? source)
    {
        if (source is null || source.PixelWidth == 0 || source.PixelHeight == 0)
            return null;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return new AttachedImage(buffer.ToArray(), "image/png", "paste.png");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads an image file, sniffing the real type from its magic bytes.</summary>
    public static AttachedImage? FromFile(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            var mediaType = SniffMediaType(data);
            if (mediaType is null)
                return null;

            return new AttachedImage(data, mediaType, Path.GetFileName(path));
        }
        catch
        {
            return null;
        }
    }

    private static string? SniffMediaType(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return "image/png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "image/jpeg";
        if (data.Length >= 4 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x38)
            return "image/gif";
        if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            return "image/webp";
        return null;
    }
}
