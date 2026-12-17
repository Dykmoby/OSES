using System.Runtime.InteropServices;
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

    public static readonly (GamepadButton Button, Act Action)[] Buttons = Build();

    private static (GamepadButton, Act)[] Build()
    {
        bool swap = IsDrm && DrmSwapsTriangleAndSquare;
        return
        [
            (GamepadButton.RightFaceDown, Act.Confirm),                          // ✕
            (GamepadButton.RightFaceRight, Act.Back),                            // ○
            (GamepadButton.RightFaceUp, swap ? Act.Square : Act.Triangle),       // △ (□ on DRM)
            (GamepadButton.RightFaceLeft, swap ? Act.Triangle : Act.Square),     // □ (△ on DRM)
            (GamepadButton.MiddleRight, Act.Menu),                               // Start
            (GamepadButton.MiddleLeft, Act.Select),                              // Select
            (GamepadButton.LeftTrigger1, Act.L1),
            (GamepadButton.RightTrigger1, Act.R1),
        ];
    }

    /// <summary>Raylib supports up to 4 gamepads.</summary>
    public const int MaxGamepads = 4;

    /// <summary>
    /// Gamepads to read. raylib DRM registers the PS3 pad's "… Motion Sensors" node as a separate gamepad (3 axes,
    /// index depends on readdir order): reading its axes would give phantom stick moves, so it is skipped by name.
    /// Refreshed once a second (raylib desktop has hotplug; DRM scans devices only in InitWindow).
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

    /// <summary>Left stick deflection that counts as a direction (stick range is −1…1).</summary>
    public const float StickThreshold = 0.55f;
}
