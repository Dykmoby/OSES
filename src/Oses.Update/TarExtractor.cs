using System.Formats.Tar;
using System.IO.Compression;
using Oses.Sdk;

namespace Oses.Update;

/// <summary>
/// Extracts a <c>.tar.gz</c> with exactly one top-level directory into <c>destDir</c> (that directory is stripped,
/// like <c>tar --strip-components=1</c>). Refuses entries that would land outside <c>destDir</c>, absolute paths,
/// absolute symlinks and symlinks that point outside the archive root. Unix permissions are preserved.
/// Throws <see cref="UpdateException"/> for a bad archive.
/// </summary>
internal static class TarExtractor
{
    private const long MaxTotalBytes = 16L * 1024 * 1024 * 1024;
    private const UnixFileMode ModeMask = (UnixFileMode)0x1FF; // rwxrwxrwx

    public static void Extract(string archivePath, string destDir, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);

        Directory.CreateDirectory(destDir);
        string root = Path.GetFullPath(destDir);

        string? top = null;
        long total = 0;
        var directories = new Dictionary<string, UnixFileMode?> { [root] = null };
        var progressClock = System.Diagnostics.Stopwatch.StartNew();
        long lastReport = -1000;

        try
        {
            TarEntry? entry;
            while ((entry = tar.GetNextEntry(copyData: false)) != null)
            {
                ct.ThrowIfCancellationRequested();

                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
                    continue;

                string[]? parts = SplitArchivePath(entry.Name);
                if (parts == null)
                    throw Bad($"запись «{entry.Name}» недопустима");
                if (parts.Length == 0)
                {
                    // "./" entry
                    if (entry.EntryType != TarEntryType.Directory)
                        throw Bad($"запись «{entry.Name}» недопустима");
                    continue;
                }

                top ??= parts[0];
                if (parts[0] != top)
                    throw Bad("в архиве должна быть ровно одна корневая папка");

                string[] rel = parts[1..];
                if (rel.Length == 0)
                {
                    if (entry.EntryType != TarEntryType.Directory)
                        throw Bad("в архиве должна быть ровно одна корневая папка");
                    continue;
                }

                string path = Path.Combine(root, Path.Combine(rel));
                UnixFileMode mode = entry.Mode & ModeMask;

                switch (entry.EntryType)
                {
                    case TarEntryType.Directory:
                        EnsureDirectory(root, rel, directories);
                        directories[path] = mode;
                        break;

                    case TarEntryType.RegularFile:
                    case TarEntryType.V7RegularFile:
                    case TarEntryType.ContiguousFile:
                        EnsureDirectory(root, rel[..^1], directories);
                        PrepareTarget(path);
                        total += WriteFile(path, entry, mode, ct);
                        if (total > MaxTotalBytes)
                            throw Bad("слишком большой размер после распаковки");
                        break;

                    case TarEntryType.SymbolicLink:
                        EnsureDirectory(root, rel[..^1], directories);
                        CheckSymlink(rel, entry.LinkName);
                        PrepareTarget(path);
                        File.CreateSymbolicLink(path, entry.LinkName);
                        break;

                    case TarEntryType.HardLink:
                    {
                        EnsureDirectory(root, rel[..^1], directories);
                        string[]? targetParts = SplitArchivePath(entry.LinkName);
                        if (targetParts == null || targetParts.Length < 2 || targetParts[0] != top)
                            throw Bad($"жёсткая ссылка «{entry.Name}» указывает за пределы архива");
                        string source = Path.Combine(root, Path.Combine(targetParts[1..]));
                        CheckNoLinksInPath(root, targetParts[1..]);
                        if (!File.Exists(source))
                            throw Bad($"жёсткая ссылка «{entry.Name}» указывает на отсутствующий файл");
                        PrepareTarget(path);
                        File.Copy(source, path);
                        break;
                    }

                    default:
                        throw Bad($"запись «{entry.Name}» имеет неподдерживаемый тип");
                }

                if (progress != null && progressClock.ElapsedMilliseconds - lastReport >= 100)
                {
                    lastReport = progressClock.ElapsedMilliseconds;
                    progress.Report(new UpdateProgress(UpdateStage.Extracting, file.Position, file.Length));
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw Bad("архив повреждён", ex);
        }
        catch (EndOfStreamException ex)
        {
            throw Bad("архив оборван", ex);
        }

        if (top == null)
            throw Bad("архив пуст");

        // Directory permissions last (a read-only directory could not receive its files), then fsync them all.
        if (!OperatingSystem.IsWindows())
        {
            foreach (var (dir, mode) in directories.OrderByDescending(d => d.Key.Length))
                if (mode is { } m)
                    File.SetUnixFileMode(dir, m);
        }
        foreach (string dir in directories.Keys)
            AtomicFile.FsyncDirectory(dir);

        progress?.Report(new UpdateProgress(UpdateStage.Extracting, file.Length, file.Length));
    }

    /// <summary>Splits an archive path into components; null if it is absolute, contains "..", backslashes or NUL.</summary>
    private static string[]? SplitArchivePath(string name)
    {
        if (string.IsNullOrEmpty(name) || name.StartsWith('/') || name.Contains('\\') || name.Contains('\0'))
            return null;
        var parts = new List<string>();
        foreach (string part in name.Split('/'))
        {
            if (part.Length == 0 || part == ".")
                continue;
            if (part == "..")
                return null;
            parts.Add(part);
        }
        return [.. parts];
    }

    private static void CheckSymlink(string[] rel, string linkName)
    {
        if (string.IsNullOrEmpty(linkName) || linkName.StartsWith('/') || linkName.Contains('\\') || linkName.Contains('\0'))
            throw Bad($"ссылка «{string.Join('/', rel)}» ведёт за пределы пакета");

        var stack = new List<string>(rel[..^1]);
        foreach (string part in linkName.Split('/'))
        {
            if (part.Length == 0 || part == ".")
                continue;
            if (part == "..")
            {
                if (stack.Count == 0)
                    throw Bad($"ссылка «{string.Join('/', rel)}» ведёт за пределы пакета");
                stack.RemoveAt(stack.Count - 1);
            }
            else
                stack.Add(part);
        }
    }

    /// <summary>Creates the directories for <paramref name="rel"/> under <paramref name="root"/>, refusing symlinks and files on the way.</summary>
    private static void EnsureDirectory(string root, string[] rel, Dictionary<string, UnixFileMode?> directories)
    {
        string current = root;
        foreach (string part in rel)
        {
            current = Path.Combine(current, part);
            var info = new FileInfo(current);
            if (info.LinkTarget != null)
                throw Bad($"путь «{part}» проходит через символическую ссылку");
            if (Directory.Exists(current))
                continue;
            if (File.Exists(current))
                throw Bad($"«{part}» одновременно файл и папка");
            Directory.CreateDirectory(current);
            directories.TryAdd(current, null);
        }
    }

    private static void CheckNoLinksInPath(string root, string[] rel)
    {
        string current = root;
        foreach (string part in rel)
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget != null)
                throw Bad($"путь «{part}» проходит через символическую ссылку");
        }
    }

    /// <summary>A duplicate entry replaces the earlier one; a directory is never replaced by a file.</summary>
    private static void PrepareTarget(string path)
    {
        if (new FileInfo(path).LinkTarget != null)
        {
            File.Delete(path);
            return;
        }
        if (Directory.Exists(path))
            throw Bad("запись перекрывает папку");
        if (File.Exists(path))
            File.Delete(path);
    }

    private static long WriteFile(string path, TarEntry entry, UnixFileMode mode, CancellationToken ct)
    {
        long written = 0;
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
        {
            if (entry.DataStream is { } input)
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    written += read;
                }
            }
            output.Flush(flushToDisk: true);
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, mode);
        return written;
    }

    private static UpdateException Bad(string what, Exception? inner = null) =>
        inner == null
            ? new UpdateException($"Некорректный архив обновления: {what}")
            : new UpdateException($"Некорректный архив обновления: {what}", inner);
}
