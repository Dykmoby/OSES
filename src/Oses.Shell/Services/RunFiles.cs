using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Oses.Sdk;

namespace Oses.Shell.Services;

/// <summary><c>$OSES_RUN_DIR/last-exit</c>, written by the supervisor after a game ends.</summary>
internal sealed record LastExitInfo(string? Id, string? Version, int? Code, int? Signal, double? Seconds,
    bool? Home = null, string? Error = null)
{
    /// <summary>
    /// Normal: the supervisor saw "home" or a service stop (<c>"home": true</c>, even if the game had to be
    /// killed), exit code 0, or SIGTERM from an older supervisor without the field (signal 15, or code 143 =
    /// 128 + 15 when the game's launcher script reports it as an exit code). <c>"error"</c> (the game could not
    /// be started) is never normal. Unknown fields are ignored.
    /// </summary>
    public bool IsNormal => Error == null && (Home == true || (Signal is null or 15 && Code is null or 0 or 143));
}

/// <summary>Cached result of the last automatic update check (in RunDir: forgotten on reboot).</summary>
internal sealed record UpdateCacheEntry(string Id, string? Installed, string Available);
internal sealed record UpdateCache(DateTimeOffset CheckedAt, List<UpdateCacheEntry> Entries);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip)]
[JsonSerializable(typeof(LastExitInfo))]
[JsonSerializable(typeof(UpdateCache))]
internal sealed partial class ShellJson : JsonSerializerContext;

/// <summary>Files in /run/oses and /data/config the shell reads or writes.</summary>
internal static class RunFiles
{
    public static string LaunchPath => Path.Combine(OsesPaths.RunDir, "launch");
    public static string LastExitPath => Path.Combine(OsesPaths.RunDir, "last-exit");
    public static string UpdateCachePath => Path.Combine(OsesPaths.RunDir, "update-check.json");
    public static string ScreenshotRequestPath => Path.Combine(OsesPaths.RunDir, "screenshot-request");
    public static string DefaultScreenshotPath => Path.Combine(OsesPaths.RunDir, "screen.png");

    /// <summary>
    /// Takes a pending screenshot request: <c>$OSES_RUN_DIR/screenshot-request</c> holds an absolute PNG path, or is
    /// empty for <c>$OSES_RUN_DIR/screen.png</c>. Lets a developer see the screen over SSH without restarting the shell:
    /// <c>echo /tmp/a.png &gt; /run/oses/screenshot-request</c>. Returns null when there is no request.
    /// </summary>
    public static string? TakeScreenshotRequest()
    {
        string req = ScreenshotRequestPath;
        try
        {
            if (!File.Exists(req)) return null;
            string text = File.ReadAllText(req).Trim();
            File.Delete(req);
            return text.Length > 0 && Path.IsPathFullyQualified(text) ? text : DefaultScreenshotPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
    public static string SystemConfigPath => Path.Combine(OsesPaths.ConfigDir, "system.json");

    /// <summary>Asks the supervisor to start <paramref name="gameId"/> after the shell exits with code 0.</summary>
    public static void WriteLaunch(string gameId)
    {
        Directory.CreateDirectory(OsesPaths.RunDir);
        AtomicFile.WriteAllText(LaunchPath, gameId);
    }

    /// <summary>Reads and deletes last-exit. Null when there is none or it is unreadable.</summary>
    public static LastExitInfo? TakeLastExit()
    {
        string path = LastExitPath;
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize(json, ShellJson.Default.LastExitInfo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"last-exit: {ex.Message}");
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static UpdateCache? ReadUpdateCache()
    {
        try
        {
            return File.Exists(UpdateCachePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(UpdateCachePath), ShellJson.Default.UpdateCache)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void WriteUpdateCache(UpdateCache cache)
    {
        try
        {
            Directory.CreateDirectory(OsesPaths.RunDir);
            AtomicFile.WriteAllText(UpdateCachePath, JsonSerializer.Serialize(cache, ShellJson.Default.UpdateCache));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"update cache: {ex.Message}");
        }
    }

    /// <summary>A string field of <c>/data/config/system.json</c>, or null.</summary>
    public static string? GetSystemConfigString(string name)
    {
        try
        {
            return File.Exists(SystemConfigPath) && JsonNode.Parse(File.ReadAllText(SystemConfigPath)) is JsonObject o &&
                o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"system.json: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Sets one field of <c>/data/config/system.json</c>, keeping unknown fields as they are.
    /// </summary>
    public static void SetSystemConfigValue(string name, JsonNode? value)
    {
        string path = SystemConfigPath;
        try
        {
            JsonObject root = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? o : new JsonObject();
            root[name] = value;
            Directory.CreateDirectory(OsesPaths.ConfigDir);
            AtomicFile.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"system.json: {ex.Message}");
        }
    }
}

internal static class Log
{
    public static bool Verbose;
    public static void Info(string s) { if (Verbose) Console.Error.WriteLine("oses-shell: " + s); }
    public static void Warn(string s) => Console.Error.WriteLine("oses-shell: " + s);
}
