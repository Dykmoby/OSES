using System.Text;
using Oses.Sdk;

namespace Oses.Update;

/// <param name="IsFolder">Also true for a link to a folder.</param>
/// <param name="Size">0 for folders.</param>
public sealed record FileItem(string Path, string Name, bool IsFolder, bool IsLink, long Size, DateTimeOffset Modified);

/// <summary>
/// What to do with an item whose name is taken in the target folder. Replacing a folder by a folder merges them: what
/// only the old one has stays.
/// </summary>
public enum NameConflict { Skip, KeepBoth, Replace }

/// <param name="Left">How many more questions there can be after this one.</param>
public sealed record FileConflict(string Source, string Target, bool IsFolder, int Left);

/// <param name="Total">Bytes of everything to copy; 0 for a move, which copies nothing.</param>
public readonly record struct FileProgress(string Name, int Item, int Items, long Done, long Total);

public readonly record struct CardSpace(long Free, long Total);

public readonly record struct FileTotals(long Bytes, int Files, int Folders);

/// <summary>A file operation failed; <see cref="Exception.Message"/> is a Russian text for the user.</summary>
public class FileStoreException : Exception
{
    public FileStoreException(string message) : base(message) { }
    public FileStoreException(string message, Exception inner) : base(message, inner) { }
}

/// <param name="free">What a copy may take, without <see cref="FileStore.Reserve"/>.</param>
public sealed class NoSpaceException(long needed, long free) : FileStoreException("не хватает места на карте памяти")
{
    public long Needed { get; } = needed;
    public long Free { get; } = free;
}

/// <summary>
/// File operations of the shell. Everything under <c>/data</c> can be read and copied from, but only the user's own
/// folder <c>/data/files</c> can be changed: the games, the saves and the system are out of reach whatever the screen
/// asks for. A folder reached through a link counts as read-only too, so a link cannot lead a deletion outside.
/// A copy gets its name only when it is complete, so a power cut leaves no half-written files under real names.
/// </summary>
public sealed class FileStore
{
    /// <summary>A copy must leave this much free: the saves are on the same card.</summary>
    public const long Reserve = 512L * 1024 * 1024;
    public const int MaxNameBytes = 255;

    private const string StagingName = ".oses-tmp";
    private const int BufferSize = 1 << 20, FlushEvery = 16 << 20;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly object _gate = new();
    private readonly string _staging;
    private readonly Func<string, long> _free;

    public string DataDir { get; }
    /// <summary>The folder the user can change.</summary>
    public string Root { get; }

    /// <param name="free">Free bytes on the card of a folder, for tests.</param>
    public FileStore(string? dataDir = null, Func<string, long>? free = null)
    {
        DataDir = Path.GetFullPath(dataDir ?? OsesPaths.DataDir);
        Root = Path.Combine(DataDir, "files");
        _staging = Path.Combine(Root, StagingName);
        _free = free ?? (static dir => new DriveInfo(dir).AvailableFreeSpace);
    }

    public void EnsureRoot() => Guard("не удалось создать папку", () => Directory.CreateDirectory(Root));

    public CardSpace Space() => Guard("не удалось узнать свободное место", () => new CardSpace(_free(DataDir), new DriveInfo(DataDir).TotalSize));

    /// <summary>Whether things can be created, renamed and deleted in this folder.</summary>
    public bool CanWrite(string folder)
    {
        string path = Path.GetFullPath(folder);
        if (!IsInside(path, Root, orSame: true) || IsInside(path, _staging, orSame: true)) return false;
        for (string p = path; !p.Equals(Root, PathComparison); p = Path.GetDirectoryName(p)!)
            if (FileTree.IsLink(p)) return false;
        return true;
    }

