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

/// <param name="Total">Bytes of everything to copy; 0 for a move within one disk, which copies nothing.</param>
public readonly record struct FileProgress(string Name, int Item, int Items, long Done, long Total);

public readonly record struct DiskSpace(long Free, long Total);

/// <param name="Paths">The new paths, without the skipped items.</param>
/// <param name="LinksLeft">Links that were not copied: the disk cannot hold them.</param>
public sealed record TransferResult(IReadOnlyList<string> Paths, int LinksLeft);

/// <summary>A USB stick, mounted read-only between the operations.</summary>
/// <param name="Root">Its folder; the whole of it can be changed.</param>
/// <param name="FileSystem">vfat, exfat or ntfs.</param>
/// <param name="SetWritable">Opens it for writing and closes again; false when it did not work.</param>
public sealed record FileDrive(string Root, string FileSystem, Func<bool, bool> SetWritable)
{
    /// <summary>FAT32 has no larger files.</summary>
    public long MaxFileSize => FileSystem == "vfat" ? uint.MaxValue : long.MaxValue;
}

public readonly record struct FileTotals(long Bytes, int Files, int Folders);

/// <summary>A file operation failed; <see cref="Exception.Message"/> is a Russian text for the user.</summary>
public class FileStoreException : Exception
{
    public FileStoreException(string message) : base(message) { }
    public FileStoreException(string message, Exception inner) : base(message, inner) { }
    public bool IsNoSpace { get; protected init; }

    internal static FileStoreException NoSpace(Exception inner) => new("не хватает места", inner) { IsNoSpace = true };
}

/// <param name="free">What a copy may take, on the card without <see cref="FileStore.Reserve"/>.</param>
public sealed class NoSpaceException : FileStoreException
{
    public NoSpaceException(long needed, long free, bool onCard) : base("не хватает места") =>
        (Needed, Free, OnCard, IsNoSpace) = (needed, free, onCard, true);

    public long Needed { get; }
    public long Free { get; }
    public bool OnCard { get; }
}

