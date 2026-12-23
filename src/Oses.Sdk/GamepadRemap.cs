using System.Text;
using System.Text.Json;

namespace Oses.Sdk;

/// <summary>Buttons of the OSES pad, named by what is printed on the console.</summary>
public enum PadButton { Cross, Circle, Square, Triangle, Select, Start, L1, R1, L2, R2, L3, R3 }

/// <summary>
/// The system-wide button remap: for each button a game knows (named by its default physical button, e.g.
/// "the game's ✕"), the physical button that now acts as it. Always a one-to-one swap table, so every function
/// stays reachable. Stored in <c>/data/config/gamepad.json</c>:
/// <code>{ "buttons": { "cross": "circle", "circle": "cross" } }</code>
/// (only the buttons that differ are needed). The shell writes it and rebuilds the SDL mappings for SDL games
/// (<see cref="ToSdlMappings"/>); games without SDL read it with <see cref="Load"/> and ask
/// <see cref="PhysicalFor"/>.
/// </summary>
public sealed class GamepadRemap
{
    public const string FileName = "gamepad.json";

    private static readonly PadButton[] All = Enum.GetValues<PadButton>();

    /// <summary>SDL GameController names of the buttons games see (SDL uses positions: a = bottom face button).</summary>
    private static readonly Dictionary<PadButton, string> SdlNames = new()
    {
        [PadButton.Cross] = "a", [PadButton.Circle] = "b", [PadButton.Square] = "x", [PadButton.Triangle] = "y",
        [PadButton.Select] = "back", [PadButton.Start] = "start",
        [PadButton.L1] = "leftshoulder", [PadButton.R1] = "rightshoulder",
        [PadButton.L2] = "lefttrigger", [PadButton.R2] = "righttrigger",
        [PadButton.L3] = "leftstick", [PadButton.R3] = "rightstick",
    };

    private readonly PadButton[] _physical; // index: the game's button

    private GamepadRemap(PadButton[] physical) => _physical = physical;

    public static GamepadRemap Default => new(All.ToArray());

    /// <summary><c>ConfigDir/gamepad.json</c>.</summary>
    public static string DefaultPath => Path.Combine(OsesPaths.ConfigDir, FileName);

    public bool IsDefault => All.All(b => _physical[(int)b] == b);

    /// <summary>The physical button that acts as the game's <paramref name="gameButton"/>.</summary>
    public PadButton PhysicalFor(PadButton gameButton) => _physical[(int)gameButton];

    /// <summary>The game's button that the physical <paramref name="physical"/> acts as.</summary>
    public PadButton GameButtonFor(PadButton physical) => (PadButton)Array.IndexOf(_physical, physical);

    /// <summary>
    /// Makes <paramref name="physical"/> act as the game's <paramref name="gameButton"/>. The game's button that
    /// <paramref name="physical"/> did before takes over the physical button <paramref name="gameButton"/> had.
    /// </summary>
    public GamepadRemap With(PadButton gameButton, PadButton physical)
    {
        var next = (PadButton[])_physical.Clone();
        PadButton previous = next[(int)gameButton];
        int other = Array.IndexOf(next, physical);
        next[other] = previous;
        next[(int)gameButton] = physical;
        return new GamepadRemap(next);
    }

    /// <summary>Reads the remap. A missing file is the default; a broken one too, with <paramref name="error"/> set.</summary>
    public static GamepadRemap Load(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path))
            return Default;
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            error = $"{path}: {ex.Message}";
            return Default;
        }
    }

    public static GamepadRemap Load(string path) => Load(path, out _);

    public static GamepadRemap Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        PadButton[] physical = All.ToArray();
        if (doc.RootElement.TryGetProperty("buttons", out JsonElement buttons) && buttons.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in buttons.EnumerateObject())
                physical[(int)ParseButton(p.Name)] = ParseButton(p.Value.GetString() ?? "");
        }
        if (physical.Distinct().Count() != physical.Length)
            throw new FormatException("two buttons are assigned the same physical button");
        return new GamepadRemap(physical);
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartObject("buttons");
            foreach (PadButton b in All)
                w.WriteString(Name(b), Name(_physical[(int)b]));
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>Writes the remap atomically.</summary>
    public void Save(string path) => AtomicFile.WriteAllText(path, ToJson());

    /// <summary>
    /// SDL mappings with the remap applied, from the default ones (the system package's
    /// <c>share/gamecontrollerdb.txt</c>). In every mapping line that names all twelve buttons, the game's button
    /// takes the input the default line gives its physical button: with ✕ and ○ swapped, <c>a:b0,b:b1</c> becomes
    /// <c>a:b1,b:b0</c>. Inputs are copied as they are, so an axis such as L2's <c>a2</c> can drive a button (SDL
    /// presses it past half travel) and a button can drive a trigger. Other lines and comments stay.
    /// </summary>
    public string ToSdlMappings(string defaultMappings)
    {
        var sb = new StringBuilder();
        sb.Append("# Generated by the OSES shell from ").Append(FileName).Append(" and the system's default mappings; edits here are overwritten.\n");
        foreach (string raw in defaultMappings.Replace("\r\n", "\n").Split('\n'))
        {
            sb.Append(RemapLine(raw)).Append('\n');
        }
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    private string RemapLine(string line)
    {
        if (line.Length == 0 || line.StartsWith('#'))
            return line;
        string[] fields = line.Split(',');
        if (fields.Length < 3)
            return line;
        var index = new Dictionary<string, int>();
        for (int i = 2; i < fields.Length; i++)
        {
            int colon = fields[i].IndexOf(':');
            if (colon > 0)
                index[fields[i][..colon]] = i;
        }
        if (!SdlNames.Values.All(index.ContainsKey))
            return line;
        var input = SdlNames.ToDictionary(kv => kv.Key, kv => fields[index[kv.Value]][(kv.Value.Length + 1)..]);
        foreach (PadButton game in All)
            fields[index[SdlNames[game]]] = SdlNames[game] + ":" + input[_physical[(int)game]];
        return string.Join(',', fields);
    }

    public static string Name(PadButton b) => b.ToString().ToLowerInvariant();

    private static PadButton ParseButton(string name) =>
        Enum.TryParse(name, ignoreCase: true, out PadButton b) && Enum.IsDefined(b)
            ? b
            : throw new FormatException($"unknown button '{name}'");
}
