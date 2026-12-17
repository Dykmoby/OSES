namespace Oses.Sdk;

/// <summary>
/// Locations of the OSES data and runtime directories. <c>OSES_DATA_DIR</c> and <c>OSES_RUN_DIR</c> override them
/// (tests, PC development). On the console they are <c>/data</c> and <c>/run/oses</c>.
/// </summary>
public static class OsesPaths
{
    public const string DataDirVariable = "OSES_DATA_DIR";
    public const string RunDirVariable = "OSES_RUN_DIR";

    /// <summary><c>OSES_DATA_DIR</c> or <c>/data</c> (Windows, when unset: <c>%LOCALAPPDATA%/OSES/data</c>).</summary>
    public static string DataDir => Resolve(DataDirVariable, "/data", "data");

    /// <summary><c>OSES_RUN_DIR</c> or <c>/run/oses</c> (Windows, when unset: <c>%LOCALAPPDATA%/OSES/run</c>).</summary>
    public static string RunDir => Resolve(RunDirVariable, "/run/oses", "run");

    /// <summary><c>DataDir/config</c>.</summary>
    public static string ConfigDir => Path.Combine(DataDir, "config");

    /// <summary><c>ConfigDir/gamecontrollerdb.txt</c> (SDL mapping format), or null when the file does not exist.</summary>
    public static string? GamepadMappingsPath
    {
        get
        {
            string path = Path.Combine(ConfigDir, "gamecontrollerdb.txt");
            return File.Exists(path) ? path : null;
        }
    }

    private static string Resolve(string variable, string unixDefault, string windowsSubDir)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrEmpty(value))
            return value;

        if (OperatingSystem.IsWindows())
        {
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localData, "OSES", windowsSubDir);
        }

        return unixDefault;
    }
}
