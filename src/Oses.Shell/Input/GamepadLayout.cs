using System.Runtime.InteropServices;
using Oses.Sdk;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Input;

/// <summary>
/// The one place that knows how raylib's gamepad buttons correspond to the PS3-style pad of the console.
/// </summary>
internal static class GamepadLayout
{
    /// <summary>
    /// ⚠ TO CONFIRM ON HARDWARE. raylib 6.0 PLATFORM_DRM maps evdev codes with a fixed table (rcore_drm.c):
    /// BTN_X → RIGHT_FACE_LEFT, BTN_Y → RIGHT_FACE_UP. hid-sony reports △ as BTN_NORTH (= BTN_X) and □ as
    /// BTN_WEST (= BTN_Y), so on the console △ arrives as RightFaceLeft and □ as RightFaceUp.
    /// On the PC (GLFW + SDL mappings) the mapping is correct and this flag is ignored.
    /// Flip to false if the measurement on the console shows raylib gets them right.
    /// </summary>
    public const bool DrmSwapsTriangleAndSquare = true;

    /// <summary>
    /// True when the native raylib is the console's PLATFORM_DRM build (linux-arm64). OSES_SHELL_DRM=0/1 overrides.
    /// </summary>
    public static readonly bool IsDrm =
        Environment.GetEnvironmentVariable("OSES_SHELL_DRM") is { Length: > 0 } v
            ? v == "1"
            : OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>What the game's buttons do in the shell (the game's ✕ confirms wherever it is on the pad).</summary>
    private static readonly (PadButton GameButton, Act Action)[] Actions =
    [
        (PadButton.Cross, Act.Confirm),
        (PadButton.Circle, Act.Back),
        (PadButton.Triangle, Act.Triangle),
        (PadButton.Square, Act.Square),
        (PadButton.Start, Act.Menu),
        (PadButton.Select, Act.Select),
        (PadButton.L1, Act.L1),
        (PadButton.R1, Act.R1),
    ];

    /// <summary>The system button remap (<c>/data/config/gamepad.json</c>), applied to the shell's own buttons too.</summary>
    public static GamepadRemap Remap { get; private set; } = GamepadRemap.Default;

    /// <summary>Raylib button → shell action, after the remap.</summary>
    public static (GamepadButton Button, Act Action)[] Buttons { get; private set; } = Build(GamepadRemap.Default);

    /// <summary>Two buttons the text editor reads by itself, after the remap too.</summary>
    public static GamepadButton LineBreak { get; private set; } = RaylibButton(PadButton.R2);
    public static GamepadButton Erase { get; private set; } = RaylibButton(PadButton.Square);

    public static void Apply(GamepadRemap remap)
    {
        Remap = remap;
        Buttons = Build(remap);
        LineBreak = RaylibButton(remap.PhysicalFor(PadButton.R2));
        Erase = RaylibButton(remap.PhysicalFor(PadButton.Square));
    }

    /// <summary>
    /// The right stick of any pad is pushed this way. raylib DRM numbers the axes a pad has in the order of evdev (X, Y,
    /// Z, RX, RY, RZ), where Z and RZ are the triggers; a pad without analogue triggers has the stick right after the left one.
    /// </summary>
    public static bool RightStick(Act direction)
    {
        foreach (int pad in Pads)
        {
            int x = IsDrm && Raylib.GetGamepadAxisCount(pad) >= 6 ? 3 : (int)GamepadAxis.RightX;
            float v = Raylib.GetGamepadAxisMovement(pad, (GamepadAxis)(direction is Act.Up or Act.Down ? x + 1 : x));
            if (direction is Act.Up or Act.Left ? v < -StickThreshold : v > StickThreshold) return true;
        }
        return false;
    }

    private static (GamepadButton, Act)[] Build(GamepadRemap remap) =>
        [.. Actions.Select(a => (RaylibButton(remap.PhysicalFor(a.GameButton)), a.Action))];

    /// <summary>The raylib button a physical button of the pad arrives as.</summary>
    public static GamepadButton RaylibButton(PadButton physical)
    {
        bool swap = IsDrm && DrmSwapsTriangleAndSquare;
        return physical switch
        {
            PadButton.Cross => GamepadButton.RightFaceDown,
            PadButton.Circle => GamepadButton.RightFaceRight,
            PadButton.Triangle => swap ? GamepadButton.RightFaceLeft : GamepadButton.RightFaceUp,
            PadButton.Square => swap ? GamepadButton.RightFaceUp : GamepadButton.RightFaceLeft,
            PadButton.Select => GamepadButton.MiddleLeft,
            PadButton.Start => GamepadButton.MiddleRight,
            PadButton.L1 => GamepadButton.LeftTrigger1,
            PadButton.R1 => GamepadButton.RightTrigger1,
            PadButton.L2 => GamepadButton.LeftTrigger2,
            PadButton.R2 => GamepadButton.RightTrigger2,
            PadButton.L3 => GamepadButton.LeftThumb,
            _ => GamepadButton.RightThumb,
        };
    }

    /// <summary>The physical button pressed this tick on any pad, ignoring the remap (for assigning buttons).</summary>
    public static PadButton? PressedPhysical()
    {
        foreach (int pad in Pads)
            foreach (PadButton b in Enum.GetValues<PadButton>())
                if (Raylib.IsGamepadButtonPressed(pad, RaylibButton(b)))
                    return b;
        return null;
    }

    public static bool AnyButtonDown()
    {
        foreach (int pad in Pads)
            for (GamepadButton b = GamepadButton.LeftFaceUp; b <= GamepadButton.RightThumb; b++)
                if (Raylib.IsGamepadButtonDown(pad, b))
                    return true;
        return false;
    }

    public static Glyph GlyphOf(PadButton b) => b switch
    {
        PadButton.Cross => Glyph.Cross, PadButton.Circle => Glyph.Circle, PadButton.Square => Glyph.Square,
        PadButton.Triangle => Glyph.Triangle, PadButton.Select => Glyph.Select, PadButton.Start => Glyph.Start,
        PadButton.L1 => Glyph.L1, PadButton.R1 => Glyph.R1, PadButton.L2 => Glyph.L2, PadButton.R2 => Glyph.R2,
        PadButton.L3 => Glyph.L3, _ => Glyph.R3,
    };

    /// <summary>
    /// Screens name buttons by the game's button (✕ = confirm); this is the glyph of the physical button that
    /// does it now.
    /// </summary>
    public static Glyph Shown(Glyph g)
    {
        PadButton? game = g switch
        {
            Glyph.Cross => PadButton.Cross, Glyph.Circle => PadButton.Circle, Glyph.Square => PadButton.Square,
            Glyph.Triangle => PadButton.Triangle, Glyph.Select => PadButton.Select, Glyph.Start => PadButton.Start,
            Glyph.L1 => PadButton.L1, Glyph.R1 => PadButton.R1, Glyph.L2 => PadButton.L2, Glyph.R2 => PadButton.R2,
            Glyph.L3 => PadButton.L3, Glyph.R3 => PadButton.R3,
            _ => null,
        };
        return game is { } b ? GlyphOf(Remap.PhysicalFor(b)) : g;
    }

    /// <summary>Raylib supports up to 4 gamepads.</summary>
    public const int MaxGamepads = 4;

    /// <summary>
    /// Gamepads to read. raylib DRM registers the PS3 pad's "… Motion Sensors" node as a separate gamepad (3 axes,
    /// index depends on readdir order): reading its axes would give phantom stick moves, so it is skipped by name (the
    /// console's patched build does not open it at all). Refreshed once a second.
    /// </summary>
    public static IReadOnlyList<int> Pads => _pads;
    private static int[] _pads = [];
    private static double _padsCheckedAt = double.NegativeInfinity;

    public static void RefreshPads(double now)
    {
        if (now - _padsCheckedAt < 1) return;
        _padsCheckedAt = now;
        var list = new List<int>(2);
        for (int i = 0; i < MaxGamepads; i++)
        {
            if (!Raylib.IsGamepadAvailable(i)) continue;
            string name = Raylib.GetGamepadName_(i);
            if (name.Contains("Motion Sensors", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(i);
        }
        _pads = [.. list];
    }

    /// <summary>Opens the input devices that exist now. False if this raylib cannot (the console's has a patch for it).</summary>
    public static bool RescanDevices()
    {
        try { OsesRescanInput(); }
        catch (EntryPointNotFoundException) { return false; }
        _padsCheckedAt = double.NegativeInfinity;
        return true;
    }

    [DllImport("raylib", CallingConvention = CallingConvention.Cdecl)]
    private static extern void OsesRescanInput();

    /// <summary>Left stick deflection that counts as a direction (stick range is −1…1).</summary>
    public const float StickThreshold = 0.55f;
}
