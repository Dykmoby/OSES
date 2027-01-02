using System.Text.Json.Serialization;

namespace Oses.Update;

/// <summary><c>game.json</c>.</summary>
/// <param name="Backup">What to copy from the save folder, see <see cref="SaveBackups"/>; null: everything but logs
/// (for an application: nothing).</param>
/// <param name="Kind"><c>"app"</c> puts it among the applications; null or anything else is a game.</param>
public sealed record GameManifest(string Id, string Name, string Version, string Exec, string? Icon, string? UpdateUrl,
    string[]? Backup = null, string? Kind = null)
{
    [JsonIgnore] public bool IsApp => Kind == "app";
    /// <summary>Whether the shell keeps copies of what it saves.</summary>
    [JsonIgnore] public bool HasBackups => !IsApp || Backup is { Length: > 0 };
}

/// <summary>A system or a game as installed under <c>/data</c>.</summary>
/// <param name="Root"><c>/data/system</c> or <c>/data/games/&lt;id&gt;</c>.</param>
/// <param name="Pending">An update was installed but the supervisor has not confirmed it yet.</param>
public sealed record InstalledPackage(
    string Id,
    string Name,
    string Root,
    string? CurrentVersion,
    string? PreviousVersion,
    bool Pending,
    string? UpdateUrl,
    bool IsSystem,
    string? IconPath,
    GameManifest? Game);

/// <summary><c>manifest.json</c> at the update URL. <see cref="Url"/> may be relative to the manifest address.</summary>
public sealed record UpdateManifest(string Id, string Version, string Url, string Sha256, long Size, string? MinSystem, string? Notes);

/// <summary>
/// Result of an update check. <see cref="Error"/> is a short Russian text for the user, or null.
/// When <see cref="Error"/> is set the update cannot be installed; <see cref="Manifest"/> and <see cref="IsNewer"/>
/// may still be filled (for example when the system must be updated first).
/// </summary>
public sealed record UpdateCheck(InstalledPackage Package, UpdateManifest? Manifest, bool IsNewer, string? Error);

public enum UpdateStage { Downloading, Verifying, Extracting, Switching, Done }

public sealed record UpdateProgress(UpdateStage Stage, long Done, long Total);

/// <summary>Installation failed; <see cref="Exception.Message"/> is a Russian text for the user. The current version is untouched.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
    public UpdateException(string message, Exception inner) : base(message, inner) { }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(GameManifest))]
[JsonSerializable(typeof(UpdateManifest))]
[JsonSerializable(typeof(SystemConfigDto))]
internal sealed partial class UpdateJsonContext : JsonSerializerContext
{
}

internal sealed class SystemConfigDto
{
    [JsonPropertyName("updateUrl")] public string? UpdateUrl { get; set; }
}
