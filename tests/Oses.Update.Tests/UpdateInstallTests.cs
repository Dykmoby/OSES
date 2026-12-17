namespace Oses.Update.Tests;

public sealed class UpdateInstallTests : IDisposable
{
    private const string ManifestUrl = "https://example.com/dl/manifest.json";
    private const string ArchiveUrl = "https://example.com/dl/pkg.tar.gz";

    private readonly TempData _data = new();
    private FakeHandler _handler = new();

    public void Dispose() => _data.Dispose();

    private InstalledPackage SetupSystem(string current = "1.0.0")
    {
        TempData.AddVersion(_data.System, current, makeCurrent: true);
        _data.WriteConfig($$"""{"updateUrl":"{{ManifestUrl}}"}""");
        return PackageCatalog.LoadSystem(_data.Dir)!;
    }

    private InstalledPackage SetupGame(string id, string current)
    {
        string root = _data.Game(id);
        string v = TempData.AddVersion(root, current, makeCurrent: true);
        string json = $$"""{"id":"{{id}}","name":"Старая","version":"{{current}}","exec":"run.sh","icon":null,"updateUrl":"{{ManifestUrl}}"}""";
        File.WriteAllText(Path.Combine(v, "game.json"), json);
        File.WriteAllText(Path.Combine(root, "game.json"), json);
        return PackageCatalog.LoadGames(_data.Dir).Single();
    }

    private async Task<UpdateCheck> Check(InstalledPackage package, byte[] archive, string version, string? sha = null, long? size = null, string? minSystem = null)
    {
        _handler = new FakeHandler()
            .Serve(ManifestUrl, Hashing.ManifestJson(package.Id, version, "pkg.tar.gz", archive, sha, size, minSystem))
            .Serve(ArchiveUrl, archive);
        return await Client().CheckAsync(package);
    }

    private Func<string, bool>? _sudoersValid;

    private UpdateClient Client() => new(new HttpClient(_handler), _data.Dir, _sudoersValid);

    private string[] VersionsDir(string root) =>
        Directory.GetFileSystemEntries(Path.Combine(root, "versions")).Select(Path.GetFileName).Order().ToArray()!;

