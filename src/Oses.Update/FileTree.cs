namespace Oses.Update;

internal static class FileTree
{
    /// <summary>Name of the directory a symlink points at (<c>versions/1.2.3</c> gives <c>1.2.3</c>), or null if it is not a symlink.</summary>
    public static string? LinkVersion(string linkPath)
    {
        try
        {
            string? target = new FileInfo(linkPath).LinkTarget;
            if (string.IsNullOrEmpty(target))
                return null;
            string name = Path.GetFileName(target.TrimEnd('/', '\\'));
            return name.Length > 0 ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget != null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Recursively deletes a tree without following symlinks; makes read-only directories writable first. Best effort.</summary>
    public static void DeleteTree(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget != null)
            {
                DeleteLink(path);
                return;
            }
            if (File.Exists(path))
            {
                File.Delete(path);
                return;
            }
            if (!Directory.Exists(path))
                return;

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string child in Directory.EnumerateFileSystemEntries(path))
                DeleteTree(child);
            Directory.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftovers are removed by the next Prune.
        }
    }

    private static void DeleteLink(string path)
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(path))
            Directory.Delete(path);
        else
            File.Delete(path);
    }

    public static bool IsValidVersionName(string? version)
    {
        if (string.IsNullOrEmpty(version) || version.Length > 100 || version.Contains("..", StringComparison.Ordinal))
            return false;
        if (!char.IsAsciiLetterOrDigit(version[0]))
            return false;
        foreach (char ch in version)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or '+'))
                return false;
        return true;
    }
}
