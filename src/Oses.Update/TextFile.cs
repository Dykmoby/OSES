using System.Text;

namespace Oses.Update;

/// <summary>The beginning of a text file for the viewer.</summary>
/// <param name="IsCut">The file goes on.</param>
public sealed record TextFile(string Text, bool IsCut)
{
    public const int MaxBytes = 256 * 1024;

    public static TextFile Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var data = new byte[MaxBytes + 1];
        int n = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        bool cut = n > MaxBytes;
        string text = Decode(data.AsSpan(0, Math.Min(n, MaxBytes)), cut);
        return new TextFile(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    "), cut);
    }

    /// <summary>UTF-16 with a mark, otherwise UTF-8, and what is not valid UTF-8 is an old Windows text (CP1251).</summary>
    private static string Decode(ReadOnlySpan<byte> data, bool cut)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(data[2..]);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data[2..]);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) data = data[3..];
        ReadOnlySpan<byte> whole = data;
        // The cut may go through the middle of a letter.
        for (int i = 0; cut && i < 3 && whole.Length > 0 && whole[^1] >= 0x80; i++)
        {
            bool first = whole[^1] >= 0xC0;
            whole = whole[..^1];
            if (first) break;
        }
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(whole); }
        catch (DecoderFallbackException) { }

        var text = new StringBuilder(data.Length);
        foreach (byte b in data)
            text.Append(b switch
            {
                < 0x80 => (char)b,
                >= 0xC0 => (char)(0x410 + b - 0xC0),
                0xA8 => 'Ё', 0xB8 => 'ё', 0xB9 => '№', 0xAB => '«', 0xBB => '»', 0x96 => '–', 0x97 => '—', 0x85 => '…',
                0xA0 => ' ', 0x93 or 0x94 => '"', 0x91 or 0x92 => '\'', 0xB0 => '°', 0x95 => '•',
                _ => '?',
            });
        return text.ToString();
    }
}
