using System;
using System.IO;
using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

[Collection("Process environment")]
public class BinaryDiscoveryTests : TempDirFixture
{
    [Fact]
    public void Resolve_OverridePath_WhenFileExists()
    {
        var fake = Path.Combine(Folder, "droid.cmd");
        File.WriteAllText(fake, "exit 0");
        Assert.Equal(fake, BinaryDiscovery.Resolve(fake));
    }

    [Fact]
    public void Resolve_OverridePath_StripsSurroundingQuotes()
    {
        var fake = Path.Combine(Folder, "droid.exe");
        File.WriteAllBytes(fake, Array.Empty<byte>());
        Assert.Equal(fake, BinaryDiscovery.Resolve($"\"{fake}\""));
    }

    [Fact]
    public void Resolve_OverridePath_WhenMissing_FallsThroughToSearch()
    {
        // A non-existent override is ignored; discovery continues to PATH/user bin.
        // With neither a real droid on PATH nor a fake in ~/.local/bin, this resolves null.
        var resolved = BinaryDiscovery.Resolve(Path.Combine(Folder, "nope.exe"));
        // Can't assert null confidently if the machine happens to have droid on PATH,
        // so only assert it did NOT return the bogus override path.
        Assert.NotEqual(Path.Combine(Folder, "nope.exe"), resolved);
    }

    [Fact]
    public void Resolve_FindsDroidExe_OnPath()
    {
        var fake = Path.Combine(Folder, "droid.exe");
        File.WriteAllBytes(fake, Array.Empty<byte>());

        var saved = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", Folder);
            Assert.Equal(fake, BinaryDiscovery.Resolve(overridePath: null));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
        }
    }

    [Fact]
    public void Resolve_ReturnsNull_WhenNothingMatches()
    {
        var saved = Environment.GetEnvironmentVariable("PATH");
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localBin = Path.Combine(userProfile, ".local", "bin");
        var localDroidExists = File.Exists(Path.Combine(localBin, "droid.exe")) ||
                               File.Exists(Path.Combine(localBin, "droid.cmd")) ||
                               File.Exists(Path.Combine(localBin, "droid.bat")) ||
                               File.Exists(Path.Combine(localBin, "droid"));

        try
        {
            Environment.SetEnvironmentVariable("PATH", Folder);
            var resolved = BinaryDiscovery.Resolve(overridePath: null);
            if (localDroidExists)
                Assert.NotNull(resolved); // machine has droid in ~/.local/bin
            else
                Assert.Null(resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
        }
    }
}
