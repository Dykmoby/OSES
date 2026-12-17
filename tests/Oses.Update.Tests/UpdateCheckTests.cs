namespace Oses.Update.Tests;

public class UpdateCheckTests
{
    private const string ManifestUrl = "https://example.com/releases/latest/download/manifest.json";

    private static InstalledPackage Sys(string? version = "0.1.0", string? url = ManifestUrl, string root = "/nowhere/system") =>
        new("oses-system", "OSES", root, version, null, false, url, true, null, null);

    private static InstalledPackage Game(string? version = "1.0.0", string? url = ManifestUrl, string root = "/nowhere/games/g") =>
        new("g", "G", root, version, null, false, url, false, null, null);

    private static UpdateClient Client(FakeHandler handler, string? dataDir = null) => new(new HttpClient(handler), dataDir);

    private static string Json(string version = "0.2.0", string url = "pkg.tar.gz", string id = "oses-system", string? minSystem = null, string sha = "aa") =>
        $$"""{"id":"{{id}}","version":"{{version}}","url":"{{url}}","sha256":"{{new string('a', 64)}}","size":100,"minSystem":{{(minSystem == null ? "null" : $"\"{minSystem}\"")}},"notes":"n"}""";

    [Fact]
    public async Task ParsesManifestAndFindsNewerVersion()
    {
        var handler = new FakeHandler().Serve(ManifestUrl, Json());

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.Null(check.Error);
        Assert.True(check.IsNewer);
        Assert.Equal("0.2.0", check.Manifest!.Version);
        Assert.Equal(100, check.Manifest.Size);
        Assert.Equal("n", check.Manifest.Notes);
        Assert.Null(check.Manifest.MinSystem);
    }

    [Theory]
    [InlineData("pkg.tar.gz", "https://example.com/releases/latest/download/pkg.tar.gz")]
    [InlineData("sub/pkg.tar.gz", "https://example.com/releases/latest/download/sub/pkg.tar.gz")]
    [InlineData("../pkg.tar.gz", "https://example.com/releases/latest/pkg.tar.gz")]
    [InlineData("/dl/pkg.tar.gz", "https://example.com/dl/pkg.tar.gz")]
    [InlineData("https://cdn.example.org/a/pkg.tar.gz", "https://cdn.example.org/a/pkg.tar.gz")]
    public async Task ResolvesRelativeUrls(string url, string expected)
    {
        var handler = new FakeHandler().Serve(ManifestUrl, Json(url: url));

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.Null(check.Error);
        Assert.Equal(expected, check.Manifest!.Url);
    }

    [Theory]
    [InlineData("0.1.0")]
    [InlineData("0.0.9")]
    public async Task NotNewer(string version)
    {
        var handler = new FakeHandler().Serve(ManifestUrl, Json(version: version));

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.Null(check.Error);
        Assert.False(check.IsNewer);
        Assert.NotNull(check.Manifest);
    }

    [Fact]
    public async Task NoUpdateUrl()
    {
        UpdateCheck check = await Client(new FakeHandler()).CheckAsync(Game(url: null));

        Assert.NotNull(check.Error);
        Assert.False(check.IsNewer);
        Assert.Null(check.Manifest);
    }

    [Fact]
    public async Task HttpErrorsBecomeMessages()
    {
        UpdateCheck notFound = await Client(new FakeHandler()).CheckAsync(Sys());
        Assert.Contains("404", notFound.Error);

        var broken = new FakeHandler().Route(ManifestUrl, () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
        UpdateCheck failed = await Client(broken).CheckAsync(Sys());
        Assert.Contains("500", failed.Error);
    }

    [Fact]
    public async Task NetworkFailureBecomesMessage()
    {
        var handler = new FakeHandler().Route(ManifestUrl, () => throw new HttpRequestException("boom"));

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.Equal("Нет связи с сервером обновлений", check.Error);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"id":"oses-system","version":"x.y","url":"p","sha256":"aa","size":1}""")]
    [InlineData("""{"id":"oses-system","version":"0.2.0","url":"p","sha256":"nothex","size":1}""")]
    [InlineData("""{"id":"oses-system","version":"0.2.0","url":"p","sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","size":0}""")]
    [InlineData("""{"id":"oses-system","version":"../../etc","url":"p","sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","size":5}""")]
    [InlineData("""{"id":"oses-system","version":"0.2.0","url":"ftp://x/p","sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","size":5}""")]
    public async Task BadManifestsGiveErrors(string body)
    {
        var handler = new FakeHandler().Serve(ManifestUrl, body);

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.False(string.IsNullOrEmpty(check.Error));
        Assert.False(check.IsNewer);
        Assert.Null(check.Manifest);
    }

    [Fact]
    public async Task ManifestOfAnotherPackageIsRejected()
    {
        var handler = new FakeHandler().Serve(ManifestUrl, Json(id: "other"));

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.NotNull(check.Error);
    }

    [Fact]
    public async Task HugeManifestIsRejected()
    {
        var handler = new FakeHandler().Serve(ManifestUrl, new string(' ', 2_000_000));

        UpdateCheck check = await Client(handler).CheckAsync(Sys());

        Assert.NotNull(check.Error);
    }

    [Fact]
    public async Task CancellationIsNotSwallowed()
    {
        var handler = new FakeHandler().Serve(ManifestUrl, Json());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).CheckAsync(Sys(), cts.Token));
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task MinSystemBlocksGameUpdate()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "0.1.0", makeCurrent: true);
        var handler = new FakeHandler().Serve(ManifestUrl, Json(id: "g", version: "1.1.0", minSystem: "0.2.0"));

        UpdateCheck check = await Client(handler, data.Dir).CheckAsync(Game());

        Assert.Equal("Нужно сначала обновить систему до 0.2.0", check.Error);
        Assert.True(check.IsNewer);
        Assert.NotNull(check.Manifest);
    }

    [Fact(SkipUnless = nameof(Env.CanSymlink), SkipType = typeof(Env), Skip = "symlinks are unavailable here")]
    public async Task MinSystemSatisfied()
    {
        using var data = new TempData();
        TempData.AddVersion(data.System, "0.3.0", makeCurrent: true);
        var handler = new FakeHandler().Serve(ManifestUrl, Json(id: "g", version: "1.1.0", minSystem: "0.2.0"));

        UpdateCheck check = await Client(handler, data.Dir).CheckAsync(Game());

        Assert.Null(check.Error);
        Assert.True(check.IsNewer);
    }

    [Fact]
    public async Task MinSystemWithoutInstalledSystemBlocks()
    {
        using var data = new TempData();
        var handler = new FakeHandler().Serve(ManifestUrl, Json(id: "g", version: "1.1.0", minSystem: "0.2.0"));

        UpdateCheck check = await Client(handler, data.Dir).CheckAsync(Game());

        Assert.NotNull(check.Error);
    }
}
