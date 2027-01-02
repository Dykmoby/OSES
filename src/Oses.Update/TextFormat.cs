using System.Text;

namespace Oses.Update;

public enum TextEncoding { Utf8, Utf8Mark, Utf16, Utf16BigEndian, Windows1251 }

/// <summary>How a text is written in a file, so that it can be written back the same way.</summary>
public static class TextFormat
{
    /// <summary>0x80–0xBF of CP1251; above them are А–я in order. 0x98 stands for nothing and is kept as it is.</summary>
    private const string Upper1251 =
        "ЂЃ‚ѓ„…†‡€‰Љ‹ЊЌЋЏђ‘’“”•–—\u0098™љ›њќћџ\u00A0ЎўЈ¤Ґ¦§Ё©Є«¬\u00AD®Ї°±Ііґµ¶·ё№є»јЅѕї";

    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding Utf16 = new(false, false, throwOnInvalidBytes: true), Utf16Big = new(true, false, throwOnInvalidBytes: true);

    /// <summary>UTF-16 with a mark, otherwise UTF-8, and what is not valid UTF-8 is an old Windows text (CP1251).</summary>
    /// <param name="cut">This is only the beginning of the file, maybe up to the middle of a letter.</param>
    public static TextEncoding Detect(ReadOnlySpan<byte> data, bool cut = false)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return TextEncoding.Utf16;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return TextEncoding.Utf16BigEndian;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return TextEncoding.Utf8Mark;
        try { Utf8.GetCharCount(cut ? WholeLetters(data) : data); }
        catch (DecoderFallbackException) { return TextEncoding.Windows1251; }
        return TextEncoding.Utf8;
    }

    /// <summary>Never fails: broken places become U+FFFD, and a letter cut at the end of UTF-8 is left out.</summary>
    public static string Decode(this TextEncoding encoding, ReadOnlySpan<byte> data)
    {
        switch (encoding)
        {
            case TextEncoding.Utf8: return Encoding.UTF8.GetString(WholeLetters(data));
            case TextEncoding.Utf8Mark: return Encoding.UTF8.GetString(WholeLetters(data[3..]));
            case TextEncoding.Utf16: return Encoding.Unicode.GetString(data[2..]);
            case TextEncoding.Utf16BigEndian: return Encoding.BigEndianUnicode.GetString(data[2..]);
        }
        var text = new char[data.Length];
        for (int i = 0; i < data.Length; i++)
            text[i] = data[i] switch { < 0x80 => (char)data[i], >= 0xC0 => (char)('А' + data[i] - 0xC0), _ => Upper1251[data[i] - 0x80] };
        return new string(text);
    }

    /// <summary>The bytes of a file with this text, or null when the encoding has no such letters.</summary>
    public static byte[]? Encode(this TextEncoding encoding, string text)
    {
        try
        {
            switch (encoding)
            {
                case TextEncoding.Utf8: return Utf8.GetBytes(text);
                case TextEncoding.Utf8Mark: return [0xEF, 0xBB, 0xBF, .. Utf8.GetBytes(text)];
                case TextEncoding.Utf16: return [0xFF, 0xFE, .. Utf16.GetBytes(text)];
                case TextEncoding.Utf16BigEndian: return [0xFE, 0xFF, .. Utf16Big.GetBytes(text)];
            }
        }
        catch (EncoderFallbackException) { return null; }
        var data = new byte[text.Length];
        for (int i = 0; i < data.Length; i++)
        {
            char c = text[i];
            if (c < 0x80) data[i] = (byte)c;
            else if (c is >= 'А' and <= 'я') data[i] = (byte)(c - 'А' + 0xC0);
            else if (Upper1251.IndexOf(c) is >= 0 and var at) data[i] = (byte)(0x80 + at);
            else return null;
        }
        return data;
    }

    /// <summary>Without the beginning of a UTF-8 letter whose end is missing.</summary>
    private static ReadOnlySpan<byte> WholeLetters(ReadOnlySpan<byte> data)
    {
        for (int back = 1; back <= Math.Min(3, data.Length); back++)
        {
            byte b = data[^back];
            if (b < 0x80) break;
            if (b < 0xC0) continue;
            int length = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
            return length > back ? data[..^back] : data;
        }
        return data;
    }
}
