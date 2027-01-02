using System.Text;

namespace Oses.Sdk;

/// <summary>
/// Crash-safe writes for <c>/data</c>: temporary file in the same directory, fsync, rename, fsync of the directory
/// (the directory fsync is done only on Linux). The console can lose power at any moment.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string text) =>
        WriteAllBytes(path, Utf8NoBom.GetBytes(text));

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);

        string temp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            Native.Rename(temp, full);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        Native.FsyncDirectory(dir);
    }

    /// <summary>Atomic rename (rename(2) on Linux): replaces the destination file, symlink or empty directory.</summary>
    public static void Rename(string from, string to) => Native.Rename(from, to);

    /// <summary>
    /// Swaps two directories (or files) on the same file system in one step (renameat2 with RENAME_EXCHANGE on Linux), then
    /// fsyncs their parents.
    /// </summary>
    public static void ExchangeDirectories(string a, string b)
    {
        Native.Exchange(a, b);
        Native.FsyncDirectory(Path.GetDirectoryName(Path.GetFullPath(a))!);
        Native.FsyncDirectory(Path.GetDirectoryName(Path.GetFullPath(b))!);
    }

    /// <summary>fsync of a directory so that renames/creations in it survive a power loss. No-op on Windows.</summary>
    public static void FsyncDirectory(string path) => Native.FsyncDirectory(path);

    /// <summary>
    /// syncfs of the file system a directory is on: cheaper than an fsync per file after writing a whole tree.
    /// No-op outside Linux.
    /// </summary>
    public static void SyncFileSystem(string directory) => Native.SyncFileSystem(directory);

    /// <summary>
    /// Atomically points the symlink <paramref name="linkPath"/> at <paramref name="target"/>
    /// (like <c>ln -sfn tmp &amp;&amp; mv -T</c>), then fsyncs the directory.
    /// </summary>
    public static void ReplaceSymlink(string linkPath, string target)
    {
        string full = Path.GetFullPath(linkPath);
        string dir = Path.GetDirectoryName(full)!;
        string temp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.lnk");
        try
        {
            // Windows decides file or directory link by looking at the target relative to the cwd; ours are directories.
            if (OperatingSystem.IsWindows())
                Directory.CreateSymbolicLink(temp, target.Replace('/', '\\'));
            else
                File.CreateSymbolicLink(temp, target);
            Native.Rename(temp, full);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        Native.FsyncDirectory(dir);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
