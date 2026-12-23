using System.Text.Json.Nodes;
using Oses.Sdk;

namespace Oses.Shell.Services;

/// <summary>
/// The shell's side of <c>oses-idle</c> (native/idle), which draws the screensavers and puts the console to sleep:
/// the choice in system.json, the preview request, and the "do not stop me now" mark.
/// </summary>
internal static class ScreensaverConfig
{
    private const string Key = "screensaver";
    public const string Random = "random";

    /// <summary>Values of "screensaver" in system.json. The ids besides "random" are SAVERS in native/idle/savers.c.</summary>
    public static readonly string[] Ids = [Random, "stars", "logo", "clock", "rain", "lava"];

    private static string RequestPath => Path.Combine(OsesPaths.RunDir, "saver-request");
    private static string InhibitPath => Path.Combine(OsesPaths.RunDir, "saver-inhibit");

    /// <summary>The chosen id; "random" when nothing (or something unknown) is configured, as in oses-idle.</summary>
    public static string Load() =>
        RunFiles.GetSystemConfigString(Key) is { } id && Ids.Contains(id) ? id : Random;

    public static void Save(string id) => RunFiles.SetSystemConfigValue(Key, JsonValue.Create(id));

    /// <summary>Asks oses-idle to show a saver right now. False if the request cannot be written.</summary>
    public static bool RequestPreview(string id) => Write(RequestPath, id);

    /// <summary>
    /// While set, oses-idle does not start a screensaver: it would stop this process in the middle of an update.
    /// Holds our pid, so the mark of a crashed shell means nothing.
    /// </summary>
    public static void SetInhibit(bool on)
    {
        if (on)
        {
            Write(InhibitPath, Environment.ProcessId.ToString());
            return;
        }
        try { File.Delete(InhibitPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"{InhibitPath}: {ex.Message}"); }
    }

    private static bool Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(OsesPaths.RunDir);
            AtomicFile.WriteAllText(path, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{path}: {ex.Message}");
            return false;
        }
    }
}
