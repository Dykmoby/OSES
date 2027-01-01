using System.Buffers.Binary;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Oses.Sdk;

namespace Oses.Update;

/// <summary>A copy of a game's saves: <c>/data/backups/&lt;id&gt;/&lt;UTC time&gt;-&lt;fingerprint&gt;.tar.gz</c>.</summary>
/// <param name="Fingerprint">Hash of the names and contents of the saved files: equal for equal saves.</param>
public sealed record SaveBackup(string Path, DateTimeOffset Time, string Fingerprint, long Size);

/// <summary>Making or restoring a copy failed; <see cref="Exception.Message"/> is a Russian text for the user.</summary>
public sealed class SaveBackupException : Exception
{
    public SaveBackupException(string message) : base(message) { }
    public SaveBackupException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Copies of one game's save folder. What is copied: the paths from <c>"backup"</c> in <c>game.json</c>, or without it
/// everything but logs and temporary files. The game must not be running.
/// Every step survives a power loss: a copy appears under its name only when it is complete and checked, and a restore
/// swaps the whole save folder in one rename.
/// </summary>
public sealed class SaveBackups
{
    /// <summary>The newest copies are all kept; of the older ones, the last copy of each day.</summary>
    public const int KeepNewest = 15, KeepDays = 30;

    private const string Extension = ".tar.gz";
    private const string TimeFormat = "yyyyMMdd'-'HHmmss";
    private const int FingerprintChars = 16;

    private readonly string _id;
    private readonly string _savesRoot;
    private readonly string _saves;
    private readonly string _backups;
    private readonly string[]? _scope;

    public SaveBackups(GameManifest game, string? dataDir = null)
    {
        dataDir ??= OsesPaths.DataDir;
        _id = game.Id;
        _savesRoot = Path.Combine(dataDir, "saves");
        _saves = Path.Combine(_savesRoot, _id);
        _backups = Path.Combine(dataDir, "backups", _id);
        string[] scope = [.. (game.Backup ?? []).Where(PackageCatalog.IsSafeRelative)
            .Select(p => p.Replace('\\', '/').Trim('/')).Where(p => p.Length > 0)];
        _scope = scope.Length > 0 ? scope : null;
    }

    private string StagingDir => Path.Combine(_savesRoot, $".{_id}.restore");

    /// <summary>The copies, newest first.</summary>
    public IReadOnlyList<SaveBackup> List()
    {
        var result = new List<SaveBackup>();
        if (!Directory.Exists(_backups)) return result;
        foreach (string path in Directory.EnumerateFiles(_backups, "*" + Extension))
            if (Parse(path) is { } b) result.Add(b);
        result.Sort((a, b) => b.Time.CompareTo(a.Time));
        return result;
    }

    /// <summary>Fingerprint of the saves as they are now, or null when there is nothing to copy.</summary>
    public string? CurrentFingerprint()
    {
        List<(string Rel, string Full)> files = FilesInScope();
        if (files.Count == 0) return null;
        using var hash = new TreeHash();
        foreach ((string rel, string full) in files)
        {
            using FileStream s = File.OpenRead(full);
            hash.Add(rel, s.Length, s);
        }
        return hash.Finish();
    }

    /// <summary>
    /// Copies the saves, unless a copy with the same contents exists. Returns the new copy or null.
    /// Then removes the copies that are no longer needed.
    /// </summary>
    public SaveBackup? Create(DateTimeOffset now) => Guard("не удалось сделать копию", () =>
    {
        RemoveLeftovers();
        return CopyIfChanged(now);
    });

    private SaveBackup? CopyIfChanged(DateTimeOffset now)
    {
        string? fingerprint = CurrentFingerprint();
        IReadOnlyList<SaveBackup> existing = List();
        if (fingerprint == null || existing.Any(b => b.Fingerprint == fingerprint)) return null;

        // The list is sorted by time, so a clock that went back must not put the new copy below the old ones.
        DateTimeOffset time = now.ToUniversalTime();
        if (existing.Count > 0 && existing[0].Time >= time) time = existing[0].Time.AddSeconds(1);

        Directory.CreateDirectory(_backups);
        string path = Path.Combine(_backups, $"{time.ToString(TimeFormat, CultureInfo.InvariantCulture)}-{fingerprint}{Extension}");
        string temp = path + ".tmp";
        try
        {
            WriteArchive(temp);
            // Reads the copy back: catches both a bad write and a save that changed meanwhile.
            if (ArchiveFingerprint(temp) != fingerprint) throw new SaveBackupException("копия не совпала с сохранениями");
            AtomicFile.Rename(temp, path);
        }
        catch
        {
            FileTree.DeleteTree(temp);
            throw;
        }
        AtomicFile.FsyncDirectory(_backups);
        AtomicFile.FsyncDirectory(Path.GetDirectoryName(_backups)!);
        Prune(fingerprint, now.Offset);
        return Parse(path);
    }