    private static string? Target(string root, string name) => new FileInfo(Path.Combine(root, name)).LinkTarget?.Replace('\\', '/');

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task InstallsSystemUpdate()
    {
        InstalledPackage system = SetupSystem();
        byte[] archive = ArchiveBuilder.System("1.1.0").Symlink("oses-system-1.1.0/bin/alias", "tool").Build();
        UpdateCheck check = await Check(system, archive, "1.1.0");
        Assert.True(check.IsNewer);
        var progress = new List<UpdateProgress>();

        await Client().InstallAsync(check, new SyncProgress(progress.Add));

        string v = Path.Combine(_data.System, "versions", "1.1.0");
        Assert.Equal("versions/1.1.0", Target(_data.System, "current"));
        Assert.Equal("versions/1.0.0", Target(_data.System, "previous"));
        Assert.True(File.Exists(Path.Combine(_data.System, "pending")));
        Assert.Equal("1.1.0\n", File.ReadAllText(Path.Combine(v, "version")));
        Assert.Equal("привет", File.ReadAllText(Path.Combine(v, "share", "readme.txt")));
        Assert.True(File.Exists(Path.Combine(v, "bin", "tool")));
        Assert.Equal(["1.0.0", "1.1.0"], VersionsDir(_data.System));
        Assert.Equal("1.1.0", PackageCatalog.LoadSystem(_data.Dir)!.CurrentVersion);

        // The top-level directory of the archive was stripped.
        Assert.False(Directory.Exists(Path.Combine(v, "oses-system-1.1.0")));

        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(v, "bin", "tool")).HasFlag(UnixFileMode.UserExecute));
            Assert.False(File.GetUnixFileMode(Path.Combine(v, "version")).HasFlag(UnixFileMode.UserExecute));
            Assert.Equal("tool", new FileInfo(Path.Combine(v, "bin", "alias")).LinkTarget);
        }

        Assert.Equal(UpdateStage.Done, progress[^1].Stage);
        Assert.Equal(
            [UpdateStage.Downloading, UpdateStage.Verifying, UpdateStage.Extracting, UpdateStage.Switching, UpdateStage.Done],
            progress.Select(p => p.Stage).Distinct());
        Assert.Equal(archive.Length, progress.Where(p => p.Stage == UpdateStage.Downloading).Max(p => p.Done));
        Assert.Equal(archive.Length, progress.First(p => p.Stage == UpdateStage.Downloading).Total);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task OldVersionsArePrunedOnTheNextUpdate()
    {
        InstalledPackage system = SetupSystem();
        await Client_Install(system, "1.1.0");
        system = PackageCatalog.LoadSystem(_data.Dir)!;
        await Client_Install(system, "1.2.0");

        Assert.Equal(["1.1.0", "1.2.0"], VersionsDir(_data.System));
        Assert.Equal("versions/1.1.0", Target(_data.System, "previous"));
        Assert.Equal("1.2.0", PackageCatalog.LoadSystem(_data.Dir)!.CurrentVersion);
    }

    private async Task Client_Install(InstalledPackage package, string version)
    {
        UpdateCheck check = await Check(package, ArchiveBuilder.System(version).Build(), version);
        Assert.Null(check.Error);
        await Client().InstallAsync(check);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task InstallsGameUpdateAndRewritesGameJson()
    {
        InstalledPackage game = SetupGame("demo", "1.0.0");
        UpdateCheck check = await Check(game, ArchiveBuilder.Game("demo", "1.1.0").Build(), "1.1.0");

        await Client().InstallAsync(check);

        string root = _data.Game("demo");
        Assert.Equal("versions/1.1.0", Target(root, "current"));
        Assert.Equal("versions/1.0.0", Target(root, "previous"));
        InstalledPackage updated = PackageCatalog.LoadGames(_data.Dir).Single();
        Assert.Equal("Новая demo", updated.Name);
        Assert.Equal("1.1.0", updated.CurrentVersion);
        Assert.Equal("1.0.0", updated.PreviousVersion);
        Assert.True(updated.Pending);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task GamePackageWithWrongGameJsonIsRejected()
    {
        InstalledPackage game = SetupGame("demo", "1.0.0");
        byte[] archive = ArchiveBuilder.Game("demo", "9.9.9").Build();   // game.json says 9.9.9, manifest says 1.1.0
        UpdateCheck check = await Check(game, archive, "1.1.0");

        await AssertFailsCleanly(check, game.Root, "1.0.0");
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task SystemPackageSudoersIsCheckedBeforeTheSwitch()
    {
        InstalledPackage system = SetupSystem();
        var seen = new List<string>();
        _sudoersValid = path => { seen.Add(File.ReadAllText(path)); return true; };
        byte[] archive = ArchiveBuilder.System("1.1.0").File("oses-system-1.1.0/system/sudoers.d/oses", "# good\n").Build();
        UpdateCheck check = await Check(system, archive, "1.1.0");
        await Client().InstallAsync(check);

        Assert.Equal(["# good\n"], seen);
        Assert.Equal("versions/1.1.0", Target(_data.System, "current"));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task SystemPackageWithBadSudoersIsRejected()
    {
        InstalledPackage system = SetupSystem();
        _sudoersValid = path => !File.ReadAllText(path).Contains("broken");
        byte[] archive = ArchiveBuilder.System("1.1.0").File("oses-system-1.1.0/system/sudoers.d/oses", "pi ALL=(root broken\n").Build();

        UpdateException ex = await AssertFailsCleanly(await Check(system, archive, "1.1.0"), _data.System, "1.0.0");
        Assert.Contains("sudoers", ex.Message);
        Assert.False(File.Exists(Path.Combine(_data.System, "pending")));
    }

    [Fact]
    public void RealVisudoAcceptsTheRepoSudoersAndRejectsGarbage()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/visudo"))
            Assert.Skip("no visudo here");
        string repoSudoers = Path.Combine(RepoRoot(), "system", "sudoers.d", "oses");
        Assert.True(SudoersCheck.IsValid(repoSudoers));
        string bad = Path.Combine(_data.Dir, "bad");
        File.WriteAllText(bad, "pi ALL=(root NOPASSWD /bin/true\n");
        Assert.False(SudoersCheck.IsValid(bad));
    }

    private static string RepoRoot()
    {
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Oses.slnx")))
                return d;
        throw new InvalidOperationException("repository root not found");
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task WrongSha256()
    {
        InstalledPackage system = SetupSystem();
        UpdateCheck check = await Check(system, ArchiveBuilder.System("1.1.0").Build(), "1.1.0", sha: new string('0', 64));

        UpdateException ex = await AssertFailsCleanly(check, _data.System, "1.0.0");
        Assert.Contains("Контрольная сумма", ex.Message);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task WrongSizeInManifest()
    {
        InstalledPackage system = SetupSystem();
        byte[] archive = ArchiveBuilder.System("1.1.0").Build();

        UpdateException tooBig = await AssertFailsCleanly(await Check(system, archive, "1.1.0", size: archive.Length + 10), _data.System, "1.0.0");
        Assert.Contains("Размер", tooBig.Message);

        // Server without Content-Length that sends more than announced.
        UpdateCheck check = await Check(system, archive, "1.1.0", size: archive.Length - 10);
        _handler.Route(ArchiveUrl, () => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new NoLengthContent(archive) });
        UpdateException tooLong = await AssertFailsCleanly(check, _data.System, "1.0.0");
        Assert.Contains("Размер", tooLong.Message);

        // ... and one that sends less.
        check = await Check(system, archive, "1.1.0", size: archive.Length + 10);
        _handler.Route(ArchiveUrl, () => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new NoLengthContent(archive) });
        UpdateException tooShort = await AssertFailsCleanly(check, _data.System, "1.0.0");
        Assert.Contains("не полностью", tooShort.Message);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task DownloadErrorsAreReported()
    {
        InstalledPackage system = SetupSystem();
        UpdateCheck check = await Check(system, ArchiveBuilder.System("1.1.0").Build(), "1.1.0");

        _handler.Route(ArchiveUrl, () => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        UpdateException notFound = await AssertFailsCleanly(check, _data.System, "1.0.0");
        Assert.Contains("404", notFound.Message);

        _handler.Route(ArchiveUrl, () => throw new HttpRequestException("no network"));
        UpdateException offline = await AssertFailsCleanly(check, _data.System, "1.0.0");
        Assert.Contains("нет связи", offline.Message);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task GarbageArchive()
    {
        InstalledPackage system = SetupSystem();
        byte[] junk = new byte[2000];
        new Random(1).NextBytes(junk);

        UpdateException ex = await AssertFailsCleanly(await Check(system, junk, "1.1.0"), _data.System, "1.0.0");

        Assert.Contains("архив", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string> BadArchives => new()
    {
        "traversal-file", "traversal-nested", "absolute-file", "absolute-symlink", "escaping-symlink", "escaping-symlink-nested",
        "two-roots", "file-at-root", "through-symlink", "hardlink-outside", "device-ish-backslash",
    };

    private static byte[] BadArchive(string kind)
    {
        var b = new ArchiveBuilder().Dir("top/").File("top/version", "1.1.0");
        switch (kind)
        {
            case "traversal-file": b.File("top/../../evil.txt", "x"); break;
            case "traversal-nested": b.File("top/a/../../../evil.txt", "x"); break;
            case "absolute-file": b.File("/etc/evil.txt", "x"); break;
            case "absolute-symlink": b.Symlink("top/link", "/etc/passwd"); break;
            case "escaping-symlink": b.Symlink("top/link", "../outside"); break;
            case "escaping-symlink-nested": b.Dir("top/a").Symlink("top/a/link", "../../x"); break;
            case "two-roots": b.File("other/file", "x"); break;
            case "file-at-root": return new ArchiveBuilder().File("version", "1.1.0").Build();
            case "through-symlink": b.Dir("top/d").Symlink("top/d/l", ".").File("top/d/l/x", "x"); b.Symlink("top/up", "d").File("top/up/../../../evil", "x"); break;
            case "hardlink-outside": b.HardLink("top/h", "other/secret"); break;
            case "device-ish-backslash": b.File("top\\..\\..\\evil", "x"); break;
        }
        return b.Build();
    }

    [Theory(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    [MemberData(nameof(BadArchives))]
    public async Task RejectsDangerousArchives(string kind)
    {
        InstalledPackage system = SetupSystem();
        string evil = Path.Combine(_data.Dir, "evil.txt");
        UpdateCheck check = await Check(system, BadArchive(kind), "1.1.0");

        UpdateException ex = await AssertFailsCleanly(check, _data.System, "1.0.0");

        Assert.Contains("архив", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(evil));
        Assert.False(File.Exists(Path.Combine(_data.System, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_data.System, "versions", "evil.txt")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task AcceptsSafeSymlinksAndDotSlashPrefix()
    {
        InstalledPackage system = SetupSystem();
        byte[] archive = new ArchiveBuilder()
            .Dir("./pkg/")
            .File("./pkg/version", "1.1.0\n")
            .Dir("./pkg/lib")
            .File("./pkg/lib/libx.so.1", "elf")
            .Symlink("./pkg/lib/libx.so", "libx.so.1")
            .Symlink("./pkg/liblink", "lib/libx.so.1")
            .Build();
        UpdateCheck check = await Check(system, archive, "1.1.0");

        await Client().InstallAsync(check);

        string v = Path.Combine(_data.System, "versions", "1.1.0");
        Assert.Equal("elf", File.ReadAllText(Path.Combine(v, "lib", "libx.so")));
        if (!OperatingSystem.IsWindows()) Assert.Equal("elf", File.ReadAllText(Path.Combine(v, "liblink")));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task CancellationCleansUp()
    {
        InstalledPackage system = SetupSystem();
        byte[] archive = ArchiveBuilder.System("1.1.0").File("oses-system-1.1.0/big.bin", new byte[300_000]).Build();
        UpdateCheck check = await Check(system, archive, "1.1.0");
        _handler.Route(ArchiveUrl, () => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StallingContent(archive, archive.Length / 2),
        });
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.Stage == UpdateStage.Downloading && p.Done > 0) cts.Cancel();
        });

        // Progress is throttled to 100 ms, so cancel from a timer-independent point: the first chunk was written.
        _ = Task.Run(async () => { await Task.Delay(300); cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().InstallAsync(check, progress, cts.Token));

        Assert.Equal(["1.0.0"], VersionsDir(_data.System));
        Assert.Equal("versions/1.0.0", Target(_data.System, "current"));
        Assert.False(File.Exists(Path.Combine(_data.System, "pending")));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task CancellationDuringExtractionCleansUp()
    {
        InstalledPackage system = SetupSystem();
        var b = ArchiveBuilder.System("1.1.0");
        for (int i = 0; i < 300; i++) b.File($"oses-system-1.1.0/data/f{i}.bin", new byte[20_000]);
        UpdateCheck check = await Check(system, b.Build(), "1.1.0");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.Stage == UpdateStage.Extracting) cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().InstallAsync(check, progress, cts.Token));

        Assert.Equal(["1.0.0"], VersionsDir(_data.System));
        Assert.Equal("versions/1.0.0", Target(_data.System, "current"));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task RefusesChecksWithErrorOrNoUpdate()
    {
        InstalledPackage system = SetupSystem();

        await Assert.ThrowsAsync<UpdateException>(() => Client().InstallAsync(new UpdateCheck(system, null, false, "Нет связи с сервером обновлений")));
        await Assert.ThrowsAsync<UpdateException>(() => Client().InstallAsync(new UpdateCheck(system, null, false, null)));

        UpdateCheck same = await Check(system, ArchiveBuilder.System("1.0.0").Build(), "1.0.0");
        Assert.False(same.IsNewer);
        await Assert.ThrowsAsync<UpdateException>(() => Client().InstallAsync(same));

        UpdateCheck blocked = await Check(SetupGameSafe(), ArchiveBuilder.Game("demo", "1.1.0").Build(), "1.1.0", minSystem: "5.0.0");
        Assert.NotNull(blocked.Error);
        await Assert.ThrowsAsync<UpdateException>(() => Client().InstallAsync(blocked));
        Assert.Equal(["1.0.0"], VersionsDir(_data.System));
    }

    private InstalledPackage SetupGameSafe() => SetupGame("demo", "1.0.0");

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task LeftoversOfAnEarlierInterruptedInstallAreReplaced()
    {
        InstalledPackage system = SetupSystem();
        Directory.CreateDirectory(Path.Combine(_data.System, "versions", "1.1.0.partial", "junk"));
        File.WriteAllText(Path.Combine(_data.System, "versions", ".download-1.1.0.tar.gz"), "half");
        TempData.AddVersion(_data.System, "1.1.0"); // half-installed, never activated
        UpdateCheck check = await Check(system, ArchiveBuilder.System("1.1.0").Build(), "1.1.0");

        await Client().InstallAsync(check);

        Assert.Equal(["1.0.0", "1.1.0"], VersionsDir(_data.System));
        Assert.Equal("1.1.0\n", File.ReadAllText(Path.Combine(_data.System, "versions", "1.1.0", "version")));
    }

    private async Task<UpdateException> AssertFailsCleanly(UpdateCheck check, string root, string expectedCurrent)
    {
        Assert.Null(check.Error);
        UpdateException ex = await Assert.ThrowsAsync<UpdateException>(() => Client().InstallAsync(check));
        Assert.Matches("[а-яА-Я]", ex.Message);
        Assert.Equal([expectedCurrent], VersionsDir(root));
        Assert.Equal($"versions/{expectedCurrent}", Target(root, "current"));
        Assert.False(File.Exists(Path.Combine(root, "pending")));
        return ex;
    }

    private sealed class SyncProgress(Action<UpdateProgress> action) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => action(value);
    }

    /// <summary>Streams the bytes but hides the length, so the size can only be checked while reading.</summary>
    private sealed class NoLengthContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(data, 0, data.Length);
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(data));
    }

    /// <summary>Delivers the first <c>stallAt</c> bytes and then blocks until cancelled.</summary>
    private sealed class StallingContent(byte[] data, int stallAt) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = data.Length; return true; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StallingStream(data, stallAt));
    }

    private sealed class StallingStream(byte[] data, int stallAt) : Stream
    {
        private int _pos;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos >= stallAt)
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            }
            int n = Math.Min(Math.Min(buffer.Length, 10_000), stallAt - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
