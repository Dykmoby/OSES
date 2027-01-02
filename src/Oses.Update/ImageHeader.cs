using System.Buffers.Binary;

namespace Oses.Update;

/// <summary>
/// Size of a picture from the first bytes of its file, without decoding it: a big photo may not fit into the memory.
/// </summary>
/// <param name="Width">As the picture should be seen, after turning it.</param>
/// <param name="Orientation">EXIF: 1 — as stored; 3, 6, 8 — to be turned by 180°, 90° clockwise, 90° counter-clockwise;
/// the even ones and 5, 7 are mirrored too.</param>
/// <param name="Format">The real one, whatever the name of the file says: <c>.jpg</c>, <c>.png</c>, <c>.gif</c>, <c>.bmp</c>.</param>
/// <param name="DecodeBytes">About how much memory the decoder (stb_image) takes.</param>
public sealed record ImageHeader(int Width, int Height, int Orientation, string Format, long DecodeBytes)
{
    /// <summary>Null when it is not a PNG, JPEG, GIF or BMP, or the file is broken.</summary>
    public static ImageHeader? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Read(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static ImageHeader? Read(Stream file)
    {
        Span<byte> h = stackalloc byte[26];
        int n = file.ReadAtLeast(h, h.Length, throwOnEndOfStream: false);
        if (n < h.Length) return null;
        if (h[0] == 0x89 && h[1..4].SequenceEqual("PNG"u8))
            return Make(BinaryPrimitives.ReadInt32BigEndian(h[16..]), BinaryPrimitives.ReadInt32BigEndian(h[20..]), 1, ".png", 8);
        if (h.StartsWith("GIF8"u8))
            return Make(BinaryPrimitives.ReadUInt16LittleEndian(h[6..]), BinaryPrimitives.ReadUInt16LittleEndian(h[8..]), 1, ".gif", 8);
        if (h.StartsWith("BM"u8))
            return Make(BinaryPrimitives.ReadInt32LittleEndian(h[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(h[22..])), 1, ".bmp", 4);
        if (h[0] != 0xFF || h[1] != 0xD8) return null;
        file.Position = 2;
        return ReadJpeg(file);
    }

    private static ImageHeader? Make(int width, int height, int orientation, string format, int bytesPerPixel)
    {
        if (width <= 0 || height <= 0) return null;
        long bytes = (long)width * height * bytesPerPixel;
        return orientation >= 5 ? new(height, width, orientation, format, bytes) : new(width, height, orientation, format, bytes);
    }

    private static ImageHeader? ReadJpeg(Stream file)
    {
        int orientation = 1;
        Span<byte> size = stackalloc byte[2];
        while (true)
        {
            int b = file.ReadByte();
            if (b != 0xFF) return null;
            int marker;
            do { marker = file.ReadByte(); } while (marker == 0xFF);
            if (marker is < 0 or 0xD9 or 0xDA) return null;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue;
            if (file.ReadAtLeast(size, 2, throwOnEndOfStream: false) < 2) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(size) - 2;
            if (length < 0) return null;
            long next = file.Position + length;
            bool frame = marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);
            if (frame || marker == 0xE1)
            {
                var data = new byte[length];
                if (file.ReadAtLeast(data, length, throwOnEndOfStream: false) < length) return null;
                if (!frame) orientation = ExifOrientation(data) ?? orientation;
                else
                    return length < 5 ? null
                        : Make(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(3)), BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1)), orientation, ".jpg", marker == 0xC2 ? 12 : 6); // a progressive one keeps all coefficients
            }
            file.Position = next;
        }
    }

    private static int? ExifOrientation(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14 || !data.StartsWith("Exif\0\0"u8)) return null;
        ReadOnlySpan<byte> tiff = data[6..];
        bool little = tiff[0] == 'I';
        uint ifd = U32(tiff, 4, little);
        if (ifd > tiff.Length - 2) return null;
        int count = U16(tiff, (int)ifd, little);
        for (int i = 0; i < count; i++)
        {
            int entry = (int)ifd + 2 + i * 12;
            if (entry + 12 > tiff.Length) return null;
            if (U16(tiff, entry, little) != 0x0112) continue;
            int value = U16(tiff, entry + 8, little);
            return value is >= 1 and <= 8 ? value : null;
        }
        return null;
    }

    private static int U16(ReadOnlySpan<byte> s, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(s[at..]) : BinaryPrimitives.ReadUInt16BigEndian(s[at..]);
    private static uint U32(ReadOnlySpan<byte> s, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(s[at..]) : BinaryPrimitives.ReadUInt32BigEndian(s[at..]);
}
