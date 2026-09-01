using System;
using System.IO;
using Xunit;

namespace AskDroid.Tests;

/// <summary>
/// Creates and cleans up a unique temp directory for each test class that
/// inherits from it, so archive/path tests never touch real AppData.
/// </summary>
public abstract class TempDirFixture : IDisposable
{
    protected string Folder { get; }

    protected TempDirFixture()
    {
        Folder = Path.Combine(Path.GetTempPath(), "AskDroid-Tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(Folder, recursive: true); } catch { }
    }
}
