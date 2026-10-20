namespace Oses.Sdk;

/// <summary>
/// What the OSES supervisor passes to a game at launch. When the game runs on its own
/// (on a PC during development) every value falls back to a local default.
/// </summary>
public static class OsesEnvironment
{
    public const string SaveDirVariable = "OSES_SAVE_DIR";
    public const string StatusSocketVariable = "OSES_STATUS_SOCKET";

    /// <summary>True when the game was launched by the OSES supervisor.</summary>
    public static bool IsOnConsole => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SaveDirVariable));

    /// <summary>Path to the status daemon's Unix socket, or null when running standalone.</summary>
    public static string? StatusSocketPath =>
        Environment.GetEnvironmentVariable(StatusSocketVariable) is { Length: > 0 } path ? path : null;

    /// <summary>
    /// Directory for the game's saves, created if missing. On a PC it is
    /// <c>%LOCALAPPDATA%/OSES/saves/&lt;gameId&gt;</c> (<c>~/.local/share/...</c> on Linux).
    /// </summary>
    public static string GetSaveDirectory(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId) || gameId.IndexOfAny(['/', '\\', '.']) >= 0)
            throw new ArgumentException($"Invalid game id '{gameId}'.", nameof(gameId));

        string? dir = Environment.GetEnvironmentVariable(SaveDirVariable);
        if (string.IsNullOrEmpty(dir))
        {
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            dir = Path.Combine(localData, "OSES", "saves", gameId);
        }

        Directory.CreateDirectory(dir);
        return dir;
    }
}
