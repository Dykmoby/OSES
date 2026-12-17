using Raylib_cs;

namespace Oses.Shell.Ui;

internal readonly record struct UiFont(Font Font, int Size);

/// <summary>
/// Fira Sans (SIL OFL 1.1, assets/fonts/OFL.txt) rasterised once at start for a fixed set of codepoints:
/// Latin, Cyrillic, punctuation and a few symbols. Glyphs missing in the font (✕ ○ △ □ ✓) are drawn as shapes
/// by <see cref="Draw"/>.
/// </summary>
internal static class Fonts
{
    public static UiFont Small;     // 18, hints and secondary text
    public static UiFont Body;      // 22
    public static UiFont BodyBold;  // 22 semibold
    public static UiFont Title;     // 28 semibold
    public static UiFont Big;       // 56 semibold, only capitals and digits (tile letters, date editor)

    public static void Load()
    {
        string dir = FindFontDir();
        byte[] regular = File.ReadAllBytes(Path.Combine(dir, "FiraSans-Regular.ttf"));
        byte[] semibold = File.ReadAllBytes(Path.Combine(dir, "FiraSans-SemiBold.ttf"));
        int[] text = TextCodepoints();
        int[] big = BigCodepoints();

        Small = LoadOne(regular, 18, text);
        Body = LoadOne(regular, 22, text);
        BodyBold = LoadOne(semibold, 22, text);
        Title = LoadOne(semibold, 28, text);
        Big = LoadOne(semibold, 56, big);
    }

    public static void Unload()
    {
        foreach (UiFont f in new[] { Small, Body, BodyBold, Title, Big })
            if (f.Font.Texture.Id != 0) Raylib.UnloadFont(f.Font);
    }

    private static UiFont LoadOne(byte[] ttf, int size, int[] codepoints)
    {
        Font font = Raylib.LoadFontFromMemory(".ttf", ttf, size, codepoints, codepoints.Length);
        Raylib.SetTextureFilter(font.Texture, TextureFilter.Bilinear);
        return new UiFont(font, size);
    }

    private static string FindFontDir()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "assets", "fonts"),
            Path.Combine(baseDir, "..", "share", "fonts"),
        ];
        foreach (string c in candidates)
            if (File.Exists(Path.Combine(c, "FiraSans-Regular.ttf")))
                return c;
        throw new FileNotFoundException("FiraSans-Regular.ttf not found in " + string.Join(", ", candidates));
    }

    private static int[] TextCodepoints()
    {
        var list = new List<int>(240);
        for (int c = 0x20; c <= 0x7E; c++) list.Add(c);          // ASCII
        for (int c = 0x410; c <= 0x44F; c++) list.Add(c);        // А-я
        list.Add(0x401); list.Add(0x451);                         // Ё ё
        foreach (char c in "«»—–…•№°×←↑→↓₽·⇧⌫") list.Add(c);
        return [.. list];
    }

    private static int[] BigCodepoints()
    {
        var list = new List<int>(80);
        for (int c = '0'; c <= '9'; c++) list.Add(c);
        for (int c = 'A'; c <= 'Z'; c++) list.Add(c);
        for (int c = 0x410; c <= 0x42F; c++) list.Add(c);
        foreach (char c in "Ё:.%?") list.Add(c);
        return [.. list];
    }
}
