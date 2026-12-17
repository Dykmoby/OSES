namespace Oses.Sdk.Tests;

[Collection("environment")]
public sealed class OsesPathsTests : IDisposable
{
    private readonly string? _data = Environment.GetEnvironmentVariable("OSES_DATA_DIR");
    private readonly string? _run = Environment.GetEnvironmentVariable("OSES_RUN_DIR");
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "oses-paths-" + Guid.NewGuid().ToString("N"));

    public OsesPathsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("OSES_DATA_DIR", _data);
        Environment.SetEnvironmentVariable("OSES_RUN_DIR", _run);
        Directory.Delete(_tmp, true);
    }

    [Fact]
    public void EnvironmentOverridesDirectories()
    {
        Environment.SetEnvironmentVariable("OSES_DATA_DIR", Path.Combine(_tmp, "d"));
        Environment.SetEnvironmentVariable("OSES_RUN_DIR", Path.Combine(_tmp, "r"));

        Assert.Equal(Path.Combine(_tmp, "d"), OsesPaths.DataDir);
        Assert.Equal(Path.Combine(_tmp, "r"), OsesPaths.RunDir);
        Assert.Equal(Path.Combine(_tmp, "d", "config"), OsesPaths.ConfigDir);
    }

    [Fact]
    public void DefaultsWhenUnset()
    {
        Environment.SetEnvironmentVariable("OSES_DATA_DIR", null);
        Environment.SetEnvironmentVariable("OSES_RUN_DIR", null);

        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith(Path.Combine("OSES", "data"), OsesPaths.DataDir);
            Assert.EndsWith(Path.Combine("OSES", "run"), OsesPaths.RunDir);
        }
        else
        {
            Assert.Equal("/data", OsesPaths.DataDir);
            Assert.Equal("/run/oses", OsesPaths.RunDir);
        }
    }

    [Fact]
    public void GamepadMappingsPathIsNullUntilTheFileExists()
    {
        Environment.SetEnvironmentVariable("OSES_DATA_DIR", _tmp);
        Assert.Null(OsesPaths.GamepadMappingsPath);

        Directory.CreateDirectory(OsesPaths.ConfigDir);
        string file = Path.Combine(OsesPaths.ConfigDir, "gamecontrollerdb.txt");
        File.WriteAllText(file, "x");

        Assert.Equal(file, OsesPaths.GamepadMappingsPath);
    }
}

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "oses-atomic-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void WritesAndReplaces()
    {
        string path = Path.Combine(_dir, "sub", "file.json");

        AtomicFile.WriteAllText(path, "один");
        Assert.Equal("один", File.ReadAllText(path));

        AtomicFile.WriteAllText(path, "два");
        Assert.Equal("два", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void WritesBytesWithoutBom()
    {
        string path = Path.Combine(_dir, "b.bin");
        AtomicFile.WriteAllBytes(path, [1, 2, 3]);
        AtomicFile.WriteAllText(path + ".txt", "a");

        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal([(byte)'a'], File.ReadAllBytes(path + ".txt"));
    }

    [Fact]
    public void FailureLeavesNoTemporaryFile()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "target");
        Directory.CreateDirectory(path); // a directory cannot be replaced by a file

        Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(path, "x"));
        Assert.Equal([path], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void ReplaceSymlinkSwitchesTarget()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        string link = Path.Combine(_dir, "current");
        try
        {
            AtomicFile.ReplaceSymlink(link, "a");
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return; // symlinks need developer mode on Windows
        }

        AtomicFile.ReplaceSymlink(link, "b");

        Assert.Equal("b", new FileInfo(link).LinkTarget);
        Assert.DoesNotContain(Directory.GetFileSystemEntries(_dir), e => Path.GetFileName(e).StartsWith('.'));
    }
}
