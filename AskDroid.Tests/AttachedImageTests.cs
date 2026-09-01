using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class AttachedImageTests : TempDirFixture
{
    // Valid PNG plus header-only fixtures used to verify decoder validation.
    private static readonly byte[] PngMagic = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "probe-image.png"));
    private static readonly byte[] JpegMagic =
        { 0xFF, 0xD8, 0xFF, 0xC0, 0, 7, 8, 0, 1, 0, 1, 1, 1, 0x11, 0 };
    private static readonly byte[] GifMagic =
        { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 1, 0, 1, 0 };
    private static readonly byte[] WebpMagic =
        { 0x52, 0x49, 0x46, 0x46, 0x1E, 0, 0, 0, 0x57, 0x45, 0x42, 0x50,
          0x56, 0x50, 0x38, 0x58, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    private static async Task<AttachedImage?> FromFileAsync(string path)
    {
        var result = await AttachedImage.FromFileAsync(path);
        return result.Image;
    }

    [Fact]
    public async Task FromFile_ValidPngIsAccepted()
    {
        var path = Path.Combine(Folder, "img.png");
        File.WriteAllBytes(path, PngMagic);

        var attached = await FromFileAsync(path);
        Assert.NotNull(attached);
        Assert.Equal("image/png", attached!.MediaType);
        Assert.Equal("png", attached.FileExtension);
        Assert.Equal(32, attached.PixelWidth);
        Assert.Equal(32, attached.PixelHeight);
    }

    [Fact]
    public async Task FromFile_HeaderOnlyFixturesAreRejected()
    {
        foreach (var (name, bytes) in new[]
        {
            ("jpg", JpegMagic),
            ("gif", GifMagic),
            ("webp", WebpMagic),
        })
        {
            var path = Path.Combine(Folder, $"invalid.{name}");
            File.WriteAllBytes(path, bytes);
            var result = await AttachedImage.FromFileAsync(path);
            Assert.False(result.Success);
            Assert.Equal(AttachedImage.LoadFailure.Unsupported, result.Failure);
        }
    }

    [Fact]
    public async Task FromFile_UnknownMagicBytes_ReturnsUnsupportedFailure()
    {
        var path = Path.Combine(Folder, "img.bin");
        File.WriteAllBytes(path, new byte[] { 0x00, 0x01, 0x02, 0x03 });

        var result = await AttachedImage.FromFileAsync(path);
        Assert.False(result.Success);
        Assert.Equal(AttachedImage.LoadFailure.Unsupported, result.Failure);
    }

    [Fact]
    public async Task FromFile_TooLargeFile_ReturnsTooLargeFailure()
    {
        var path = Path.Combine(Folder, "huge.png");
        // Report a length beyond the cap without actually writing 12 MB on disk.
        File.WriteAllBytes(path, PngMagic);
        // Write a file whose reported length is over the limit by appending zero-filled padding.
        using (var fs = File.Create(path))
        {
            fs.Write(PngMagic, 0, PngMagic.Length);
            fs.SetLength(AttachedImage.MaxImageBytes + 1);
        }

        var result = await AttachedImage.FromFileAsync(path);
        Assert.False(result.Success);
        Assert.Equal(AttachedImage.LoadFailure.TooLarge, result.Failure);
    }

    [Fact]
    public async Task FromFile_PreservesFilename()
    {
        var path = Path.Combine(Folder, "my-screenshot.png");
        File.WriteAllBytes(path, PngMagic);

        var attached = await FromFileAsync(path);
        Assert.Equal("my-screenshot.png", attached!.Filename);
    }

    [Fact]
    public async Task FromFile_MissingFile_ReturnsErrorFailure()
    {
        var result = await AttachedImage.FromFileAsync(Path.Combine(Folder, "nope.png"));
        Assert.False(result.Success);
        Assert.Equal(AttachedImage.LoadFailure.Error, result.Failure);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(6000, 4000, true)]
    [InlineData(6001, 4000, false)]
    [InlineData(8193, 1, false)]
    [InlineData(1, 8193, false)]
    [InlineData(0, 100, false)]
    public void DimensionsAllowed_BoundsSidesAndDecodedPixels(
        int width, int height, bool expected)
    {
        Assert.Equal(expected, AttachedImage.DimensionsAllowed(width, height));
    }

    [Fact]
    public void FileExtension_PngIsDefaultForUnknownMediaType()
    {
        var attached = new AttachedImage(new byte[] { 1 }, "image/avif", "x.avif");
        Assert.Equal("png", attached.FileExtension);
    }

    [Fact]
    public void FileExtension_MapsAllKnownTypes()
    {
        Assert.Equal("jpg", new AttachedImage(Array.Empty<byte>(), "image/jpeg", "x").FileExtension);
        Assert.Equal("gif", new AttachedImage(Array.Empty<byte>(), "image/gif", "x").FileExtension);
        Assert.Equal("webp", new AttachedImage(Array.Empty<byte>(), "image/webp", "x").FileExtension);
        Assert.Equal("png", new AttachedImage(Array.Empty<byte>(), "image/png", "x").FileExtension);
    }
}
