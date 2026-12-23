using System.Text.Json.Nodes;
using Oses.Shell.Ui;

namespace Oses.Shell.Services;

/// <summary>The chosen <see cref="Palette"/> in system.json. Only the shell uses it.</summary>
internal static class PaletteConfig
{
    private const string Key = "palette";

    public static Palette Load() => Palette.Find(RunFiles.GetSystemConfigString(Key));

    public static void Save(Palette p) => RunFiles.SetSystemConfigValue(Key, JsonValue.Create(p.Id));
}
