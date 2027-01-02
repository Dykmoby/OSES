namespace Oses.Update.Tests;

public class PackageCatalogTests
{
    [Fact]
    public void SystemIsNullWithoutDirectory()
    {
        using var data = new TempData();
        Assert.Null(PackageCatalog.LoadSystem(data.Dir));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void LoadsSystem()
    {
        using var data = new TempData();
        string v1 = TempData.AddVersion(data.System, "0.1.0", asPrevious: true);
        string v2 = TempData.AddVersion(data.System, "0.2.0", makeCurrent: true);
        File.WriteAllText(Path.Combine(v2, "version"), "0.2.0\n");
        File.WriteAllText(Path.Combine(data.System, "pending"), "0.2.0");
        data.WriteConfig("""{"updateUrl":"https://example.com/m.json","language":"ru"}""");

        InstalledPackage? system = PackageCatalog.LoadSystem(data.Dir);

        Assert.NotNull(system);
        Assert.True(system.IsSystem);
        Assert.Equal("oses-system", system.Id);
        Assert.Equal(data.System, system.Root);
        Assert.Equal("0.2.0", system.CurrentVersion);
        Assert.Equal("0.1.0", system.PreviousVersion);
        Assert.True(system.Pending);
        Assert.Equal("https://example.com/m.json", system.UpdateUrl);
        Assert.Null(system.Game);
    }

    [Fact]
    public void SystemWithoutVersionOrConfig()
    {
        using var data = new TempData();
        Directory.CreateDirectory(data.System);
        data.WriteConfig("{ broken");

        InstalledPackage? system = PackageCatalog.LoadSystem(data.Dir);

        Assert.NotNull(system);
        Assert.Null(system.CurrentVersion);
        Assert.Equal(PackageCatalog.DefaultSystemUpdateUrl, system.UpdateUrl);
        Assert.False(system.Pending);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"language":"ru"}""")]
    [InlineData("""{"updateUrl":null}""")]
    [InlineData("""{"updateUrl":"  "}""")]
    [InlineData("""{"updateUrl":"https://github.com/<owner>/oses/releases/latest/download/manifest.json"}""")]
    public void SystemUpdateUrlFallsBackToDefault(string? config)
    {
        using var data = new TempData();
        Directory.CreateDirectory(data.System);
        if (config != null)
            data.WriteConfig(config);

        Assert.Equal(PackageCatalog.DefaultSystemUpdateUrl, PackageCatalog.LoadSystem(data.Dir)!.UpdateUrl);
    }

    [Fact]
    public void GamesSortedByNameAndBrokenSkipped()
    {
        using var data = new TempData();
        Write(data, "zeta", """{"id":"zeta","name":"Zeta","version":"1.0.0","exec":"run.sh","icon":null,"updateUrl":null}""");
        Write(data, "alpha", """{"id":"alpha","name":"alpha game","version":"2.0.0","exec":"run.sh","icon":"icon.png","updateUrl":"https://e.com/m.json"}""");
        Write(data, "stardew-valley", """{"id":"stardew-valley","name":"Stardew Valley","version":"1.6.15-oses.0.3.1","exec":"run.sh"}""");
        Write(data, "badjson", "{ not json");
        Write(data, "empty", "");
        Write(data, "noid", """{"name":"x","version":"1","exec":"run.sh"}""");
        Write(data, "wrongid", """{"id":"other","name":"x","version":"1","exec":"run.sh"}""");
        Write(data, "Upper", """{"id":"Upper","name":"x","version":"1","exec":"run.sh"}""");
        Write(data, "noexec", """{"id":"noexec","name":"x","version":"1"}""");
        Write(data, "escape", """{"id":"escape","name":"x","version":"1","exec":"../../bin/sh"}""");
        Directory.CreateDirectory(Path.Combine(data.Dir, "games", "nomanifest"));
        File.WriteAllText(Path.Combine(data.Dir, "games", "stray-file.txt"), "x");
        var log = new List<string>();

        IReadOnlyList<InstalledPackage> games = PackageCatalog.LoadGames(data.Dir, log.Add);

        Assert.Equal(["alpha", "stardew-valley", "zeta"], games.Select(g => g.Id));
        Assert.Equal(8, log.Count);
        Assert.Contains(log, l => l.StartsWith("badjson"));

        InstalledPackage alpha = games[0];
        Assert.False(alpha.IsSystem);
        Assert.Equal("alpha game", alpha.Name);
        Assert.Equal("2.0.0", alpha.CurrentVersion);   // no current link: falls back to game.json
        Assert.Equal("https://e.com/m.json", alpha.UpdateUrl);
        Assert.Equal("run.sh", alpha.Game!.Exec);
        Assert.Null(alpha.IconPath);                   // icon file does not exist
        Assert.Null(games[2].UpdateUrl);
        Assert.NotNull(PackageCatalog.LoadGames(data.Dir));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public void GameVersionIconAndPendingComeFromTheLayout()
    {
        using var data = new TempData();
        string root = data.Game("stardew-valley");
        Write(data, "stardew-valley", """{"id":"stardew-valley","name":"Stardew Valley","version":"1.6.15-oses.0.3.1","exec":"run.sh","icon":"icon.png"}""");
        string v = TempData.AddVersion(root, "1.6.15-oses.0.3.1", makeCurrent: true);
        TempData.AddVersion(root, "1.6.14", asPrevious: true);
        File.WriteAllBytes(Path.Combine(v, "icon.png"), [1]);
        File.WriteAllText(Path.Combine(root, "pending"), "");

        InstalledPackage game = Assert.Single(PackageCatalog.LoadGames(data.Dir));

        Assert.Equal("1.6.15-oses.0.3.1", game.CurrentVersion);
        Assert.Equal("1.6.14", game.PreviousVersion);
        Assert.True(game.Pending);
        Assert.Equal(Path.Combine(root, "current", "icon.png"), game.IconPath);
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData(""","kind":"game" """, false, true)]
    [InlineData(""","kind":"app" """, true, false)]
    [InlineData(""","kind":"app","backup":["profile"]""", true, true)]
    public void KindTellsApplicationsFromGames(string extra, bool app, bool backups)
    {
        using var data = new TempData();
        Directory.CreateDirectory(data.Game("x"));
        File.WriteAllText(Path.Combine(data.Game("x"), "game.json"), $$"""{"id":"x","name":"X","version":"1.0.0","exec":"run.sh"{{extra}}}""");
        GameManifest game = Assert.Single(PackageCatalog.LoadGames(data.Dir)).Game!;
        Assert.Equal((app, backups), (game.IsApp, game.HasBackups));
    }

    [Fact]
    public void NoGamesDirectoryGivesEmptyList() =>
        Assert.Empty(PackageCatalog.LoadGames(Path.Combine(Path.GetTempPath(), "oses-nonexistent-" + Guid.NewGuid().ToString("N"))));

    private static void Write(TempData data, string dir, string json)
    {
        string root = data.Game(dir);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "game.json"), json);
    }
}
