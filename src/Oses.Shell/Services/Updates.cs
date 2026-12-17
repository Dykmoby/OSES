using System.Net;
using Oses.Update;

namespace Oses.Shell.Services;

/// <summary>Check and install, real (<see cref="UpdateClient"/>) or simulated for the PC.</summary>
internal interface IUpdateBackend
{
    Task<UpdateCheck> CheckAsync(InstalledPackage package, CancellationToken ct);
    Task InstallAsync(UpdateCheck check, IProgress<UpdateProgress> progress, CancellationToken ct);
}

internal sealed class RealUpdateBackend : IUpdateBackend
{
    private UpdateClient? _client;

    // Created on first use: no HttpClient/sockets work during the shell's startup.
    private UpdateClient Client => _client ??= new UpdateClient(CreateHttp());

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true, // GitHub "releases/latest/download" redirects to the CDN
            MaxAutomaticRedirections = 10,
        };
        return new HttpClient(handler)
        {
            // Whole download of a system package over slow Wi-Fi; checks get their own 20 s token.
            Timeout = TimeSpan.FromMinutes(30),
            DefaultRequestHeaders = { { "User-Agent", "OSES-Shell" } },
        };
    }

    public async Task<UpdateCheck> CheckAsync(InstalledPackage package, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        return await Client.CheckAsync(package, cts.Token);
    }

    public Task InstallAsync(UpdateCheck check, IProgress<UpdateProgress> progress, CancellationToken ct) =>
        Client.InstallAsync(check, progress, ct);
}

/// <summary>
/// Simulated updates for the PC: the system and every game with an updateUrl get a newer version;
/// a game whose updateUrl contains "broken" reports an error. Install takes ~5 s and changes nothing on disk.
/// </summary>
internal sealed class FakeUpdateBackend : IUpdateBackend
{
    public async Task<UpdateCheck> CheckAsync(InstalledPackage package, CancellationToken ct)
    {
        await Task.Delay(package.IsSystem ? 700 : 1100, ct);
        if (package.UpdateUrl!.Contains("broken", StringComparison.Ordinal))
            return new UpdateCheck(package, null, false, "сервер обновлений не отвечает");
        string next = Bump(package.CurrentVersion ?? "0.0.0");
        var manifest = new UpdateManifest(package.Id, next, "fake.tar.gz", new string('0', 64),
            package.IsSystem ? 23_400_000 : 61_000_000, null, "Исправления и ускорение запуска.");
        return new UpdateCheck(package, manifest, true, null);
    }

    public async Task InstallAsync(UpdateCheck check, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        long total = check.Manifest!.Size;
        for (int i = 0; i <= 40; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(new UpdateProgress(UpdateStage.Downloading, total * i / 40, total));
            await Task.Delay(80, ct);
        }
        foreach (UpdateStage stage in new[] { UpdateStage.Verifying, UpdateStage.Extracting, UpdateStage.Switching })
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(new UpdateProgress(stage, 0, 0));
            await Task.Delay(500, ct);
        }
        progress.Report(new UpdateProgress(UpdateStage.Done, total, total));
    }

    private static string Bump(string v)
    {
        string core = v.Split('-', '+')[0];
        string[] parts = core.Split('.');
        if (parts.Length == 3 && int.TryParse(parts[1], out int minor))
            return $"{parts[0]}.{minor + 1}.0";
        return core + ".1";
    }
}

/// <summary>
/// Shared update state: last check per package (for the badges on the main screen) and the once-per-boot
/// background check.
/// </summary>
internal sealed class UpdateState
{
    public readonly IUpdateBackend Backend;
    private readonly Dictionary<string, UpdateCheck> _checks = new();
    private readonly Dictionary<string, string> _cachedAvailable = new(); // from update-check.json
    public int Revision { get; private set; }

    public UpdateState(IUpdateBackend backend)
    {
        Backend = backend;
        if (RunFiles.ReadUpdateCache() is { } cache)
            foreach (UpdateCacheEntry e in cache.Entries)
                _cachedAvailable[e.Id + "|" + e.Installed] = e.Available;
        CacheAge = RunFiles.ReadUpdateCache() is { } c ? DateTimeOffset.Now - c.CheckedAt : null;
    }

    public TimeSpan? CacheAge { get; }

    public UpdateCheck? Get(string id) => _checks.GetValueOrDefault(id);

    /// <summary>Newer version available for an installed package (from this session or the per-boot cache).</summary>
    public string? AvailableVersion(InstalledPackage p)
    {
        if (_checks.TryGetValue(p.Id, out UpdateCheck? c))
            return c.IsNewer && c.Error == null && c.Manifest != null && c.Package.CurrentVersion == p.CurrentVersion ? c.Manifest.Version : null;
        return _cachedAvailable.GetValueOrDefault(p.Id + "|" + p.CurrentVersion);
    }

    public void Set(UpdateCheck check)
    {
        _checks[check.Package.Id] = check;
        Revision++;
    }

    public void Forget(string id)
    {
        _checks.Remove(id);
        foreach (string k in _cachedAvailable.Keys.Where(k => k.StartsWith(id + "|", StringComparison.Ordinal)).ToList())
            _cachedAvailable.Remove(k);
        Revision++;
    }

    public void SaveCache()
    {
        var entries = _checks.Values
            .Where(c => c.IsNewer && c.Error == null && c.Manifest != null)
            .Select(c => new UpdateCacheEntry(c.Package.Id, c.Package.CurrentVersion, c.Manifest!.Version))
            .ToList();
        RunFiles.WriteUpdateCache(new UpdateCache(DateTimeOffset.Now, entries));
    }
}
