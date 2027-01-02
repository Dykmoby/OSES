using System.Runtime.InteropServices;

namespace Oses.Sdk;

internal static partial class Native
{
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int fsync(int fd);

    [LibraryImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    private static partial int syncfs(int fd);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int close(int fd);

    [LibraryImport("libc", EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int rename(string oldPath, string newPath);

    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int renameat2(int oldDir, string oldPath, int newDir, string newPath, uint flags);

    /// <summary>Atomically swaps two paths that both exist. Windows (development/tests only): three renames.</summary>
    public static void Exchange(string a, string b)
    {
        if (!OperatingSystem.IsLinux())
        {
            string temp = a + ".swap";
            Directory.Move(a, temp);
            Directory.Move(b, a);
            Directory.Move(temp, b);
            return;
        }
        const int AT_FDCWD = -100;
        const uint RENAME_EXCHANGE = 2;
        if (renameat2(AT_FDCWD, Path.GetFullPath(a), AT_FDCWD, Path.GetFullPath(b), RENAME_EXCHANGE) != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            throw new IOException($"renameat2('{a}', '{b}') failed, errno {errno}: {Marshal.GetPInvokeErrorMessage(errno)}", errno);
        }
    }

    /// <summary>fsync of a directory (makes a rename/create inside it durable). Best effort; Linux/Unix only.</summary>
    public static void FsyncDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            int fd = open(path, 0 /* O_RDONLY */);
            if (fd < 0)
                return;
            try { fsync(fd); }
            finally { close(fd); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    /// <summary>Writes out everything pending on the file system of a directory. Linux only, a no-op elsewhere.</summary>
    public static void SyncFileSystem(string directory)
    {
        if (!OperatingSystem.IsLinux()) return;
        int fd = open(directory, 0 /* O_RDONLY */);
        int result = fd < 0 ? -1 : syncfs(fd);
        int errno = Marshal.GetLastPInvokeError();
        if (fd >= 0) close(fd);
        if (result != 0) throw new IOException($"syncfs('{directory}') failed, errno {errno}: {Marshal.GetPInvokeErrorMessage(errno)}", errno);
    }

    /// <summary>rename(2): atomically replaces <paramref name="to"/> (file, symlink or empty directory).</summary>
    public static void Rename(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            RenameManaged(from, to);
            return;
        }

        try
        {
            if (rename(from, to) != 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                throw new IOException($"rename('{from}', '{to}') failed, errno {errno}: {Marshal.GetPInvokeErrorMessage(errno)}", errno);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            RenameManaged(from, to);
        }
    }

    private static void RenameManaged(string from, string to)
    {
        // Windows (development/tests only): not atomic for symlinks.
        if (IsLink(to))
        {
            if (Directory.Exists(to)) Directory.Delete(to);
            else File.Delete(to);
        }
        if (Directory.Exists(from))
            Directory.Move(from, to);
        else
            File.Move(from, to, overwrite: true);
    }

    private static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget != null; }
        catch (IOException) { return false; }
    }
}
