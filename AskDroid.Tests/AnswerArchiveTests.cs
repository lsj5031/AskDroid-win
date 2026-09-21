using System.IO;
using System.Linq;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class AnswerArchiveTests : TempDirFixture
{
    [Fact]
    public void Save_WritesMarkdownWithPromptAndAnswer()
    {
        var path = AnswerArchive.Save(Folder, "What is 2+2?", "4", images: null, model: "gpt-5.2", durationSeconds: 1.5);
        Assert.NotNull(path);
        var contents = File.ReadAllText(path!);
        Assert.Contains("What is 2+2?", contents);
        Assert.Contains("4", contents);
        Assert.Contains("gpt-5.2 · 1.5s", contents);
    }

    [Fact]
    public void Save_EmptyAnswer_ReturnsNullAndDoesNotWrite()
    {
        var path = AnswerArchive.Save(Folder, "q", "   ", images: null, model: null, durationSeconds: 0);
        Assert.Null(path);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Save_WritesSiblingImagesWithMatchingNames()
    {
        var png = new AttachedImage(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A }, "image/png", "pic.png");
        var path = AnswerArchive.Save(Folder, "describe this", "red", new[] { png }, model: null, durationSeconds: 1)!;

        var md = Path.GetFileNameWithoutExtension(path);
        var imageFile = Directory.GetFiles(Folder, $"{md}-1.png").Single();
        Assert.Equal(png.Data, File.ReadAllBytes(imageFile));

        var contents = File.ReadAllText(path);
        Assert.Contains($"]({Path.GetFileName(imageFile)})", contents);
    }

    [Fact]
    public void Save_EmptyFolder_UsesProvidedFallbackFolder()
    {
        var path = AnswerArchive.Save(null, "q", "a", images: null, model: null,
            durationSeconds: 0, defaultFolderOverride: Folder);
        Assert.NotNull(path);
        Assert.EndsWith(".md", path!);
        Assert.StartsWith(Folder, path!);
    }

    [Fact]
    public void Save_TwiceInSameSecond_SuffixesSecondFile()
    {
        var first = AnswerArchive.Save(Folder, "q", "a1", images: null, model: null, durationSeconds: 0)!;
        var second = AnswerArchive.Save(Folder, "q", "a2", images: null, model: null, durationSeconds: 0)!;
        Assert.NotEqual(first, second);
        Assert.EndsWith("-2.md", second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void LastSavedFile_ReflectsMostRecentWrite()
    {
        var path = AnswerArchive.Save(Folder, "q", "a", images: null, model: null, durationSeconds: 0);
        Assert.Equal(path, AnswerArchive.LastSavedFile);
    }

    [Fact]
    public void WriteConversation_RewritesOneFileAndNumbersImagesAcrossTurns()
    {
        var firstImage = new AttachedImage(new byte[] { 1 }, "image/png", "one.png");
        var secondImage = new AttachedImage(new byte[] { 2 }, "image/jpeg", "two.jpg");
        var started = new DateTimeOffset(2026, 9, 21, 10, 0, 0, TimeSpan.Zero);

        var first = AnswerArchive.WriteConversation(
            Folder, started,
            [new ArchivedTurn("first", "one", [firstImage], "1.0s")],
            "model-a", EngineKind.Pi, "A title / with symbols");
        var second = AnswerArchive.WriteConversation(
            Folder, started,
            [
                new ArchivedTurn("first", "one", [firstImage], "1.0s"),
                new ArchivedTurn("second", "two", [secondImage], "2.0s"),
            ],
            "model-a", EngineKind.Pi, "A title / with symbols", first.BaseName);

        Assert.Equal(first.MarkdownPath, second.MarkdownPath);
        Assert.Equal("pi-A-title-with-symbols", first.BaseName);
        var markdown = File.ReadAllText(second.MarkdownPath);
        Assert.Contains("## Turn 1", markdown);
        Assert.Contains("## Turn 2", markdown);
        Assert.Contains("pi-A-title-with-symbols-1.png", markdown);
        Assert.Contains("pi-A-title-with-symbols-2.jpg", markdown);
        Assert.Equal(2, second.ImagePaths.Count);
    }
}
