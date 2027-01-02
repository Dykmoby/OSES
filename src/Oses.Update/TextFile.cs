namespace Oses.Update;

/// <summary>The beginning of a text file for the viewer.</summary>
/// <param name="IsCut">The file goes on.</param>
public sealed record TextFile(string Text, bool IsCut)
{
    public const int MaxBytes = 256 * 1024;

    public static TextFile Read(string path)
    {
        byte[] data = ReadBytes(path, out bool cut);
        string text = TextFormat.Detect(data, cut).Decode(data);
        return new TextFile(Shown(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ")), cut);
    }

    internal static byte[] ReadBytes(string path, out bool cut)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var data = new byte[MaxBytes + 1];
        int n = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        cut = n > MaxBytes;
        return data[..Math.Min(n, MaxBytes)];
    }

    /// <summary>
    /// The text as the fonts of the shell can draw it, character for character: curly quotes become straight ones, and
    /// what would end a line or the whole string becomes «?».
    /// </summary>
    public static string Shown(string text) => string.Create(text.Length, text, static (to, from) =>
    {
        for (int i = 0; i < from.Length; i++) to[i] = Shown(from[i]);
    });

    public static char Shown(char c) => c switch
    {
        '\n' or '\t' => c,
        '“' or '”' or '„' => '"',
        '‘' or '’' or '‚' => '\'',
        '\u00A0' or '\u202F' or '\u2009' => ' ',
        '\u2011' => '-',
        _ => char.IsControl(c) ? '?' : c,
    };
}
