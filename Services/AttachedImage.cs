using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace AskDroid.Services;

/// <summary>
/// An image attached to a question: raw bytes plus the media type droid's
/// JSON-RPC protocol expects. Mirrors AttachedImage.swift from the original.
/// </summary>
internal sealed class AttachedImage
{
    /// <summary>
    /// Upper bound on a single attached image's raw bytes. Large images freeze
    /// the UI when read/encoded and can exhaust memory; callers reject beyond this.
    /// </summary>
    public const int MaxImageBytes = 12 * 1024 * 1024; // 12 MB
    public const int MaxImageDimension = 8192;
    public const long MaxImagePixels = 24_000_000;

    public byte[] Data { get; }
    public string MediaType { get; }
    public string Filename { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }

    public AttachedImage(byte[] data, string mediaType, string filename, int pixelWidth = 0, int pixelHeight = 0)
    {
        Data = data;
        MediaType = mediaType;
        Filename = filename;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
    }

    public string FileExtension => MediaType switch
    {
        "image/jpeg" => "jpg",
        "image/gif" => "gif",
        "image/webp" => "webp",
        _ => "png",
    };

    /// <summary>
    /// Result of an attempt to load an attached image, so callers can show a
    /// specific reason for a failure instead of a generic null.
    /// </summary>
    public enum LoadFailure { Unsupported, TooLarge, Error }
    public sealed record LoadResult(AttachedImage? Image, LoadFailure? Failure)
    {
        public bool Success => Image is not null;
        public static LoadResult Ok(AttachedImage image) => new(image, null);
        public static LoadResult Failed(LoadFailure failure) => new(null, failure);
    }

    /// <summary>Encodes a pasted clipboard bitmap as PNG, like the original's pasteboard path.</summary>
    public static AttachedImage? FromBitmapSource(BitmapSource? source)
    {
        if (source is null || !DimensionsAllowed(source.PixelWidth, source.PixelHeight))
            return null;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var buffer = new MemoryStream();
            using (var limited = new SizeLimitedWriteStream(buffer, MaxImageBytes))
                encoder.Save(limited);
            var data = buffer.ToArray();
            return new AttachedImage(
                data, "image/png", "paste.png", source.PixelWidth, source.PixelHeight);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Reads an image file off the UI thread, sniffing the real type from its
    /// magic bytes and rejecting unsupported/oversized files.
    /// </summary>
    public static Task<LoadResult> FromFileAsync(string path) => Task.Run(() =>
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return LoadResult.Failed(LoadFailure.Error);
            if (info.Length > MaxImageBytes)
                return LoadResult.Failed(LoadFailure.TooLarge);

            var data = File.ReadAllBytes(path);
            if (data.Length > MaxImageBytes)
                return LoadResult.Failed(LoadFailure.TooLarge);

            var mediaType = SniffMediaType(data);
            if (mediaType is null || !TryReadDimensions(data, mediaType, out var width, out var height))
                return LoadResult.Failed(LoadFailure.Unsupported);
            if (!DimensionsAllowed(width, height))
                return LoadResult.Failed(LoadFailure.TooLarge);
            if (!ValidateDecodedImage(data, width, height))
                return LoadResult.Failed(LoadFailure.Unsupported);

            return LoadResult.Ok(new AttachedImage(
                data, mediaType, Path.GetFileName(path), width, height));
        }
        catch
        {
            return LoadResult.Failed(LoadFailure.Error);
        }
    });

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

    internal static bool DimensionsAllowed(int width, int height) =>
        width > 0 &&
        height > 0 &&
        width <= MaxImageDimension &&
        height <= MaxImageDimension &&
        (long)width * height <= MaxImagePixels;

    private static bool TryReadDimensions(
        ReadOnlySpan<byte> data, string mediaType, out int width, out int height)
    {
        width = 0;
        height = 0;

        switch (mediaType)
        {
            case "image/png" when data.Length >= 24:
                width = BinaryPrimitives.ReadInt32BigEndian(data[16..20]);
                height = BinaryPrimitives.ReadInt32BigEndian(data[20..24]);
                return width > 0 && height > 0;

            case "image/gif" when data.Length >= 10:
                width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..8]);
                height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..10]);
                return width > 0 && height > 0;

            case "image/jpeg":
                return TryReadJpegDimensions(data, out width, out height);

            case "image/webp":
                return TryReadWebpDimensions(data, out width, out height);

            default:
                return false;
        }
    }

    private static bool ValidateDecodedImage(byte[] data, int width, int height)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            var decoder = BitmapDecoder.Create(
                stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count > 0 &&
                   decoder.Frames.Any(frame =>
                       frame.PixelWidth == width && frame.PixelHeight == height);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadJpegDimensions(
        ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        var offset = 2;

        while (offset + 3 < data.Length)
        {
            if (data[offset++] != 0xFF)
                continue;
            while (offset < data.Length && data[offset] == 0xFF)
                offset++;
            if (offset >= data.Length)
                return false;

            var marker = data[offset++];
            if (marker is 0xD8 or 0xD9 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (offset + 2 > data.Length)
                return false;

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data[offset..(offset + 2)]);
            if (segmentLength < 2 || offset + segmentLength > data.Length)
                return false;

            if (marker is >= 0xC0 and <= 0xC3 or >= 0xC5 and <= 0xC7 or
                >= 0xC9 and <= 0xCB or >= 0xCD and <= 0xCF)
            {
                if (segmentLength < 7)
                    return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..(offset + 5)]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..(offset + 7)]);
                return width > 0 && height > 0;
            }

            offset += segmentLength;
        }

        return false;
    }

    private static bool TryReadWebpDimensions(
        ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 21)
            return false;

        var chunk = System.Text.Encoding.ASCII.GetString(data[12..16]);
        switch (chunk)
        {
            case "VP8X" when data.Length >= 30:
                width = 1 + data[24] + (data[25] << 8) + (data[26] << 16);
                height = 1 + data[27] + (data[28] << 8) + (data[29] << 16);
                return true;

            case "VP8L" when data.Length >= 25 && data[20] == 0x2F:
                width = 1 + data[21] + ((data[22] & 0x3F) << 8);
                height = 1 + (data[22] >> 6) + (data[23] << 2) + ((data[24] & 0x0F) << 10);
                return true;

            case "VP8 " when data.Length >= 30 &&
                                  data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A:
                width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..28]) & 0x3FFF;
                height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..30]) & 0x3FFF;
                return width > 0 && height > 0;

            default:
                return false;
        }
    }

    private sealed class SizeLimitedWriteStream(Stream inner, long maxBytes) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value)
        {
            if (value > maxBytes)
                throw new IOException("Encoded image exceeds the attachment size limit.");
            inner.SetLength(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureCapacity(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureCapacity(buffer.Length);
            inner.Write(buffer);
        }

        private void EnsureCapacity(int additionalBytes)
        {
            if (inner.Position + additionalBytes > maxBytes)
                throw new IOException("Encoded image exceeds the attachment size limit.");
        }
    }
}
