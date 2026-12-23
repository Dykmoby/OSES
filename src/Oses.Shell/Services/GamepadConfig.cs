using Oses.Sdk;
using Oses.Shell.Input;

namespace Oses.Shell.Services;

/// <summary>
/// The system button remap: <c>/data/config/gamepad.json</c>, applied to the shell's own buttons and turned into
/// <c>/data/config/gamecontrollerdb.txt</c> for SDL games (the supervisor passes it as
/// SDL_GAMECONTROLLERCONFIG_FILE). Games read their mapping at start, so a change reaches a game on its next start.
/// </summary>
internal static class GamepadConfig
{
    public static string RemapPath => GamepadRemap.DefaultPath;
    public static string SdlMappingsPath => Path.Combine(OsesPaths.ConfigDir, "gamecontrollerdb.txt");

    /// <summary>
    /// At start: applies the saved remap. When a remap file exists, the SDL file is rebuilt from the current
    /// system package's defaults (they may have changed with an update). Without one, a hand-edited SDL file stays.
    /// </summary>
    public static void Load()
    {
        GamepadRemap remap = GamepadRemap.Load(RemapPath, out string? error);
        if (error != null) Log.Warn($"gamepad remap ignored: {error}");
        GamepadLayout.Apply(remap);
        if (File.Exists(RemapPath) && error == null)
            WriteSdlMappings(remap);
        if (!remap.IsDefault) Log.Info($"gamepad remap: {string.Join(", ", Enum.GetValues<PadButton>().Where(b => remap.PhysicalFor(b) != b).Select(b => $"{b}←{remap.PhysicalFor(b)}"))}");
    }

    /// <summary>Saves and applies a new remap. Returns an error text, or null.</summary>
    public static string? Save(GamepadRemap remap)
    {
        try
        {
            remap.Save(RemapPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        GamepadLayout.Apply(remap);
        return WriteSdlMappings(remap);
    }

    private static string? WriteSdlMappings(GamepadRemap remap)
    {
        string? defaults = FindDefaultMappings();
        if (defaults == null)
        {
            Log.Warn("gamepad remap: share/gamecontrollerdb.txt not found, SDL games keep their mapping");
            return null;
        }
        try
        {
            string text = remap.ToSdlMappings(File.ReadAllText(defaults));
            if (File.Exists(SdlMappingsPath) && File.ReadAllText(SdlMappingsPath) == text) return null;
            AtomicFile.WriteAllText(SdlMappingsPath, text);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"gamepad remap: {SdlMappingsPath}: {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>The system package's default SDL mappings: <c>shell/../share/gamecontrollerdb.txt</c>.</summary>
    private static string? FindDefaultMappings()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (string candidate in new[] { Path.Combine(baseDir, "..", "share"), Path.Combine(baseDir, "share") })
        {
            string path = Path.GetFullPath(Path.Combine(candidate, "gamecontrollerdb.txt"));
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
