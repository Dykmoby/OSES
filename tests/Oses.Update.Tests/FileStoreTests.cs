namespace Oses.Update.Tests;

public class FileStoreTests
{
    private static (TempData Data, FileStore Store) Make(long free = long.MaxValue)
    {
        var data = new TempData();
        var store = new FileStore(data.Dir, _ => free);
        store.EnsureRoot();
        return (data, store);
    }

    private static string Put(string folder, string rel, string text = "x")
    {
        string path = Path.Combine(folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static string[] Names(string folder) =>
        [.. Directory.GetFileSystemEntries(folder).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    private static NameConflict Never(FileConflict c) => throw new InvalidOperationException("no conflict expected: " + c.Source);

    [Fact]
    public void ListsFoldersFirst()
    {
        var (data, store) = Make();
        using var _ = data;
        Put(store.Root, "б.txt", "12345");
        Put(store.Root, "a.txt");
        Put(store.Root, "z/inner");
        Put(store.Root, ".oses-tmp/left");
        IReadOnlyList<FileItem> items = store.List(store.Root);
        Assert.Equal(["z", "a.txt", "б.txt"], items.Select(i => i.Name));
        Assert.True(items[0].IsFolder);
        Assert.Equal(5, items[2].Size);
    }

    [Fact]
    public void OnlyTheUsersFolderCanBeChanged()
    {
        var (data, store) = Make();
        using var _ = data;
        string save = Put(data.Dir, "saves/farm/save", "ферма");
        string folder = Path.GetDirectoryName(save)!;
        string mine = Put(store.Root, "mine");

        Assert.False(store.CanWrite(folder));
        Assert.False(store.CanWrite(data.Dir));
        Assert.False(store.CanWrite(store.Root + "/../saves/farm"));
        Assert.False(store.CanWrite(store.Root + "2"));
        Assert.Throws<FileStoreException>(() => store.Delete([save]));
        Assert.Throws<FileStoreException>(() => store.Delete([mine, save]));
        Assert.Throws<FileStoreException>(() => store.Delete([store.Root]));
        Assert.Throws<FileStoreException>(() => store.Rename(save, "b"));
        Assert.Throws<FileStoreException>(() => store.CreateFolder(folder, "b"));
        Assert.Throws<FileStoreException>(() => store.Transfer([save], store.Root, move: true, Never));
        Assert.Throws<FileStoreException>(() => store.Transfer([mine], folder, move: false, Never));
        Assert.Equal("ферма", File.ReadAllText(save));
        Assert.True(File.Exists(mine));

        store.Transfer([save], store.Root, move: false, Never); // reading is fine
        Assert.Equal("ферма", File.ReadAllText(Path.Combine(store.Root, "save")));
    }

    [Fact]
    public void LinksAreNeverFollowed()
    {
        if (!Env.CanSymlink) Assert.Skip("no symlinks here");
        var (data, store) = Make();
        using var _ = data;
        string save = Put(data.Dir, "saves/farm/save");
        string link = Path.Combine(store.Root, "link");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(save)!);

        Assert.False(store.CanWrite(link));
        Assert.Throws<FileStoreException>(() => store.Delete([Path.Combine(link, "save")]));
        string copy = store.Transfer([link], store.CreateFolder(store.Root, "d"), move: false, Never).Paths[0];
        Assert.NotNull(new FileInfo(copy).LinkTarget);
        store.Delete([link]);
        Assert.Equal(["d"], Names(store.Root));
        Assert.True(File.Exists(save));
    }

    [Fact]
    public void CopiesATreeAndReportsProgress()
    {
        var (data, store) = Make();
        using var _ = data;
        Put(store.Root, "a/b/one", "1234");
        Put(store.Root, "a/two", "56");
        Put(store.Root, "a/.hidden", "7");
        string target = store.CreateFolder(store.Root, "to");
        var time = new DateTime(2020, 5, 5, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(store.Root, "a/two"), time);
        var seen = new List<FileProgress>();

        store.Transfer([Path.Combine(store.Root, "a")], target, move: false, Never, seen.Add);
        Assert.Equal("1234", File.ReadAllText(Path.Combine(target, "a/b/one")));
        Assert.Equal("7", File.ReadAllText(Path.Combine(target, "a/.hidden")));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Path.Combine(target, "a/two")));
        Assert.Equal(new FileProgress("a", 1, 1, 7, 7), seen[^1]);
        Assert.Equal(["a", "to"], Names(store.Root));
        Assert.Equal(new FileTotals(7, 3, 1), store.Measure([Path.Combine(store.Root, "a")]));
    }