/// <summary>
/// File operations of the shell. Everything under <c>/data</c> can be read and copied from, but only the user's own
/// folder <c>/data/files</c> and the USB sticks (<see cref="Drives"/>) can be changed: the games, the saves and the
/// system are out of reach whatever the screen asks for. A folder reached through a link counts as read-only too, so a
/// link cannot lead a deletion outside. A copy gets its name only when it is complete, so a power cut or a stick
/// pulled out leaves no half-written files under real names; a move to another disk deletes the original after that.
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
    private readonly Func<string, long> _free;
    private readonly Disk _card;
    private volatile IReadOnlyList<Disk> _disks;

    /// <summary>A place that can be changed, with the folder for unfinished work: a rename does not cross disks.</summary>
    private sealed record Disk(string Root, FileDrive? Drive)
    {
        public readonly string Staging = Path.Combine(Root, StagingName);
        public bool Equals(Disk? other) => other?.Root == Root;
        public override int GetHashCode() => Root.GetHashCode();
    }

    public string DataDir { get; }
    /// <summary>The user's folder on the card.</summary>
    public string Root { get; }

    /// <summary>The sticks that are in now. An operation that runs goes on with those it started with.</summary>
    public IReadOnlyList<FileDrive> Drives
    {
        get => [.. _disks.Skip(1).Select(d => d.Drive!)];
        set => _disks = [_card, .. value.Select(d => new Disk(Path.GetFullPath(d.Root), d))];
    }

    /// <param name="free">Free bytes on the disk of a folder, for tests.</param>
    public FileStore(string? dataDir = null, Func<string, long>? free = null)
    {
        DataDir = Path.GetFullPath(dataDir ?? OsesPaths.DataDir);
        Root = Path.Combine(DataDir, "files");
        _card = new Disk(Root, null);
        _disks = [_card];
        _free = free ?? (static dir => new DriveInfo(dir).AvailableFreeSpace);
    }

    public void EnsureRoot() => Guard("не удалось создать папку", () => Directory.CreateDirectory(Root));

    /// <summary>Of the disk this folder is on.</summary>
    public DiskSpace Space(string folder) =>
        Guard("не удалось узнать свободное место", () => new DiskSpace(_free(folder), new DriveInfo(folder).TotalSize));

    /// <summary>Whether things can be created, renamed and deleted in this folder.</summary>
    public bool CanWrite(string folder) => DiskOf(folder) != null;

    private Disk? DiskOf(string folder)
    {
        string path = Path.GetFullPath(folder);
        if (_disks.FirstOrDefault(d => IsInside(path, d.Root, orSame: true)) is not { } disk) return null;
        if (IsInside(path, disk.Staging, orSame: true)) return null;
        for (string p = path; !p.Equals(disk.Root, PathComparison); p = Path.GetDirectoryName(p)!)
            if (FileTree.IsLink(p)) return null;
        return disk;
    }

    /// <summary>A stick is writable until the result is disposed.</summary>
    private static Unlocked Unlock(params ReadOnlySpan<Disk> disks)
    {
        var open = new Unlocked();
        foreach (Disk disk in disks)
        {
            if (disk.Drive is not { } drive || open.Contains(drive)) continue;
            if (drive.SetWritable(true)) { open.Add(drive); continue; }
            open.Dispose();
            throw new FileStoreException("на флешку не удаётся записать: она защищена от записи, или её нужно проверить на компьютере");
        }
        return open;
    }

    private sealed class Unlocked : List<FileDrive>, IDisposable
    {
        public void Dispose() => ForEach(static d => d.SetWritable(false));
    }

    /// <summary>Removes from the sticks what an operation cut off in the middle has left there.</summary>
    public void CleanDrives()
    {
        lock (_gate)
            foreach (Disk disk in _disks)
            {
                if (disk.Drive == null || !Directory.Exists(disk.Staging)) continue;
                try
                {
                    using Unlocked _ = Unlock(disk);
                    FileTree.DeleteTree(disk.Staging);
                }
                catch (FileStoreException) { } // write-protected: then it stays
            }
    }

    /// <summary>Folders first, then files, each by name.</summary>
    public IReadOnlyList<FileItem> List(string folder) => Guard("не удалось открыть папку", () =>
    {
        var result = new List<FileItem>();
        bool driveRoot = Drives.Any(d => Path.GetFullPath(d.Root).Equals(Path.GetFullPath(folder), PathComparison));
        foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", AllEntries))
        {
            if (info.Name == StagingName || (driveRoot && info.Name is "System Volume Information" or "$RECYCLE.BIN")) continue;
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

    /// <summary>The same for a name on a certain disk: Windows, and with it every stick, allows fewer of them.</summary>
    private static string? NameProblem(string name, Disk disk)
    {
        if (NameProblem(name) is { } problem) return problem;
        if (disk.Drive == null) return null;
        if (name.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0) return "На флешке в именах нельзя использовать \\ : * ? \" < > |";
        return name[^1] is '.' or ' ' ? "На флешке имя не может кончаться точкой или пробелом" : null;
    }

    public string CreateFolder(string parent, string name) => Guard("не удалось создать папку", () =>
    {
        string path = NewPath(parent, name, out Disk disk);
        using Unlocked _ = Unlock(disk);
        Directory.CreateDirectory(path);
        AtomicFile.FsyncDirectory(parent);
        return path;
    });

    /// <summary>A new file that never has only a part of its contents.</summary>
    /// <param name="anyName">When the name is taken, the file gets it with a number.</param>
    public string CreateFile(string parent, string name, ReadOnlyMemory<byte> contents = default, bool anyName = false) => Guard("не удалось создать файл", () =>
    {
        string path = NewPath(parent, name, out Disk disk, mayBeTaken: anyName);
        if (anyName) path = FreeName(path);
        Write(path, contents, disk);
        return path;
    });

    /// <summary>
    /// Puts new contents into a file: until the last step the old ones stay under its name. Unlike a copy it may use the
    /// <see cref="Reserve"/>: it is for small files that a person has typed, which must not be lost.
    /// </summary>
    public void Overwrite(string path, ReadOnlyMemory<byte> contents) => Guard("не удалось сохранить файл", () =>
    {
        Disk disk = RequireWritable(ParentOf(path));
        if (FileTree.IsLink(path)) throw new FileStoreException("это ссылка на другой файл, менять его отсюда нельзя");
        Write(path, contents, disk);
    });

    private void Write(string path, ReadOnlyMemory<byte> contents, Disk disk)
    {
        lock (_gate)
        {
            using Unlocked _ = Unlock(disk);
            ResetStaging(disk);
            try
            {
                string ready = Path.Combine(disk.Staging, "0");
                using (var file = new FileStream(ready, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0))
                {
                    file.Write(contents.Span);
                    file.Flush(flushToDisk: true);
                }
                if (!OperatingSystem.IsWindows() && disk.Drive == null && File.Exists(path)) File.SetUnixFileMode(ready, File.GetUnixFileMode(path));
                AtomicFile.Rename(ready, path);
                AtomicFile.FsyncDirectory(ParentOf(path));
                if (disk.Drive != null) AtomicFile.SyncFileSystem(disk.Root); // throws when the stick is gone
            }
            finally { FileTree.DeleteTree(disk.Staging); }
        }
    }

    public string Rename(string path, string name) => Guard("не удалось переименовать", () =>
    {
        string parent = ParentOf(path);
        string old = Path.GetFileName(path);
        if (old == name) return path;
        // «файл» to «Файл»: to exFAT it is one name, taken by the item itself.
        bool sameItem = old.Equals(name, StringComparison.OrdinalIgnoreCase)
            && !Directory.EnumerateFileSystemEntries(parent, "*", AllEntries).Any(p => Path.GetFileName(p) == name);
        string target = NewPath(parent, name, out Disk disk, mayBeTaken: sameItem);
        using Unlocked _ = Unlock(disk);
        AtomicFile.Rename(path, target);
        AtomicFile.FsyncDirectory(parent);
        return target;
    });

    /// <summary>Deletes for good. Each item disappears in one step and only then is its contents removed.</summary>
    public void Delete(IReadOnlyList<string> paths) => Guard("не удалось удалить", () =>
    {
        lock (_gate)
        {
            foreach (IGrouping<Disk, string> group in paths.GroupBy(p => RequireWritable(ParentOf(p))).ToList())
            {
                Disk disk = group.Key;
                using Unlocked _ = Unlock(disk);
                ResetStaging(disk);
                try
                {
                    foreach (string path in group) Discard(path, disk);
                }
                finally { FileTree.DeleteTree(disk.Staging); }
            }
        }
    });

    private static void Discard(string path, Disk disk)
    {
        AtomicFile.Rename(path, Path.Combine(disk.Staging, $"del-{Guid.NewGuid():N}"));
        AtomicFile.FsyncDirectory(ParentOf(path));
    }

    /// <summary>
    /// Copies or moves items into a folder. Items already done stay done when it is cancelled or fails.
    /// </summary>
    /// <param name="onConflict">
    /// Asked about every taken name before anything changes, so it can cancel it all by throwing
    /// <see cref="OperationCanceledException"/>. A copy next to its original, or a folder and a file under one name, get
    /// a number without asking.
    /// </param>
    public TransferResult Transfer(IReadOnlyList<string> sources, string folder, bool move,
        Func<FileConflict, NameConflict> onConflict, Action<FileProgress>? progress = null, CancellationToken cancel = default) =>
        Guard(move ? "не удалось переместить" : "не удалось скопировать", () =>
    {
        lock (_gate)
        {
            Disk to = RequireWritable(folder);
            Disk? from = null; // of a move; all its items are in one folder
            foreach (string source in sources)
            {
                if (move) from = RequireWritable(ParentOf(source));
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

            bool copies = !move || from != to;
            long total = 0, done = 0;
            int linksLeft = 0;
            if (to.Drive != null && copies) CheckForDrive();
            if (copies)
            {
                total = Measure(plan.Select(p => p.Source), cancel).Bytes;
                long free = Math.Max(0, _free(to.Root) - (to.Drive == null ? Reserve : 0));
                if (total > free) throw new NoSpaceException(total, free, to.Drive == null);
            }

            // What the stick cannot hold is found out before anything is copied.
            void CheckForDrive()
            {
                plan.RemoveAll(p => FileTree.IsLink(p.Source) && LeaveLink(p.Source));
                foreach (string source in plan.Select(p => p.Source)) Check(source);

                void Check(string path)
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(path);
                    if (FileTree.IsLink(path)) { LeaveLink(path); return; }
                    if (NameProblem(name, to) is { } problem) throw new FileStoreException($"«{name}»: {char.ToLower(problem[0])}{problem[1..]}");
                    if (Directory.Exists(path))
                        foreach (string child in Directory.EnumerateFileSystemEntries(path, "*", AllEntries)) Check(child);
                    else if (new FileInfo(path).Length > to.Drive!.MaxFileSize)
                        throw new FileStoreException($"«{name}» больше 4 ГБ. На флешку в формате FAT32 такой файл не помещается, нужен exFAT");
                }

                bool LeaveLink(string path)
                {
                    if (move) throw new FileStoreException($"«{Path.GetFileName(path)}» — ссылка, на флешку её не переместить");
                    linksLeft++;
                    return true;
                }
            }

            var result = new List<string>();
            using Unlocked _ = copies && move ? Unlock(to, from!) : Unlock(to);
            ResetStaging(to);
            if (move && copies) ResetStaging(from!);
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
                    if (copies)
                    {
                        ready = Path.Combine(to.Staging, $"{i}");
                        CopyTree(source, ready, to.Drive, n => { done += n; Report(); }, cancel);
                        AtomicFile.SyncFileSystem(to.Root);
                    }
                    result.Add(Place(ready, Path.Combine(into, name), conflict));
                    AtomicFile.FsyncDirectory(into);
                    if (!move) continue;
                    if (copies)
                    {
                        AtomicFile.SyncFileSystem(to.Root); // throws when the stick is gone, and the original stays
                        Discard(source, from!);
                    }
                    else AtomicFile.FsyncDirectory(ParentOf(source));
                }
                // What was skipped stays where it is, and so does its folder.
                foreach (string source in merged)
                    if (!Directory.EnumerateFileSystemEntries(source, "*", AllEntries).Any()) Directory.Delete(source);
            }
            finally
            {
                FileTree.DeleteTree(to.Staging);
                if (move && copies) FileTree.DeleteTree(from!.Staging);
            }
            return new TransferResult(result, linksLeft);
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
        // Only a file is replaced (folders are merged), and that is one step: the name holds the old one or the new one.
        if (conflict != NameConflict.Replace) target = FreeName(target);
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

    /// <param name="drive">The stick it goes to; null — the card.</param>
    private static void CopyTree(string source, string target, FileDrive? drive, Action<int> copied, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (new FileInfo(source).LinkTarget is { } link)
        {
            if (drive != null) return;
            if (Directory.Exists(source)) Directory.CreateSymbolicLink(target, link);
            else File.CreateSymbolicLink(target, link);
            return;
        }
        if (!Directory.Exists(source)) { CopyFile(source, target, drive, copied, cancel); return; }

        Directory.CreateDirectory(target);
        foreach (string child in Directory.EnumerateFileSystemEntries(source, "*", AllEntries))
            CopyTree(child, Path.Combine(target, Path.GetFileName(child)), drive, copied, cancel);
        Directory.SetLastWriteTimeUtc(target, Directory.GetLastWriteTimeUtc(source));
    }

    private static void CopyFile(string source, string target, FileDrive? drive, Action<int> copied, CancellationToken cancel)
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
            if (drive != null) to.Flush(flushToDisk: true); // a stick that was pulled out answers with an error here
        }
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        if (!OperatingSystem.IsWindows() && drive == null)
            File.SetUnixFileMode(target, File.GetUnixFileMode(source) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Removes what an operation cut off by a power loss has left.</summary>
    private static void ResetStaging(Disk disk)
    {
        FileTree.DeleteTree(disk.Staging);
        Directory.CreateDirectory(disk.Staging);
    }

    private string NewPath(string parent, string name, out Disk disk, bool mayBeTaken = false)
    {
        disk = RequireWritable(parent);
        if (NameProblem(name, disk) is { } problem) throw new FileStoreException(problem);
        string path = Path.Combine(parent, name);
        return Taken(path) && !mayBeTaken ? throw new FileStoreException($"«{name}» здесь уже есть") : path;
    }

    private Disk RequireWritable(string folder) =>
        DiskOf(folder) ?? throw new FileStoreException("эту папку можно только смотреть");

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
            throw ex.HResult is ENOSPC or ErrorDiskFull ? FileStoreException.NoSpace(ex) : new FileStoreException(what, ex);
        }
    }
}
