using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>Colours and metrics. Native 800×480, dark, high contrast.</summary>
internal static class Theme
{
    public const int Width = 800;
    public const int Height = 480;
    public const int StatusBarHeight = 48;
    public const int HintBarHeight = 44;
    public const int Margin = 24;
    public static int ContentTop => StatusBarHeight + 8;
    public static int ContentBottom => Height - HintBarHeight - 4;

    public static readonly Color Background = new(14, 17, 22, 255);
    public static readonly Color BarBackground = new(22, 27, 34, 255);
    public static readonly Color Panel = new(28, 34, 43, 255);
    public static readonly Color PanelHover = new(36, 44, 56, 255);
    public static readonly Color Separator = new(48, 56, 68, 255);
    public static readonly Color Accent = new(64, 140, 255, 255);
    public static readonly Color AccentDim = new(34, 72, 130, 255);
    public static readonly Color Text = new(240, 243, 247, 255);
    public static readonly Color TextDim = new(150, 160, 172, 255);
    public static readonly Color TextFaint = new(100, 110, 122, 255);
    public static readonly Color Success = new(76, 211, 138, 255);
    public static readonly Color Warning = new(255, 184, 48, 255);
    public static readonly Color Danger = new(255, 96, 96, 255);
    public static readonly Color Dim = new(0, 0, 0, 170);

    // PlayStation face button colours.
    public static readonly Color PsCross = new(124, 178, 232, 255);
    public static readonly Color PsCircle = new(255, 102, 102, 255);
    public static readonly Color PsTriangle = new(64, 224, 176, 255);
    public static readonly Color PsSquare = new(232, 160, 208, 255);
    public static readonly Color PsButtonFill = new(44, 50, 60, 255);

    /// <summary>Stable tile colour for a game without an icon.</summary>
    public static Color TileColor(string id)
    {
        uint h = 2166136261;
        foreach (char c in id) h = (h ^ c) * 16777619;
        Color[] palette =
        [
            new(196, 84, 70, 255), new(70, 140, 196, 255), new(90, 160, 90, 255), new(170, 110, 200, 255),
            new(210, 150, 60, 255), new(60, 170, 170, 255), new(200, 90, 140, 255), new(120, 130, 210, 255),
        ];
        return palette[h % (uint)palette.Length];
    }
}
