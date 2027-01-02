using System.Text;

namespace Oses.Update.Tests;

public class FilePreviewTests
{
    private static (int, int, int, string, long)? Header(params byte[] data) =>
        ImageHeader.Read(new MemoryStream([.. data, .. new byte[32]])) is { } h ? (h.Width, h.Height, h.Orientation, h.Format, h.DecodeBytes) : null;

    /// <summary>A JPEG with an EXIF block (its orientation) before the frame header, 4000×3000.</summary>
    private static byte[] Jpeg(byte orientation, bool little)
    {
        byte[] tiff = little
            ? [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0]
            : [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0];
        byte[] exif = [.. "Exif\0\0"u8, .. tiff];
        return [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, 0xFF, 0xC4, 0, 3, 7, 0xFF, 0xC2, 0, 11, 8, 0x0B, 0xB8, 0x0F, 0xA0, 1, 1, 0x11, 0];
    }

    [Fact]
    public void ReadsTheSizeOfAPicture()
    {
        Assert.Equal((4000, 3000, 1, ".jpg", 144_000_000), Header(Jpeg(1, little: true)));
        Assert.Equal((3000, 4000, 6, ".jpg", 144_000_000), Header(Jpeg(6, little: true)));
        Assert.Equal((3000, 4000, 8, ".jpg", 144_000_000), Header(Jpeg(8, little: false)));
        Assert.Equal((640, 480, 1, ".png", 2_457_600), Header([0x89, .. "PNG\r\n\x1a\n"u8, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 2, 0x80, 0, 0, 1, 0xE0]));
        Assert.Equal((320, 200, 1, ".gif", 512_000), Header([.. "GIF89a"u8, 0x40, 1, 200, 0]));
        Assert.Null(Header(0xFF, 0xD8, 0xFF, 0xD9));
        Assert.Null(Header("not a picture at all"u8.ToArray()));
        Assert.Null(ImageHeader.Read(new MemoryStream([0xFF, 0xD8])));
    }

    [Fact]
    public void ReadsTextsOfAnyAge()
    {
        using var data = new TempData();
        string path = Path.Combine(data.Dir, "t.txt");
        (string, bool) Read(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            TextFile t = TextFile.Read(path);
            return (t.Text, t.IsCut);
        }
        Assert.Equal(("Привет\nмир", false), Read(Encoding.UTF8.GetBytes("Привет\r\nмир")));
        Assert.Equal(("Ёж", false), Read([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Ёж")]));
        Assert.Equal(("Ёж", false), Read([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Ёж")]));
        Assert.Equal(("Привет, ё — №1", false), Read([0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2, (byte)',', 32, 0xB8, 32, 0x97, 32, 0xB9, (byte)'1']));

        // An odd byte first: the limit falls into the middle of a letter.
        (string text, bool cut) = Read(Encoding.UTF8.GetBytes("." + new string('я', TextFile.MaxBytes)));
        Assert.True(cut);
        Assert.Equal("." + new string('я', TextFile.MaxBytes / 2 - 1), text);
    }
}
