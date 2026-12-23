using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>Colours of the current <see cref="Palette"/> and metrics. Native 800×480.</summary>
internal static class Theme
{
    public const int Width = 800;
    public const int Height = 480;
    public const int HintBarHeight = 44;
    public const int BodyHeight = Height - HintBarHeight;
    /// <summary>Left and right margin of the bars.</summary>
    public const int Margin = 28;
    /// <summary>Vertical centre of the title and the status.</summary>
    public const int StatusY = 26;

    /// <summary>The dark panel every screen but the main one is drawn on.</summary>
    public static readonly Rectangle Panel = new(26, 52, 748, 374);
    /// <summary>What a screen can draw in: the panel without its padding.</summary>
    public static readonly Rectangle Content = new(36, 62, 728, 354);
    public const int RowHeight = 56;

    /// <summary>
    /// Area for a <see cref="ListView"/>, under a header of the given height. It leaves room for the scroll bar and
    /// reaches the lower edge of the panel, so a list that goes on is visibly cut there.
    /// </summary>
    public static Rectangle ListArea(float header = 0) =>
        new(Content.X, Content.Y + header, Content.Width - 14, Panel.Y + Panel.Height - Content.Y - header);

    public static Palette Palette { get; private set; } = Palette.All[0];
    public static void Use(Palette p) => Palette = p;

    public static Color OnBody => Palette.OnBody;
    public static Color Ink => Palette.Ink;
    public static Color Text => Palette.Cream;
    public static Color TextDim => Palette.TextDim;
    public static Color TextFaint => Palette.TextFaint;
    public static Color Separator => Palette.Separator;
    public static Color Raised => Palette.Raised;
    public static Color Accent => Palette.Accent;
    public static Color OnAccent => Palette.OnAccent;
    public static Color OnAccentDim => Palette.OnAccentDim;

    public static readonly Color Success = new(110, 214, 140, 255);
    public static readonly Color Warning = new(255, 190, 80, 255);
    public static readonly Color Danger = new(255, 122, 108, 255);
    /// <summary>Fill of a dangerous button, under light text.</summary>
    public static readonly Color DangerFill = new(196, 48, 44, 255);
    public static readonly Color OnDanger = new(255, 246, 240, 255);
    /// <summary>Marks a game with an update: the strip of its cartridge, under light text.</summary>
    public static readonly Color UpdateFill = new(38, 124, 74, 255);
    public static readonly Color Dim = new(0, 0, 0, 150);

    // PlayStation face button colours.
    public static readonly Color PsCross = new(124, 178, 232, 255);
    public static readonly Color PsCircle = new(255, 102, 102, 255);
    public static readonly Color PsTriangle = new(64, 224, 176, 255);
    public static readonly Color PsSquare = new(232, 160, 208, 255);

    private static readonly Color[] LabelColors =
    [
        new(28, 138, 146, 255), new(47, 127, 196, 255), new(122, 79, 192, 255), new(46, 140, 98, 255),
        new(201, 116, 24, 255), new(217, 69, 43, 255), new(190, 66, 122, 255), new(84, 98, 178, 255),
    ];

    /// <summary>Colour of a game's cartridge label: always the same for the same id.</summary>
    public static Color LabelColor(string id)
    {
        uint h = 2166136261;
        foreach (char c in id) h = (h ^ c) * 16777619;
        return LabelColors[h % (uint)LabelColors.Length];
    }
}
