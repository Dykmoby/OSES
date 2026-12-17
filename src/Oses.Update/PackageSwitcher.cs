using Oses.Sdk;

namespace Oses.Update;

/// <summary>
/// Switches <c>current</c>/<c>previous</c>/<c>pending</c> of a package (<c>/data/system</c> or <c>/data/games/&lt;id&gt;</c>).
/// Layout: <c>versions/&lt;v&gt;/</c>, <c>current -&gt; versions/&lt;v&gt;</c>, <c>previous -&gt; versions/&lt;v&gt;</c>, <c>pending</c> marker file.
/// </summary>
public static class PackageSwitcher
{
    public const string VersionsDirName = "versions";
    public const string CurrentName = "current";
    public const string PreviousName = "previous";
    public const string PendingName = "pending";
    public const string GameManifestName = "game.json";

    /// <summary>
    /// Makes <paramref name="version"/> current: <c>previous</c> becomes the old current, <c>current</c> the new version
    /// (atomic symlink replacement), <c>pending</c> is created. For games <c>versions/&lt;v&gt;/game.json</c> is copied to
    /// <c>game.json</c> atomically. Activating the already current version only (re)creates <c>pending</c>.
    /// </summary>
    public static void Activate(string packageRoot, string version)
    {
        if (!FileTree.IsValidVersionName(version))
            throw new ArgumentException($"Invalid version name '{version}'.", nameof(version));

        string root = Path.GetFullPath(packageRoot);
        string versionDir = Path.Combine(root, VersionsDirName, version);
        if (!Directory.Exists(versionDir))
            throw new DirectoryNotFoundException($"Version directory not found: {versionDir}");

        string currentLink = Path.Combine(root, CurrentName);
        string? old = FileTree.LinkVersion(currentLink);

        if (old != null && old != version && FileTree.IsValidVersionName(old))
            AtomicFile.ReplaceSymlink(Path.Combine(root, PreviousName), $"{VersionsDirName}/{old}");

        if (old != version)
            AtomicFile.ReplaceSymlink(currentLink, $"{VersionsDirName}/{version}");

        string gameJson = Path.Combine(versionDir, GameManifestName);
        if (File.Exists(gameJson))
            AtomicFile.WriteAllBytes(Path.Combine(root, GameManifestName), File.ReadAllBytes(gameJson));

        AtomicFile.WriteAllText(Path.Combine(root, PendingName), version + "\n");
        AtomicFile.FsyncDirectory(root);
    }

    /// <summary>
    /// Deletes every version except the one <c>current</c> and the one <c>previous</c> point at,
    /// and leftovers of interrupted installs (<c>*.partial</c>, <c>.download*</c>). Does nothing if <c>current</c> is not a symlink.
    /// </summary>
    public static void Prune(string packageRoot)
    {
        string root = Path.GetFullPath(packageRoot);
        string versionsDir = Path.Combine(root, VersionsDirName);
        if (!Directory.Exists(versionsDir))
            return;

        string? current = FileTree.LinkVersion(Path.Combine(root, CurrentName));
        if (current == null)
            return;
        string? previous = FileTree.LinkVersion(Path.Combine(root, PreviousName));

        foreach (string entry in Directory.EnumerateFileSystemEntries(versionsDir))
        {
            string name = Path.GetFileName(entry);
            if (name == current || name == previous)
                continue;
            FileTree.DeleteTree(entry);
        }
        AtomicFile.FsyncDirectory(versionsDir);
    }
}
