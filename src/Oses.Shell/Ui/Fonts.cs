using Raylib_cs;

namespace Oses.Shell.Ui;

internal readonly record struct UiFont(Font Font, int Size);

/// <summary>
/// Rubik for text and Russo One for titles (SIL OFL 1.1, assets/fonts/OFL.txt), rasterised once at start for a fixed
/// set of codepoints. Arrows, ✓ and the like are not in these fonts: they are icons (<see cref="Icons"/>).
/// raylib's size is the line height, about 1.2 of the CSS size.
/// </summary>
internal static class Fonts
{
    public static UiFont Pill;      // 17 semibold, only the names of buttons (START, L1)
    public static UiFont Small;     // 22, hints, notes and long texts
    public static UiFont SmallBold; // 22 semibold
    public static UiFont Body;      // 26, values
    public static UiFont BodyBold;  // 30 semibold, rows of lists
    public static UiFont Clock;     // 29 Russo One, only digits
    public static UiFont Title;     // 34 Russo One
    public static UiFont Name;      // 50 Russo One, the game's name
    public static UiFont Big;       // 68 Russo One, only capitals and digits (letter of a game without an icon, date editor)

    private static UiFont[] All => [Pill, Small, SmallBold, Body, BodyBold, Clock, Title, Name, Big];

    public static void Load()
    {
        string dir = FindFontDir();
        byte[] medium = File.ReadAllBytes(Path.Combine(dir, "Rubik-Medium.ttf"));
        byte[] semibold = File.ReadAllBytes(Path.Combine(dir, "Rubik-SemiBold.ttf"));
        byte[] russo = File.ReadAllBytes(Path.Combine(dir, "RussoOne-Regular.ttf"));
        int[] text = TextCodepoints();

        Pill = LoadOne(semibold, 17, Codepoints("STARELC123"));
        Small = LoadOne(medium, 22, text);
        SmallBold = LoadOne(semibold, 22, text);
        Body = LoadOne(medium, 26, text);
        BodyBold = LoadOne(semibold, 30, text);
        Clock = LoadOne(russo, 29, Codepoints("0123456789:"));
        Title = LoadOne(russo, 34, text);
        Name = LoadOne(russo, 50, text);
        Big = LoadOne(russo, 68, BigCodepoints());
    }

    public static void Unload()
    {
        foreach (UiFont f in All)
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
            if (File.Exists(Path.Combine(c, "Rubik-Medium.ttf")))
                return c;
        throw new FileNotFoundException("Rubik-Medium.ttf not found in " + string.Join(", ", candidates));
    }

    private static int[] Codepoints(string s) => [.. s.Select(c => (int)c)];

    /// <summary>Letters of the text fonts; the others are drawn as «?».</summary>
    public static IEnumerable<char> TextChars => TextCodepoints().Select(c => (char)c);

    private static int[] TextCodepoints()
    {
        var list = new List<int>(240);
        for (int c = 0x20; c <= 0x7E; c++) list.Add(c);          // ASCII
        for (int c = 0x410; c <= 0x44F; c++) list.Add(c);        // А-я
        list.Add(0x401); list.Add(0x451);                         // Ё ё
        foreach (char c in "«»—–…•№°×·−") list.Add(c);
        return [.. list];
    }

    private static int[] BigCodepoints()
    {
        var list = new List<int>(80);
        for (int c = '0'; c <= '9'; c++) list.Add(c);
        for (int c = 'A'; c <= 'Z'; c++) list.Add(c);
        for (int c = 0x410; c <= 0x42F; c++) list.Add(c);
        foreach (char c in "Ё:.?") list.Add(c);
        return [.. list];
    }
}
