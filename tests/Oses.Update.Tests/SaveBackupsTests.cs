namespace Oses.Update.Tests;

public class SaveBackupsTests
{
    private static readonly DateTimeOffset Day1 = new(2027, 1, 1, 12, 0, 0, TimeSpan.FromHours(3));

    private static SaveBackups Backups(TempData data, params string[] scope) =>
        new(new GameManifest("farm", "Farm", "1.0.0", "run.sh", null, null, scope.Length > 0 ? scope : null), data.Dir);

    private static string SavePath(TempData data, string rel) => Path.Combine(data.Dir, "saves", "farm", rel);

    private static void Write(TempData data, string rel, string text)
    {
        string path = SavePath(data, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Read(TempData data, string rel) => File.ReadAllText(SavePath(data, rel));

    private static string[] SaveDirs(TempData data) =>
        [.. Directory.GetFileSystemEntries(Path.Combine(data.Dir, "saves")).Select(p => Path.GetFileName(p)!)];

    [Fact]
    public void NothingToCopy()
    {
        using var data = new TempData();
        Assert.Null(Backups(data).Create(Day1));
        Write(data, "stdout.log", "x");
        Write(data, "game.log.1", "x");
        Assert.Null(Backups(data).Create(Day1));
        Assert.Empty(Backups(data).List());
    }

    [Fact]
    public void CopiesOnlyWhenSavesChanged()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        Write(data, "a/save", "день 1");
        SaveBackup? first = b.Create(Day1);
        Assert.NotNull(first);
        Assert.Equal(Day1, first.Time);
        Assert.Equal(b.CurrentFingerprint(), first.Fingerprint);

        Write(data, "stdout.log", "changes every time");
        File.SetLastWriteTimeUtc(SavePath(data, "a/save"), DateTime.UtcNow.AddDays(1));
        Assert.Null(b.Create(Day1.AddHours(1)));

        Write(data, "a/save", "день 2");
        Assert.NotNull(b.Create(Day1.AddHours(2)));
        Assert.Equal([Day1.AddHours(2), Day1], b.List().Select(x => x.Time));
    }

    [Fact]
    public void ScopeLimitsWhatIsCopiedAndRestored()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data, "Game/Saves", "../outside");
        Write(data, "Game/Saves/anna/save", "1");
        Write(data, "Game/options", "old");
        SaveBackup copy = b.Create(Day1)!;

        Write(data, "Game/options", "new");
        Write(data, "Game/SavesOther", "other");
        Assert.Null(b.Create(Day1.AddHours(1)));

        Write(data, "Game/Saves/anna/save", "2");
        Write(data, "Game/Saves/boris/save", "1");
        b.Restore(copy, Day1.AddHours(2));

        Assert.Equal("1", Read(data, "Game/Saves/anna/save"));
        Assert.False(File.Exists(SavePath(data, "Game/Saves/boris/save")));
        Assert.Equal("new", Read(data, "Game/options"));
        Assert.Equal("other", Read(data, "Game/SavesOther"));
    }

    [Fact]
    public void RestoreCanBeUndone()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        Write(data, "save", "1");
        Write(data, "run.log", "log");
        SaveBackup old = b.Create(Day1)!;
        Write(data, "save", "2");

        b.Restore(old, Day1.AddHours(1));
        Assert.Equal("1", Read(data, "save"));
        Assert.Equal("log", Read(data, "run.log"));
        Assert.Equal(old.Fingerprint, b.CurrentFingerprint());
        Assert.Equal(["farm"], SaveDirs(data));

        // The saves replaced by the restore became a copy of their own.
        IReadOnlyList<SaveBackup> list = b.List();
        Assert.Equal(2, list.Count);
        b.Restore(list[0], Day1.AddHours(2));
        Assert.Equal("2", Read(data, "save"));
        Assert.Equal(2, b.List().Count);
    }

    [Fact]
    public void RestoresAfterSavesWereDeleted()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        Write(data, "a/save", "1");
        SaveBackup copy = b.Create(Day1)!;
        Directory.Delete(Path.Combine(data.Dir, "saves"), true);
        b.Restore(copy, Day1.AddHours(1));
        Assert.Equal("1", Read(data, "a/save"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamagedCopyChangesNothing(bool truncate)
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        // Does not compress, so the byte in the middle belongs to the contents and not to some date in a tar header.
        Write(data, "save", Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5000)));
        SaveBackup copy = b.Create(Day1)!;
        byte[] bytes = File.ReadAllBytes(copy.Path);
        if (truncate) bytes = bytes[..(bytes.Length / 2)];
        else bytes[bytes.Length / 2] ^= 0x55;
        File.WriteAllBytes(copy.Path, bytes);
        Write(data, "save", "now");

        var ex = Assert.Throws<SaveBackupException>(() => b.Restore(copy, Day1.AddHours(1)));
        Assert.Equal("копия повреждена", ex.Message);
        Assert.Equal("now", Read(data, "save"));
        Assert.Equal(["farm"], SaveDirs(data));
    }

    [Fact]
    public void RemovesLeftoversOfAPowerLoss()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        Write(data, "save", "1");
        string dir = Path.Combine(data.Dir, "backups", "farm");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "20270101-090000-0123456789abcdef.tar.gz.tmp"), "half");
        Directory.CreateDirectory(Path.Combine(data.Dir, "saves", ".farm.restore", "x"));
        b.Create(Day1);
        Assert.Single(Directory.GetFiles(dir));
        Assert.Equal(["farm"], SaveDirs(data));
    }

    [Fact]
    public void ClockThatWentBackKeepsTheOrder()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        Write(data, "save", "1");
        b.Create(Day1);
        Write(data, "save", "2");
        SaveBackup second = b.Create(Day1.AddYears(-1))!;
        Assert.Equal(second, b.List()[0]);
        Assert.Equal(Day1.AddSeconds(1), second.Time);
    }

    [Fact]
    public void KeepsNewestAndTheLastOfEachDay()
    {
        using var data = new TempData();
        SaveBackups b = Backups(data);
        var times = new List<DateTimeOffset>();
        for (int day = 0; day < 40; day++)
            for (int i = 0; i < 2; i++)
            {
                DateTimeOffset t = Day1.AddDays(day).AddHours(i);
                times.Add(t);
                Write(data, "save", t.ToString("O"));
                b.Create(t);
            }

        times.Reverse();
        IEnumerable<DateTimeOffset> expected = times.Where((t, i) => i < SaveBackups.KeepNewest || (t.Hour == 13 && i / 2 < SaveBackups.KeepDays));
        Assert.Equal(expected, b.List().Select(x => x.Time));
    }

    [Fact]
    public void BackupPathsComeFromTheManifest()
    {
        using var data = new TempData();
        string dir = data.Game("farm");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "game.json"), """{"id":"farm","name":"Farm","version":"1.0.0","exec":"run.sh","backup":["Game/Saves"]}""");
        Assert.Equal(["Game/Saves"], Assert.Single(PackageCatalog.LoadGames(data.Dir)).Game!.Backup!);
    }
}
