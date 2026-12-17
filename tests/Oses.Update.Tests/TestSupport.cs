using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Oses.Update.Tests;

/// <summary>Temporary <c>/data</c> with helpers to lay out packages.</summary>
internal sealed class TempData : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "oses-upd-" + Guid.NewGuid().ToString("N"));

    public TempData() => Directory.CreateDirectory(Dir);

    public string System => Path.Combine(Dir, "system");
    public string Game(string id) => Path.Combine(Dir, "games", id);

    /// <summary>Creates root/versions/&lt;v&gt;/ with a <c>version</c> file; optionally makes it current.</summary>
    public static string AddVersion(string root, string version, bool makeCurrent = false, bool asPrevious = false)
    {
        string dir = Path.Combine(root, "versions", version);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "version"), version);
        if (makeCurrent) Link(Path.Combine(root, "current"), $"versions/{version}");
        if (asPrevious) Link(Path.Combine(root, "previous"), $"versions/{version}");
        return dir;
    }

    public static void Link(string path, string target)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(path, target.Replace('/', '\\'));
        else File.CreateSymbolicLink(path, target);
    }

    public void WriteConfig(string json)
    {
        Directory.CreateDirectory(Path.Combine(Dir, "config"));
        File.WriteAllText(Path.Combine(Dir, "config", "system.json"), json);
    }

    public void Dispose() => Cleanup.DeleteTree(Dir);
}

internal static class Cleanup
{
    public static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return;
        if (!OperatingSystem.IsWindows())
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string d in Directory.EnumerateDirectories(dir, "*", options))
            {
                try { File.SetUnixFileMode(d, (UnixFileMode)0x1FF); } catch (IOException) { }
            }
        }
        try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public static class Env
{
    private static readonly Lazy<bool> Symlinks = new(() =>
    {
        string dir = Path.Combine(Path.GetTempPath(), "oses-sl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.CreateSymbolicLink(Path.Combine(dir, "l"), "x");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
        finally { Directory.Delete(dir, true); }
    });

    public static bool CanSymlink => Symlinks.Value;
    public static bool IsUnix => !OperatingSystem.IsWindows();
}

/// <summary>Builds tar.gz archives for the tests.</summary>
internal sealed class ArchiveBuilder
{
    private readonly List<Action<TarWriter>> _entries = [];

    private static readonly UnixFileMode Mode644 = (UnixFileMode)0x1A4;
    private static readonly UnixFileMode Mode755 = (UnixFileMode)0x1ED;

    public ArchiveBuilder Dir(string name, UnixFileMode? mode = null)
    {
        _entries.Add(w => w.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name) { Mode = mode ?? Mode755 }));
        return this;
    }

    public ArchiveBuilder File(string name, string content, UnixFileMode? mode = null) => File(name, Encoding.UTF8.GetBytes(content), mode);

    public ArchiveBuilder File(string name, byte[] content, UnixFileMode? mode = null)
    {
        _entries.Add(w => w.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            Mode = mode ?? Mode644,
            DataStream = new MemoryStream(content),
        }));
        return this;
    }

    public ArchiveBuilder Symlink(string name, string target)
    {
        _entries.Add(w => w.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target, Mode = Mode755 }));
        return this;
    }

    public ArchiveBuilder HardLink(string name, string target)
    {
        _entries.Add(w => w.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, name) { LinkName = target, Mode = Mode644 }));
        return this;
    }

    public byte[] Build()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: false))
            foreach (var e in _entries) e(tar);
        return ms.ToArray();
    }

    /// <summary>A typical system package: top dir with version, bin/tool (755), lib symlink.</summary>
    public static ArchiveBuilder System(string version) => new ArchiveBuilder()
        .Dir($"oses-system-{version}/")
        .File($"oses-system-{version}/version", version + "\n")
        .Dir($"oses-system-{version}/bin")
        .File($"oses-system-{version}/bin/tool", "#!/bin/sh\n", Mode755)
        .File($"oses-system-{version}/share/readme.txt", "привет");

    public static ArchiveBuilder Game(string id, string version, string exec = "run.sh") => new ArchiveBuilder()
        .Dir($"{id}-{version}/")
        .File($"{id}-{version}/game.json", $$"""{"id":"{{id}}","name":"Новая {{id}}","version":"{{version}}","exec":"{{exec}}","icon":null,"updateUrl":"https://example.com/{{id}}/manifest.json"}""")
        .File($"{id}-{version}/{exec}", "#!/bin/sh\n", Mode755);
}

internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new();
    public List<string> Requests { get; } = [];

    public FakeHandler Serve(string url, byte[] body, string contentType = "application/octet-stream")
    {
        _routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) { Headers = { { "Content-Type", contentType } } } };
        return this;
    }

    public FakeHandler Serve(string url, string body) => Serve(url, Encoding.UTF8.GetBytes(body), "application/json");

    public FakeHandler Route(string url, Func<HttpResponseMessage> response)
    {
        _routes[url] = response;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.AbsoluteUri;
        lock (Requests) Requests.Add(url);
        if (_routes.TryGetValue(url, out var make))
            return Task.FromResult(make());
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal static class Hashing
{
    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string ManifestJson(string id, string version, string url, byte[] archive, string? sha = null, long? size = null, string? minSystem = null) =>
        $$"""{"id":"{{id}}","version":"{{version}}","url":"{{url}}","sha256":"{{sha ?? Sha256(archive)}}","size":{{size ?? archive.Length}},"minSystem":{{(minSystem == null ? "null" : $"\"{minSystem}\"")}},"notes":"Заметки"}""";
}
