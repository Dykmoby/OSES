using System.Text.Json;
using System.Text.RegularExpressions;
using Oses.Sdk;

namespace Oses.Update;

/// <summary>Reads what is installed under <c>/data</c>: the system package and the games.</summary>
public static partial class PackageCatalog
{
    public const string SystemId = "oses-system";

    /// <summary>
    /// Where the system looks for updates unless <c>config/system.json</c> names another <c>updateUrl</c> (a mirror).
    /// </summary>
    public const string DefaultSystemUpdateUrl = "https://github.com/Dykmoby/OSES/releases/latest/download/manifest.json";

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex IdPattern();

    /// <summary>
    /// <c>/data/system</c>: version from <c>current/version</c> (else from the <c>current</c> link name),
    /// <c>UpdateUrl</c> from <c>config/system.json</c>, else <see cref="DefaultSystemUpdateUrl"/>.
    /// Null when there is no system directory at all.
    /// </summary>
    public static InstalledPackage? LoadSystem(string? dataDir = null)
    {
        dataDir ??= OsesPaths.DataDir;
        string root = Path.Combine(dataDir, "system");
        if (!Directory.Exists(root))
            return null;

        string? version = null;
        string versionFile = Path.Combine(root, PackageSwitcher.CurrentName, "version");
        try
        {
            if (File.Exists(versionFile))
                version = File.ReadAllText(versionFile).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (string.IsNullOrEmpty(version))
            version = FileTree.LinkVersion(Path.Combine(root, PackageSwitcher.CurrentName));

        return new InstalledPackage(
            SystemId, "OSES", root,
            version,
            FileTree.LinkVersion(Path.Combine(root, PackageSwitcher.PreviousName)),
            File.Exists(Path.Combine(root, PackageSwitcher.PendingName)),
            ReadSystemUpdateUrl(dataDir),
            IsSystem: true, IconPath: null, Game: null);
    }

    public static IReadOnlyList<InstalledPackage> LoadGames(string? dataDir = null) => LoadGames(dataDir, null);

    /// <summary>
    /// <c>/data/games/*/game.json</c> sorted by name. Broken entries (unreadable JSON, missing fields, id not matching
    /// the directory name) are skipped and reported through <paramref name="log"/>.
    /// </summary>
    public static IReadOnlyList<InstalledPackage> LoadGames(string? dataDir, Action<string>? log)
    {
        dataDir ??= OsesPaths.DataDir;
        string gamesDir = Path.Combine(dataDir, "games");
        var result = new List<InstalledPackage>();
        if (!Directory.Exists(gamesDir))
            return result;

        IEnumerable<string> dirs;
        try { dirs = Directory.GetDirectories(gamesDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Cannot list {gamesDir}: {ex.Message}");
            return result;
        }

        foreach (string dir in dirs)
        {
            string dirName = Path.GetFileName(dir);
            string manifestPath = Path.Combine(dir, PackageSwitcher.GameManifestName);
            try
            {
                if (!File.Exists(manifestPath))
                {
                    log?.Invoke($"{dirName}: no {PackageSwitcher.GameManifestName}, skipped");
                    continue;
                }

                GameManifest? game = JsonSerializer.Deserialize(File.ReadAllText(manifestPath), UpdateJsonContext.Default.GameManifest);
                string? problem = Validate(game, dirName);
                if (problem != null)
                {
                    log?.Invoke($"{dirName}: {problem}, skipped");
                    continue;
                }
                game = game! with { Name = string.IsNullOrWhiteSpace(game.Name) ? game.Id : game.Name };

                string currentLink = Path.Combine(dir, PackageSwitcher.CurrentName);
                string? iconPath = null;
                if (!string.IsNullOrWhiteSpace(game.Icon) && IsSafeRelative(game.Icon))
                {
                    string candidate = Path.Combine(currentLink, game.Icon);
                    if (File.Exists(candidate))
                        iconPath = candidate;
                }

                result.Add(new InstalledPackage(
                    game.Id, game.Name, dir,
                    FileTree.LinkVersion(currentLink) ?? game.Version,
                    FileTree.LinkVersion(Path.Combine(dir, PackageSwitcher.PreviousName)),
                    File.Exists(Path.Combine(dir, PackageSwitcher.PendingName)),
                    string.IsNullOrWhiteSpace(game.UpdateUrl) ? null : game.UpdateUrl,
                    IsSystem: false, IconPath: iconPath, Game: game));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"{dirName}: {ex.Message}, skipped");
            }
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    private static string? Validate(GameManifest? game, string dirName)
    {
        if (game == null) return "empty game.json";
        if (string.IsNullOrEmpty(game.Id) || !IdPattern().IsMatch(game.Id)) return $"bad id '{game.Id}'";
        if (game.Id != dirName) return $"id '{game.Id}' does not match directory name";
        if (string.IsNullOrWhiteSpace(game.Version)) return "no version";
        if (string.IsNullOrWhiteSpace(game.Exec) || !IsSafeRelative(game.Exec)) return "bad exec";
        return null;
    }

    internal static bool IsSafeRelative(string path) =>
        !Path.IsPathRooted(path) && !path.StartsWith('/') && !path.StartsWith('\\') &&
        !path.Split('/', '\\').Contains("..");

    /// <summary>
    /// <c>updateUrl</c> from <c>config/system.json</c>. No file, no key, an empty or unreadable value, or the old
    /// placeholder with <c>&lt;owner&gt;</c> from the spec all mean the built-in default.
    /// </summary>
    private static string ReadSystemUpdateUrl(string dataDir)
    {
        try
        {
            string path = Path.Combine(dataDir, "config", "system.json");
            if (!File.Exists(path))
                return DefaultSystemUpdateUrl;
            string? url = JsonSerializer.Deserialize(File.ReadAllText(path), UpdateJsonContext.Default.SystemConfigDto)?.UpdateUrl;
            if (string.IsNullOrWhiteSpace(url) || url.Contains("<owner>", StringComparison.Ordinal))
                return DefaultSystemUpdateUrl;
            return url;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return DefaultSystemUpdateUrl;
        }
    }
}
