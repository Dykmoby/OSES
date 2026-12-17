namespace Oses.Update.Tests;

public class PackageSwitcherTests
{
    private static string? Target(string root, string name) => new FileInfo(Path.Combine(root, name)).LinkTarget?.Replace('\\', '/');

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void FirstActivationHasNoPrevious()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "1.0.0");

        PackageSwitcher.Activate(data.System, "1.0.0");

        Assert.Equal("versions/1.0.0", Target(data.System, "current"));
        Assert.Null(Target(data.System, "previous"));
        Assert.True(File.Exists(Path.Combine(data.System, "pending")));
        Assert.Equal("1.0.0", PackageCatalog.LoadSystem(data.Dir)!.CurrentVersion);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void SecondActivationMovesCurrentToPrevious()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "1.0.0", makeCurrent: true);
        TempData.AddVersion(data.System, "1.1.0");

        PackageSwitcher.Activate(data.System, "1.1.0");

        Assert.Equal("versions/1.1.0", Target(data.System, "current"));
        Assert.Equal("versions/1.0.0", Target(data.System, "previous"));
        Assert.True(File.Exists(Path.Combine(data.System, "pending")));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(data.System), e => Path.GetFileName(e).StartsWith('.'));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void ReactivatingCurrentKeepsPrevious()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "0.9.0", asPrevious: true);
        TempData.AddVersion(data.System, "1.0.0", makeCurrent: true);

        PackageSwitcher.Activate(data.System, "1.0.0");

        Assert.Equal("versions/1.0.0", Target(data.System, "current"));
        Assert.Equal("versions/0.9.0", Target(data.System, "previous"));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void GameManifestIsCopiedToTheGameRoot()
    {
        using var data = new TempData();
        string root = data.Game("g");
        string v1 = TempData.AddVersion(root, "1.0.0", makeCurrent: true);
        File.WriteAllText(Path.Combine(v1, "game.json"), """{"id":"g","name":"Old","version":"1.0.0","exec":"run.sh"}""");
        File.WriteAllText(Path.Combine(root, "game.json"), File.ReadAllText(Path.Combine(v1, "game.json")));
        string v2 = TempData.AddVersion(root, "1.1.0");
        File.WriteAllText(Path.Combine(v2, "game.json"), """{"id":"g","name":"New","version":"1.1.0","exec":"run.sh"}""");

        PackageSwitcher.Activate(root, "1.1.0");

        Assert.Contains("\"New\"", File.ReadAllText(Path.Combine(root, "game.json")));
        Assert.Equal("New", PackageCatalog.LoadGames(data.Dir).Single().Name);
    }

    [Fact]
    public void RejectsMissingAndUnsafeVersions()
    {
        using var data = new TempData();
        Directory.CreateDirectory(data.System);

        Assert.Throws<DirectoryNotFoundException>(() => PackageSwitcher.Activate(data.System, "9.9.9"));
        Assert.Throws<ArgumentException>(() => PackageSwitcher.Activate(data.System, "../evil"));
        Assert.Throws<ArgumentException>(() => PackageSwitcher.Activate(data.System, ""));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void PruneKeepsOnlyCurrentAndPrevious()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "0.7.0");
        TempData.AddVersion(data.System, "0.8.0");
        TempData.AddVersion(data.System, "0.9.0", asPrevious: true);
        TempData.AddVersion(data.System, "1.0.0", makeCurrent: true);
        Directory.CreateDirectory(Path.Combine(data.System, "versions", "1.1.0.partial", "x"));
        File.WriteAllText(Path.Combine(data.System, "versions", ".download-1.1.0.tar.gz"), "x");

        PackageSwitcher.Prune(data.System);

        Assert.Equal(["0.9.0", "1.0.0"], Directory.GetFileSystemEntries(Path.Combine(data.System, "versions")).Select(Path.GetFileName).Order());
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void PruneRemovesReadOnlyTrees()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "1.0.0", makeCurrent: true);
        string old = TempData.AddVersion(data.System, "0.5.0");
        if (!OperatingSystem.IsWindows())
        {
            string sub = Directory.CreateDirectory(Path.Combine(old, "ro")).FullName;
            File.WriteAllText(Path.Combine(sub, "f"), "x");
            File.SetUnixFileMode(sub, (UnixFileMode)0x16D); // r-xr-xr-x
        }

        PackageSwitcher.Prune(data.System);

        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void PruneDoesNothingWithoutCurrent()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "0.5.0");
        TempData.AddVersion(data.System, "0.6.0");

        PackageSwitcher.Prune(data.System);

        Assert.Equal(2, Directory.GetDirectories(Path.Combine(data.System, "versions")).Length);
    }
}