    /// <summary>Folders first, then files, each by name.</summary>
    public IReadOnlyList<FileItem> List(string folder) => Guard("не удалось открыть папку", () =>
    {
        var result = new List<FileItem>();
        foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", AllEntries))
        {
            if (info.Name == StagingName) continue;
            bool link = info.LinkTarget != null;
            bool isFolder = link ? Directory.Exists(info.FullName) : info is DirectoryInfo;
            long size = isFolder || info is not FileInfo f || !f.Exists ? 0 : f.Length;
            result.Add(new FileItem(info.FullName, info.Name, isFolder, link, size, info.LastWriteTime));
        }
        result.Sort(static (a, b) => a.IsFolder != b.IsFolder
            ? b.IsFolder.CompareTo(a.IsFolder)
            : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    });

    /// <summary>Size and number of what is inside, links are not followed. A file counts as itself.</summary>
    public FileTotals Measure(IEnumerable<string> paths, CancellationToken cancel = default) => Guard("не удалось прочитать папку", () =>
    {
        long bytes = 0;
        int files = 0, folders = 0;
        foreach (string path in paths) Add(path, isTop: true);
        return new FileTotals(bytes, files, folders);

        void Add(string path, bool isTop)
        {
            cancel.ThrowIfCancellationRequested();
            if (FileTree.IsLink(path)) { files++; return; }
            if (!Directory.Exists(path)) { bytes += new FileInfo(path).Length; files++; return; }
            if (!isTop) folders++;
            foreach (string child in Directory.EnumerateFileSystemEntries(path, "*", AllEntries)) Add(child, isTop: false);
        }
    });

    /// <summary>A Russian text about what is wrong with a name, or null when it can be used.</summary>
    public static string? NameProblem(string name)
    {
        if (name.Trim().Length == 0) return "Имя не может быть пустым";
        if (name is "." or ".." or StagingName) return "Такое имя занято системой";
        if (name.Contains('/') || name.Any(char.IsControl) || (OperatingSystem.IsWindows() && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return "В имени есть недопустимый символ";
        return Encoding.UTF8.GetByteCount(name) > MaxNameBytes ? "Слишком длинное имя" : null;
    }

    public string CreateFolder(string parent, string name) => Guard("не удалось создать папку", () =>
    {
        string path = NewPath(parent, name);
        Directory.CreateDirectory(path);
        AtomicFile.FsyncDirectory(parent);
        return path;
    });

    public string Rename(string path, string name) => Guard("не удалось переименовать", () =>
    {
        string parent = ParentOf(path);
        if (Path.GetFileName(path) == name) return path;
        string target = NewPath(parent, name);
        AtomicFile.Rename(path, target);
        AtomicFile.FsyncDirectory(parent);
        return target;
    });

    /// <summary>Deletes for good. Each item disappears in one step and only then is its contents removed.</summary>
    public void Delete(IReadOnlyList<string> paths) => Guard("не удалось удалить", () =>
    {
        lock (_gate)
        {
            foreach (string path in paths) RequireWritable(ParentOf(path));
            ResetStaging();
            try
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    AtomicFile.Rename(paths[i], Path.Combine(_staging, $"{i}"));
                    AtomicFile.FsyncDirectory(ParentOf(paths[i]));
                }
            }
            finally { FileTree.DeleteTree(_staging); }
        }
    });

    /// <summary>
    /// Copies or moves items into a folder. Items already done stay done when it is cancelled or fails.
    /// </summary>
    /// <param name="onConflict">
    /// Asked about every taken name before anything changes, so it can cancel it all by throwing
    /// <see cref="OperationCanceledException"/>. A copy next to its original, or a folder and a file under one name, get
    /// a number without asking.
    /// </param>
    /// <returns>The new paths, without the skipped items.</returns>
    public IReadOnlyList<string> Transfer(IReadOnlyList<string> sources, string folder, bool move,
        Func<FileConflict, NameConflict> onConflict, Action<FileProgress>? progress = null, CancellationToken cancel = default) =>
        Guard(move ? "не удалось переместить" : "не удалось скопировать", () =>
    {
        lock (_gate)
        {
            RequireWritable(folder);
            foreach (string source in sources)
            {
                if (move) RequireWritable(ParentOf(source));
                if (!Taken(source)) throw new FileStoreException($"«{Path.GetFileName(source)}» уже нет на месте");
                if (!FileTree.IsLink(source) && IsInside(Path.GetFullPath(folder), Path.GetFullPath(source), orSame: true))
                    throw new FileStoreException($"нельзя поместить папку «{Path.GetFileName(source)}» в неё саму");
            }

            var plan = new List<(string Source, string Folder, NameConflict Conflict)>();
            var merged = new List<string>(); // source folders taken apart by a move, the inner ones first
            int left = sources.Sum(s => CountConflicts(s, folder));
            foreach (string source in sources) Plan(source, folder);

            void Plan(string source, string into)
            {
                cancel.ThrowIfCancellationRequested();
                bool sameFolder = SamePath(ParentOf(source), into);
                if (sameFolder && move) return;
                string target = Path.Combine(into, Path.GetFileName(source));
                if (!CanAsk(source, into)) { plan.Add((source, into, NameConflict.KeepBoth)); return; }

                bool isFolder = IsRealFolder(source);
                int inside = CountConflicts(source, into);
                NameConflict conflict = onConflict(new FileConflict(source, target, isFolder, left - 1));
                if (conflict != NameConflict.Replace || !isFolder)
                {
                    left -= inside;
                    if (conflict != NameConflict.Skip) plan.Add((source, into, conflict));
                    return;
                }
                if (IsInside(Path.GetFullPath(source), Path.GetFullPath(target), orSame: true))
                    throw new FileStoreException($"нельзя объединить с папкой «{Path.GetFileName(target)}»: в ней лежит то, что переносится");
                left--;
                foreach (string child in Directory.GetFileSystemEntries(source, "*", AllEntries).Order(StringComparer.CurrentCultureIgnoreCase))
                    Plan(child, target);
                if (move) merged.Add(source);
            }

            long total = 0, done = 0;
            if (!move)
            {
                total = Measure(plan.Select(p => p.Source), cancel).Bytes;
                long free = Math.Max(0, _free(DataDir) - Reserve);
                if (total > free) throw new NoSpaceException(total, free);
            }

            var result = new List<string>();
            ResetStaging();
            try
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    (string source, string into, NameConflict conflict) = plan[i];
                    string name = Path.GetFileName(source);
                    int item = i + 1;
                    void Report() => progress?.Invoke(new FileProgress(name, item, plan.Count, done, total));
                    Report();

                    string ready = source;
                    if (!move)
                    {
                        ready = Path.Combine(_staging, $"{i}");
                        CopyTree(source, ready, n => { done += n; Report(); }, cancel);
                        AtomicFile.SyncFileSystem(_staging);
                    }
                    result.Add(Place(ready, Path.Combine(into, name), conflict));
                    AtomicFile.FsyncDirectory(into);
                    if (move) AtomicFile.FsyncDirectory(ParentOf(source));
                }
                // What was skipped stays where it is, and so does its folder.
                foreach (string source in merged)
                    if (!Directory.EnumerateFileSystemEntries(source, "*", AllEntries).Any()) Directory.Delete(source);
            }
            finally { FileTree.DeleteTree(_staging); }
            return (IReadOnlyList<string>)result;
        }
    });

    private static bool IsRealFolder(string path) => Directory.Exists(path) && !FileTree.IsLink(path);

    /// <summary>The name is taken by something of the same kind, so one could replace the other.</summary>
    private static bool CanAsk(string source, string into)
    {
        string target = Path.Combine(into, Path.GetFileName(source));
        return !SamePath(ParentOf(source), into) && Taken(target) && IsRealFolder(source) == IsRealFolder(target);
    }

    private static int CountConflicts(string source, string into)
    {
        if (!CanAsk(source, into)) return 0;
        if (!IsRealFolder(source)) return 1;
        string target = Path.Combine(into, Path.GetFileName(source));
        return 1 + Directory.EnumerateFileSystemEntries(source, "*", AllEntries).Sum(child => CountConflicts(child, target));
    }

    /// <summary>Gives a complete item its final name and returns it.</summary>
    private static string Place(string ready, string target, NameConflict conflict)
    {
        if (conflict == NameConflict.Replace && Taken(target))
        {
            // Swapped in one step: at any moment the name holds either the old item or the new one.
            AtomicFile.ExchangeDirectories(ready, target);
            FileTree.DeleteTree(ready);
            return target;
        }
        target = FreeName(target);
        AtomicFile.Rename(ready, target);
        return target;
    }

    /// <summary>The path itself, or «name (2).ext», «name (3).ext»… when it is taken.</summary>
    private static string FreeName(string path)
    {
        if (!Taken(path)) return path;
        string folder = Path.GetDirectoryName(path)!, name = Path.GetFileName(path);
        string extension = Directory.Exists(path) ? "" : Path.GetExtension(name);
        if (extension.Length == name.Length) extension = ""; // «.profile» is all name
        string stem = name[..^extension.Length];
        for (int i = 2; ; i++)
        {
            string suffix = $" ({i}){extension}", cut = stem;
            while (cut.Length > 0 && Encoding.UTF8.GetByteCount(cut) + Encoding.UTF8.GetByteCount(suffix) > MaxNameBytes)
                cut = cut[..^(cut.Length > 1 && char.IsLowSurrogate(cut[^1]) ? 2 : 1)];
            string candidate = Path.Combine(folder, cut + suffix);
            if (!Taken(candidate)) return candidate;
        }
    }

    private static void CopyTree(string source, string target, Action<int> copied, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (new FileInfo(source).LinkTarget is { } link)
        {
            if (Directory.Exists(source)) Directory.CreateSymbolicLink(target, link);
            else File.CreateSymbolicLink(target, link);
            return;
        }
        if (!Directory.Exists(source)) { CopyFile(source, target, copied, cancel); return; }

        Directory.CreateDirectory(target);
        foreach (string child in Directory.EnumerateFileSystemEntries(source, "*", AllEntries))
            CopyTree(child, Path.Combine(target, Path.GetFileName(child)), copied, cancel);
        Directory.SetLastWriteTimeUtc(target, Directory.GetLastWriteTimeUtc(source));
    }

    private static void CopyFile(string source, string target, Action<int> copied, CancellationToken cancel)
    {
        using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 0, FileOptions.SequentialScan))
        using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0))
        {
            var buffer = new byte[(int)Math.Clamp(from.Length, 1, BufferSize)];
            int unflushed = 0;
            for (int n; (n = from.Read(buffer)) > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                to.Write(buffer, 0, n);
                // A slow card: written out as it goes, or the progress would reach the end and hang there.
                if ((unflushed += n) >= FlushEvery) { to.Flush(flushToDisk: true); unflushed = 0; }
                copied(n);
            }
        }
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, File.GetUnixFileMode(source) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Removes what an operation cut off by a power loss has left.</summary>
    private void ResetStaging()
    {
        FileTree.DeleteTree(_staging);
        Directory.CreateDirectory(_staging);
    }

    private string NewPath(string parent, string name)
    {
        RequireWritable(parent);
        if (NameProblem(name) is { } problem) throw new FileStoreException(problem);
        string path = Path.Combine(parent, name);
        return Taken(path) ? throw new FileStoreException($"«{name}» здесь уже есть") : path;
    }

    private void RequireWritable(string folder)
    {
        if (!CanWrite(folder)) throw new FileStoreException("эту папку можно только смотреть");
    }

    private static string ParentOf(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new FileStoreException("эту папку можно только смотреть");

    /// <summary>There is something under this name, be it a broken link.</summary>
    private static bool Taken(string path) => File.Exists(path) || Directory.Exists(path) || FileTree.IsLink(path);

    private static bool SamePath(string a, string b) => Path.GetFullPath(a).Equals(Path.GetFullPath(b), PathComparison);

    private static bool IsInside(string path, string folder, bool orSame) =>
        path.Equals(folder, PathComparison) ? orSame : path.StartsWith(folder + Path.DirectorySeparatorChar, PathComparison);

    private static void Guard(string what, Action action) => Guard(what, () => { action(); return true; });

    private static T Guard<T>(string what, Func<T> action)
    {
        const int ENOSPC = 28, ErrorDiskFull = unchecked((int)0x80070070);
        try { return action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileStoreException(ex.HResult is ENOSPC or ErrorDiskFull ? "не хватает места на карте памяти" : what, ex);
        }
    }
}