    [Fact]
    public void CopyNextToTheOriginalGetsANumber()
    {
        var (data, store) = Make();
        using var _ = data;
        string file = Put(store.Root, "a.tar.gz"), hidden = Put(store.Root, ".rc"), folder = Path.GetDirectoryName(Put(store.Root, "v1.2/x"))!;
        store.Transfer([file, hidden, folder], store.Root, move: false, Never);
        store.Transfer([file], store.Root, move: false, Never);
        Assert.Equal([".rc", ".rc (2)", "a.tar (2).gz", "a.tar (3).gz", "a.tar.gz", "v1.2", "v1.2 (2)"], Names(store.Root));
        store.Transfer([file], store.Root, move: true, Never); // already there
        Assert.True(File.Exists(file));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConflictsAreResolvedAsAsked(bool move)
    {
        var (data, store) = Make();
        using var _ = data;
        string[] sources = [Put(store.Root, "skip", "new"), Put(store.Root, "both.txt", "new"), Put(store.Root, "over", "new"),
            Path.GetDirectoryName(Put(store.Root, "dir/new"))!, Put(store.Root, "free", "new")];
        string to = store.CreateFolder(store.Root, "to");
        Put(to, "skip", "old");
        Put(to, "both.txt", "old");
        Put(to, "over", "old");
        Put(to, "dir/old");
        Put(to, "dir/both", "old");
        Put(store.Root, "dir/both", "new");
        Put(store.Root, "kind");
        Put(to, "kind/inner"); // a folder under the name of a file: not a question
        sources = [.. sources, Path.Combine(store.Root, "kind")];

        var asked = new List<(string, bool, int)>();
        store.Transfer(sources, to, move, c =>
        {
            asked.Add((Path.GetFileName(c.Source), c.IsFolder, c.Left));
            return Path.GetFileName(c.Source) switch
            {
                "skip" => NameConflict.Skip, "both.txt" => NameConflict.KeepBoth, _ => NameConflict.Replace,
            };
        });
        Assert.Equal([("skip", false, 4), ("both.txt", false, 3), ("over", false, 2), ("dir", true, 1), ("both", false, 0)], asked);
        Assert.Equal(["both (2).txt", "both.txt", "dir", "free", "kind", "kind (2)", "over", "skip"], Names(to));
        Assert.Equal("old", File.ReadAllText(Path.Combine(to, "skip")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(to, "both.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(to, "over")));
        Assert.Equal(["both", "new", "old"], Names(Path.Combine(to, "dir"))); // merged
        Assert.Equal("new", File.ReadAllText(Path.Combine(to, "dir/both")));
        Assert.Equal(move ? ["skip", "to"] : ["both.txt", "dir", "free", "kind", "over", "skip", "to"], Names(store.Root));
    }

    [Fact]
    public void MergingByAMoveLeavesWhatWasSkipped()
    {
        var (data, store) = Make();
        using var _ = data;
        Put(store.Root, "a/keep", "new");
        Put(store.Root, "a/sub/go", "new");
        string to = store.CreateFolder(store.Root, "to");
        Put(to, "a/keep", "old");
        Put(to, "a/sub/old");
        store.Transfer([Path.Combine(store.Root, "a")], to, move: true, c => c.IsFolder ? NameConflict.Replace : NameConflict.Skip);
        Assert.Equal(["keep"], Names(Path.Combine(store.Root, "a")));
        Assert.Equal(["go", "old"], Names(Path.Combine(to, "a/sub")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(to, "a/keep")));
    }

    [Fact]
    public void StoppingAtAQuestionChangesNothing()
    {
        var (data, store) = Make();
        using var _ = data;
        string free = Put(store.Root, "a"), taken = Put(store.Root, "b");
        string to = store.CreateFolder(store.Root, "to");
        Put(to, "b");
        Assert.Throws<OperationCanceledException>(() => store.Transfer([free, taken], to, move: true, _ => throw new OperationCanceledException()));
        Assert.Equal(["b"], Names(to));
        Assert.Equal(["a", "b", "to"], Names(store.Root));
    }

    [Fact]
    public void AFolderCannotGoIntoItselfOrReplaceItsParent()
    {
        var (data, store) = Make();
        using var _ = data;
        string inner = Put(store.Root, "a/a/file");
        string outer = Path.Combine(store.Root, "a"), middle = Path.Combine(outer, "a");
        foreach (bool move in new[] { false, true })
        {
            Assert.Throws<FileStoreException>(() => store.Transfer([outer], middle, move, Never));
            Assert.Throws<FileStoreException>(() => store.Transfer([outer], outer, move, Never));
            Assert.Throws<FileStoreException>(() => store.Transfer([middle], store.Root, move, _ => NameConflict.Replace));
        }
        Assert.True(File.Exists(inner));
    }

    [Fact]
    public void KeepsRoomForSaves()
    {
        var (data, store) = Make(FileStore.Reserve + 3);
        using var _ = data;
        string big = Put(store.Root, "big", "1234"), ok = Put(store.Root, "ok", "123");
        string to = store.CreateFolder(store.Root, "to");
        var full = Assert.Throws<NoSpaceException>(() => store.Transfer([big], to, move: false, Never));
        Assert.Equal((4, 3), (full.Needed, full.Free));
        store.Transfer([ok], to, move: false, Never);
        store.Transfer([big], to, move: true, Never); // takes no space
        Assert.Equal(["big", "ok"], Names(to));
    }

    [Fact]
    public void CancelLeavesNothingHalfDone()
    {
        var (data, store) = Make();
        using var _ = data;
        string one = Put(store.Root, "one"), two = Put(store.Root, "two/x");
        string to = store.CreateFolder(store.Root, "to");
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => store.Transfer([one, Path.GetDirectoryName(two)!], to, move: false, Never,
            p => { if (p.Item == 2) cancel.Cancel(); }, cancel.Token));
        Assert.Equal(["one"], Names(to));
        Assert.Equal(["one", "to", "two"], Names(store.Root));
    }

    [Fact]
    public void RenamesAndChecksNames()
    {
        var (data, store) = Make();
        using var _ = data;
        string a = Put(store.Root, "a");
        Put(store.Root, "b");
        foreach (string bad in new[] { "", "  ", "..", ".", "x/y", "x\ny", "b", ".oses-tmp", new string('я', 128) })
            Assert.Throws<FileStoreException>(() => store.Rename(a, bad));
        Assert.Equal(a, store.Rename(a, "a"));
        store.Rename(a, new string('я', 127));
        Assert.Equal(["b", new string('я', 127)], Names(store.Root));
        string full = Path.Combine(store.Root, new string('я', 127));
        store.Transfer([full], store.Root, move: false, Never); // the number still fits
        Assert.Equal(3, Names(store.Root).Length);
    }

    [Fact]
    public void DeletesTrees()
    {
        var (data, store) = Make();
        using var _ = data;
        Put(store.Root, "a/b/c");
        store.Delete([Path.Combine(store.Root, "a"), Put(store.Root, "f")]);
        Assert.Empty(Names(store.Root));
    }

    /// <summary>A stick is a folder that says when it is opened for writing.</summary>
    private static (FileDrive Drive, List<bool> Log) Stick(TempData data, string fileSystem = "exfat", bool locked = false)
    {
        string root = Directory.CreateDirectory(Path.Combine(data.Dir, "stick")).FullName;
        var log = new List<bool>();
        return (new FileDrive(root, fileSystem, on => { log.Add(on); return !locked; }), log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoesToAStickAndBack(bool move)
    {
        var (data, store) = Make();
        using var _ = data;
        var (stick, log) = Stick(data);
        Assert.False(store.CanWrite(stick.Root));
        store.Drives = [stick];
        Assert.True(store.CanWrite(stick.Root));
        Put(store.Root, "a/b/one", "1234");
        Put(store.Root, "two", "56");
        var seen = new List<FileProgress>();

        store.Transfer([Path.Combine(store.Root, "a"), Path.Combine(store.Root, "two")], stick.Root, move, Never, seen.Add);
        Assert.Equal([true, false], log);
        Assert.Equal(new FileProgress("two", 2, 2, 6, 6), seen[^1]);
        Assert.Equal("1234", File.ReadAllText(Path.Combine(stick.Root, "a/b/one")));
        Assert.Equal(["a", "two"], Names(stick.Root));
        Assert.Equal(move ? [] : ["a", "two"], Names(store.Root));

        string back = store.CreateFolder(store.Root, "back");
        store.Transfer([Path.Combine(stick.Root, "a")], back, move, Never);
        Assert.Equal("1234", File.ReadAllText(Path.Combine(back, "a/b/one")));
        Assert.Equal(move ? ["two"] : ["a", "two"], Names(stick.Root));
        store.Delete([Path.Combine(stick.Root, "two")]);
        store.Rename(store.CreateFolder(stick.Root, "x"), "X");
        Assert.Equal(move ? ["X"] : ["X", "a"], Names(stick.Root));
        Assert.Equal(log.Count(on => on), log.Count(on => !on));

        store.Drives = []; // pulled out
        Assert.Throws<FileStoreException>(() => store.CreateFolder(stick.Root, "y"));
    }

    [Fact]
    public void MovingToAStickMergesAndKeepsWhatWasSkipped()
    {
        var (data, store) = Make();
        using var _ = data;
        var (stick, _) = Stick(data);
        store.Drives = [stick];
        Put(store.Root, "a/keep", "new");
        Put(store.Root, "a/over", "new");
        Put(store.Root, "a/go", "new");
        Put(stick.Root, "a/keep", "old");
        Put(stick.Root, "a/over", "old");
        store.Transfer([Path.Combine(store.Root, "a")], stick.Root, move: true,
            c => Path.GetFileName(c.Source) == "keep" ? NameConflict.Skip : NameConflict.Replace);
        Assert.Equal(["keep"], Names(Path.Combine(store.Root, "a")));
        Assert.Equal(["go", "keep", "over"], Names(Path.Combine(stick.Root, "a")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(stick.Root, "a/keep")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(stick.Root, "a/over")));
    }

    [Fact]
    public void AStickThatCannotBeWrittenToLosesNothing()
    {
        var (data, store) = Make();
        using var _ = data;
        var (stick, _) = Stick(data, locked: true);
        store.Drives = [stick];
        string mine = Put(store.Root, "mine"), theirs = Put(stick.Root, "theirs");
        Assert.Throws<FileStoreException>(() => store.Transfer([mine], stick.Root, move: true, Never));
        Assert.Throws<FileStoreException>(() => store.Transfer([theirs], store.Root, move: true, Never));
        Assert.Throws<FileStoreException>(() => store.Delete([theirs]));
        store.Transfer([theirs], store.Root, move: false, Never); // reading is fine
        Assert.Equal(["mine", "theirs"], Names(store.Root));
        Assert.Equal(["theirs"], Names(stick.Root));
    }

    [Fact]
    public void AStickNeedsItsOwnRoomButNoReserve()
    {
        var (data, store) = Make(free: 3);
        using var _ = data;
        var (stick, _) = Stick(data);
        store.Drives = [stick];
        store.Transfer([Put(store.Root, "ok", "123")], stick.Root, move: false, Never);
        var full = Assert.Throws<NoSpaceException>(() => store.Transfer([Put(store.Root, "big", "1234")], stick.Root, move: true, Never));
        Assert.Equal((4, 3, false), (full.Needed, full.Free, full.OnCard));
        Assert.True(File.Exists(Path.Combine(store.Root, "big")));
    }

    [Fact]
    public void WhatAStickCannotHoldIsFoundBeforeCopying()
    {
        var (data, store) = Make();
        using var _ = data;
        var (stick, log) = Stick(data, "vfat");
        store.Drives = [stick];
        foreach (string bad in new[] { "a:b", "what?", "end.", "end " })
            Assert.Throws<FileStoreException>(() => store.CreateFolder(stick.Root, bad));
        string folder = Path.GetDirectoryName(Put(store.Root, "d/first"))!;
        if (!OperatingSystem.IsWindows())
        {
            string colon = Put(folder, "z:1");
            var error = Assert.Throws<FileStoreException>(() => store.Transfer([folder], stick.Root, move: false, Never));
            Assert.Contains("z:1", error.Message);
            File.Delete(colon);
            using (var big = new FileStream(Path.Combine(folder, "big"), FileMode.Create)) big.SetLength(1L << 32); // sparse
            Assert.Contains("FAT32", Assert.Throws<FileStoreException>(() => store.Transfer([folder], stick.Root, move: false, Never)).Message);
            File.Delete(Path.Combine(folder, "big"));
        }
        Assert.Empty(log);
        Assert.Empty(Names(stick.Root));

        if (!Env.CanSymlink) return;
        File.CreateSymbolicLink(Path.Combine(folder, "link"), "first");
        Assert.Throws<FileStoreException>(() => store.Transfer([folder], stick.Root, move: true, Never));
        Assert.Equal(1, store.Transfer([folder], stick.Root, move: false, Never).LinksLeft);
        Assert.Equal(["first"], Names(Path.Combine(stick.Root, "d")));
        Assert.Equal(["first", "link"], Names(folder));
    }

    [Fact]
    public void LeftoversOnAStickAreRemoved()
    {
        var (data, store) = Make();
        using var _ = data;
        var (stick, log) = Stick(data);
        store.Drives = [stick];
        store.CleanDrives();
        Assert.Empty(log);
        Put(stick.Root, ".oses-tmp/0/half");
        store.CleanDrives();
        Assert.Empty(Names(stick.Root));
        Assert.Equal([true, false], log);
    }

    [Fact]
    public void WritesAFileInOneStep()
    {
        var (data, store) = Make(free: 10); // the reserve is not for this
        using var _ = data;
        string path = store.CreateFile(store.Root, "a.txt");
        Assert.Equal("", File.ReadAllText(path));
        store.Overwrite(path, "текст"u8.ToArray());
        Assert.Equal("текст", File.ReadAllText(path));
        Assert.Equal(["a.txt"], Names(store.Root));

        Assert.Throws<FileStoreException>(() => store.CreateFile(store.Root, "a.txt"));
        Assert.Equal("a (2).txt", Path.GetFileName(store.CreateFile(store.Root, "a.txt", anyName: true)));
        Assert.Throws<FileStoreException>(() => store.CreateFile(store.Root, " "));
        string save = Put(data.Dir, "saves/farm/save", "ферма");
        Assert.Throws<FileStoreException>(() => store.Overwrite(save, default));
        Assert.Throws<FileStoreException>(() => store.CreateFile(Path.GetDirectoryName(save)!, "b"));
        Assert.Equal("ферма", File.ReadAllText(save));

        if (!Env.CanSymlink) return;
        string link = Path.Combine(store.Root, "link");
        File.CreateSymbolicLink(link, save);
        Assert.Throws<FileStoreException>(() => store.Overwrite(link, default));
        Assert.Equal("ферма", File.ReadAllText(save));
    }

    [Fact]
    public void WritesToAStickOnlyWhileItIsOpen()
    {
        var (data, store) = Make();
        using var _ = data;
        string root = Path.Combine(data.Dir, "usb");
        Directory.CreateDirectory(root);
        var calls = new List<bool>();
        bool works = true;
        store.Drives = [new FileDrive(root, "vfat", on => { calls.Add(on); return works; })];
        string path = store.CreateFile(root, "a.txt", "1"u8.ToArray());
        store.Overwrite(path, "2"u8.ToArray());
        Assert.Equal([true, false, true, false], calls);
        works = false;
        Assert.Throws<FileStoreException>(() => store.Overwrite(path, "3"u8.ToArray()));
        Assert.Equal("2", File.ReadAllText(path));
        Assert.Throws<FileStoreException>(() => store.CreateFile(root, "a?.txt"));
    }
}
