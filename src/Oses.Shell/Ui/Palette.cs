using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>
/// A ready-made colour set of the shell. Only the base colours are given, the shades (rims, slot shadow, dim text,
/// separators) are mixed from them, so a new palette is one line in <see cref="All"/>.
/// </summary>
internal sealed class Palette
{
    public readonly string Id;
    /// <summary>The console's body: gradient, text on it, rims, the engraved lettering and the speaker slots.</summary>
    public readonly Color BodyTop, BodyBottom, OnBody, BodyShadow, BodyHighlight, Engraving, SpeakerSlot;
    /// <summary>The dark panel and the hint bar with their text.</summary>
    public readonly Color Ink, Cream, TextDim, TextFaint, Separator, Raised, ScrollThumb;
    /// <summary>The selected row and the icons.</summary>
    public readonly Color Accent, OnAccent, OnAccentDim;
    public readonly Color Plastic;

    private Palette(string id, uint bodyTop, uint bodyBottom, uint onBody, uint ink, uint cream, uint accent, uint onAccent,
        float highlight = 0.35f, uint plastic = 0x35322d)
    {
        Id = id;
        (BodyTop, BodyBottom, OnBody) = (Rgb(bodyTop), Rgb(bodyBottom), Rgb(onBody));
        BodyShadow = Scale(BodyBottom, 0.70f);
        BodyHighlight = Mix(BodyTop, Color.White, highlight);
        Engraving = Scale(BodyBottom, 0.56f);
        SpeakerSlot = Scale(BodyBottom, 0.52f);
        (Ink, Cream) = (Rgb(ink), Rgb(cream));
        TextDim = Mix(Ink, Cream, 0.72f);
        TextFaint = Mix(Ink, Cream, 0.45f);
        Separator = Mix(Ink, Cream, 0.09f);
        Raised = Mix(Ink, Cream, 0.13f);
        ScrollThumb = Mix(Ink, Cream, 0.48f);
        (Accent, OnAccent) = (Rgb(accent), Rgb(onAccent));
        OnAccentDim = Mix(OnAccent, Accent, 0.2f);
        Plastic = Rgb(plastic);
    }

    /// <summary>In the order of the picker (3×3). The first one is the default.</summary>
    public static readonly Palette[] All =
    [
        new("lemon", 0xffe14a, 0xffca1c, 0x1d1a14, 0x1d1a14, 0xfff6df, 0xffd52e, 0x1d1a14),
        new("mandarin", 0xff9d4d, 0xf77b2a, 0x1f1610, 0x1f1812, 0xfff1e2, 0xff944a, 0x1f1610),
        new("watermelon", 0xd8414a, 0xbd2c3c, 0xfff1e8, 0x1e1516, 0xfff1e8, 0xf0666e, 0x1e1012),
        new("sakura", 0xffb3c8, 0xf58aa8, 0x2a1620, 0x20171b, 0xfff0f4, 0xff9dba, 0x2a1620),
        new("grape", 0x7f59c6, 0x6240a8, 0xf6f0ff, 0x19151f, 0xf4eeff, 0xb592ff, 0x1a1226),
        new("ocean", 0x3a68d4, 0x2a50bb, 0xf0f5ff, 0x131823, 0xedf3ff, 0x7ba2ff, 0x101828),
        new("mint", 0x7fe3bd, 0x4fc79b, 0x13221b, 0x141c19, 0xeefff7, 0x66d9ad, 0x10201a),
        new("retro", 0xd8d4c5, 0xbdb8a6, 0x23211c, 0x1e1d1a, 0xf6f3e8, 0xd5cfb9, 0x23211c),
        new("night", 0x3b4254, 0x2a3040, 0xe9edf6, 0x12151c, 0xe9edf6, 0xffb86b, 0x1d1610, 0.18f, 0x8b8c93),
    ];

    /// <summary>The palette with this id, or the default one for null and unknown ids.</summary>
    public static Palette Find(string? id) => Array.Find(All, p => p.Id == id) ?? All[0];

    private static Color Rgb(uint c) => new((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)255);

    public static Color Mix(Color a, Color b, float t) => new(
        (byte)MathF.Round(a.R + (b.R - a.R) * t), (byte)MathF.Round(a.G + (b.G - a.G) * t),
        (byte)MathF.Round(a.B + (b.B - a.B) * t), (byte)255);

    public static Color Scale(Color c, float k) => Mix(Color.Black, c, k);
}
