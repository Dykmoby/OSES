using System.Reflection;
using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>Order of the cells in atlas.png, see tools/UiAtlas/build.mjs.</summary>
internal enum Icon
{
    Wifi, Zone, Clock, Volume, Saver, Palette, Pad, Update, About, Power,
    WifiDot, Wifi1, Wifi2, Wifi3, WifiOff, Lock, Check, Chevron, ArrowUp, ArrowRight, Shift, Backspace,
    PsCross, PsCircle, PsTriangle, PsSquare, Saves, Bluetooth, Play, Pause, Next, Previous,
    Folder = 48, File, FileText, FileImage, FileZip, More, Copy, Move, Rename, Trash, FolderNew, Chip, MarkAll, Usb, Eject,
    FileMusic,
}

/// <summary>White shapes from the embedded atlas.png, tinted when drawn. Always at 1:1 on whole pixels.</summary>
internal static class Icons
{
    private const int Cell = 32, Columns = 8;
    public const int LogoWidth = 86, LogoHeight = 24;
    private static readonly Rectangle LogoCell = new(0, 128, LogoWidth, LogoHeight);
    private static readonly Rectangle SpeakerCell = new(96, 128, 64, 64);
    private static Texture2D _atlas;

    public static void Load()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("atlas.png")
            ?? throw new InvalidOperationException("atlas.png is not embedded");
        var png = new byte[s.Length];
        s.ReadExactly(png);
        Image image = Raylib.LoadImageFromMemory(".png", png);
        _atlas = Raylib.LoadTextureFromImage(image);
        Raylib.UnloadImage(image);
        Raylib.SetTextureWrap(_atlas, TextureWrap.Clamp);
    }

    public static void Unload()
    {
        if (_atlas.Id != 0) Raylib.UnloadTexture(_atlas);
    }

    public static void Draw(Icon icon, float cx, float cy, Color c) =>
        Part(new Rectangle((int)icon % Columns * Cell, (int)icon / Columns * Cell, Cell, Cell), cx - Cell / 2, cy - Cell / 2, c);

    /// <summary>The OSES lettering; <paramref name="x"/>, <paramref name="y"/> are its top left corner.</summary>
    public static void Logo(float x, float y, Color c) => Part(LogoCell, x, y, c);

    /// <summary>Speaker slots, 64×64.</summary>
    public static void Speaker(float cx, float cy, Color c) => Part(SpeakerCell, cx - 32, cy - 32, c);

    /// <summary>A large folder. 128, 96 and 84 px are ready in the atlas, other sizes are scaled.</summary>
    public static void Folder(float cx, float cy, float size, Color c)
    {
        Rectangle source = size switch { 96 => new(128, 256, 96, 96), 84 => new(128, 352, 84, 84), _ => new(0, 256, 128, 128) };
        if (source.Width == size) Part(source, cx - size / 2, cy - size / 2, c);
        else Raylib.DrawTexturePro(_atlas, source, new Rectangle(MathF.Round(cx - size / 2), MathF.Round(cy - size / 2), size, size), default, 0, c);
    }

    private static void Part(Rectangle source, float x, float y, Color c) =>
        Raylib.DrawTextureRec(_atlas, source, new(MathF.Round(x), MathF.Round(y)), c);
}