    /// <summary>
    /// Puts the saves from a copy in place of the current ones, which are copied first. Files outside the copied
    /// paths (logs, the game's own settings) stay. Throws and changes nothing when the copy is damaged.
    /// </summary>
    public void Restore(SaveBackup backup, DateTimeOffset now) => Guard("не удалось вернуть копию", () =>
    {
        RemoveLeftovers();
        if (ArchiveFingerprint(backup.Path) != backup.Fingerprint) throw new SaveBackupException("копия повреждена");

        string staging = StagingDir;
        Directory.CreateDirectory(_saves);
        try
        {
            // Unpacked before the copy of the current saves is made: that one may push this one out of the list.
            TarExtractor.Extract(backup.Path, staging, null, CancellationToken.None);
            CopyIfChanged(now);
            CopyRest(staging);
            AtomicFile.ExchangeDirectories(staging, _saves);
        }
        finally
        {
            FileTree.DeleteTree(staging);
        }
        return true;
    });

    // ── Files ──

    private static bool IsJunk(string name) =>
        name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
        name.Contains(".log.", StringComparison.OrdinalIgnoreCase);

    private bool InScope(string rel) =>
        !IsJunk(rel[(rel.LastIndexOf('/') + 1)..]) &&
        (_scope == null || _scope.Any(p => rel == p || rel.StartsWith(p + "/", StringComparison.Ordinal)));

    /// <summary>Regular files only; links are neither copied nor followed.</summary>
    private List<(string Rel, string Full)> AllFiles()
    {
        var files = new List<(string Rel, string Full)>();
        if (!Directory.Exists(_saves)) return files;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string full in Directory.EnumerateFiles(_saves, "*", options))
            files.Add((Path.GetRelativePath(_saves, full).Replace('\\', '/'), full));
        files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        return files;
    }

    private List<(string Rel, string Full)> FilesInScope() => [.. AllFiles().Where(f => InScope(f.Rel))];

    private void CopyRest(string staging)
    {
        foreach ((string rel, string full) in AllFiles())
        {
            string target = Path.Combine(staging, rel);
            if (InScope(rel) || File.Exists(target)) continue;
            string dir = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(dir);
            File.Copy(full, target);
            using (FileStream s = new(target, FileMode.Open, FileAccess.ReadWrite)) s.Flush(flushToDisk: true);
            AtomicFile.FsyncDirectory(dir);
        }
        AtomicFile.FsyncDirectory(staging);
    }

    /// <summary>After a power loss: half-written copies, and the folder of an unfinished (or just finished) restore.</summary>
    private void RemoveLeftovers()
    {
        FileTree.DeleteTree(StagingDir);
        if (!Directory.Exists(_backups)) return;
        foreach (string temp in Directory.EnumerateFiles(_backups, "*.tmp")) FileTree.DeleteTree(temp);
    }

    /// <summary>Days are counted in the user's time zone; the copy equal to the current saves always stays.</summary>
    private void Prune(string currentFingerprint, TimeSpan offset)
    {
        var days = new HashSet<DateTime>();
        IReadOnlyList<SaveBackup> all = List();
        for (int i = 0; i < all.Count; i++)
        {
            bool lastOfDay = days.Add(all[i].Time.ToOffset(offset).Date);
            bool keep = i < KeepNewest || lastOfDay && days.Count <= KeepDays || all[i].Fingerprint == currentFingerprint;
            if (!keep) File.Delete(all[i].Path);
        }
    }

    // ── Archive: one top folder named after the game, as in the packages ──

    private void WriteArchive(string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using (var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
            foreach ((string rel, string full) in FilesInScope())
                tar.WriteEntry(full, $"{_id}/{rel}");
        file.Flush(flushToDisk: true);
    }

    /// <summary>The fingerprint of what the archive holds; null when it cannot be read.</summary>
    private static string? ArchiveFingerprint(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            using var hash = new TreeHash();
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) return null;
                hash.Add(entry.Name[(entry.Name.IndexOf('/') + 1)..], entry.Length, entry.DataStream ?? Stream.Null);
            }
            return hash.Finish();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException)
        {
            return null;
        }
    }

    private static SaveBackup? Parse(string path)
    {
        string name = Path.GetFileName(path);
        const int timeLength = 15;
        if (name.Length != timeLength + 1 + FingerprintChars + Extension.Length || name[timeLength] != '-' ||
            !name.EndsWith(Extension, StringComparison.Ordinal) ||
            !DateTimeOffset.TryParseExact(name[..timeLength], TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset time))
            return null;
        return new SaveBackup(path, time, name.Substring(timeLength + 1, FingerprintChars), new FileInfo(path).Length);
    }

    private static T Guard<T>(string what, Func<T> action)
    {
        try { return action(); }
        catch (UpdateException ex) { throw new SaveBackupException("копия повреждена", ex); }
        catch (IOException ex) when (IsDiskFull(ex)) { throw new SaveBackupException("на карте памяти нет места", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SaveBackupException($"{what} ({ex.Message})", ex);
        }
    }

    private static bool IsDiskFull(IOException ex) => (ex.HResult & 0xFFFF) is 28 /* ENOSPC */ or 112 /* ERROR_DISK_FULL */;

    private sealed class TreeHash : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = new byte[81920];

        public void Add(string rel, long length, Stream content)
        {
            byte[] name = Encoding.UTF8.GetBytes(rel);
            Span<byte> sizes = stackalloc byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(sizes, name.Length);
            BinaryPrimitives.WriteInt64LittleEndian(sizes[4..], length);
            _hash.AppendData(sizes);
            _hash.AppendData(name);
            int read;
            while ((read = content.Read(_buffer)) > 0) _hash.AppendData(_buffer, 0, read);
        }

        public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset())[..FingerprintChars];

        public void Dispose() => _hash.Dispose();
    }
}
