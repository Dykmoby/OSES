using System.Text;

namespace Oses.Update.Tests;

public class TextDocumentTests
{
    private static readonly byte[] Utf8Mark = [0xEF, 0xBB, 0xBF];

    private static string Lines(TextDocument d) => string.Join("|", Enumerable.Range(0, d.LineCount).Select(i => d[i]));

    private static TextDocument Of(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void WhatWasNotTouchedStaysByteForByte()
    {
        byte[] every = [.. Enumerable.Range(0, 256).Select(i => (byte)i)]; // not UTF-8, so CP1251, which has a letter for each
        byte[][] files =
        [
            [], "one"u8.ToArray(), "a\r\nb\nc\rd\n\n"u8.ToArray(), "\tтаб\0"u8.ToArray(), every, [.. Utf8Mark, .. "Ёж\r\n"u8],
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Ёж\r\n🦔")], [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("Ёж")],
        ];
        foreach (byte[] file in files)
        {
            var d = new TextDocument(file);
            Assert.Equal(file, d.ToBytes());
            Assert.False(d.IsChanged);

            TextPlace after = d.Insert(d.End, "я")!.Value;
            Assert.True(d.IsChanged);
            Assert.NotEqual(file, d.ToBytes());
            d.Backspace(after);
            Assert.Equal(file, d.ToBytes());
        }
    }

    [Fact]
    public void EditsKeepTheEncodingAndTheLineBreaks()
    {
        var old = new TextDocument([0xCF, 0xF0, (byte)'\r', (byte)'\n', 0xB8]); // «Пр», «ё» in CP1251
        TextPlace p = old.Insert(new(0, 2), "и\nвет")!.Value;
        Assert.Equal(new TextPlace(1, 3), p);
        Assert.Equal("При|вет|ё", Lines(old));
        Assert.Equal([0xCF, 0xF0, 0xE8, 13, 10, 0xE2, 0xE5, 0xF2, 13, 10, 0xB8], old.ToBytes());
        Assert.Null(old.Insert(p, "🦔")); // CP1251 has none
        Assert.Equal("При|вет|ё", Lines(old));

        TextDocument mixed = Of("a\nb\r\nc\r\nd");
        mixed.Insert(new(0, 0), "\n");
        Assert.Equal("\r\na\nb\r\nc\r\nd", Encoding.UTF8.GetString(mixed.ToBytes()!));
        mixed.Backspace(new(2, 0));
        Assert.Equal("\r\nab\r\nc\r\nd", Encoding.UTF8.GetString(mixed.ToBytes()!));
    }

    [Fact]
    public void MovesAndErasesByLetters()
    {
        TextDocument d = Of("a🦔\nб");
        Assert.Equal(new TextPlace(0, 3), d.After(new(0, 1)));
        Assert.Equal(new TextPlace(0, 1), d.Before(new(0, 3)));
        Assert.Equal(new TextPlace(1, 0), d.After(new(0, 3)));
        Assert.Equal(new TextPlace(0, 3), d.Before(new(1, 0)));
        Assert.Equal(new TextPlace(0, 0), d.Before(new(0, 0)));
        Assert.Equal(d.End, d.After(d.End));

        Assert.Equal(new TextPlace(0, 0), d.Backspace(new(0, 0)));
        Assert.False(d.IsChanged);
        Assert.Equal(new TextPlace(0, 3), d.Backspace(new(1, 0)));
        Assert.Equal("a🦔б", Lines(d));
        Assert.Equal(new TextPlace(0, 1), d.Backspace(new(0, 3)));
        Assert.Equal("aб", Lines(d));
        d.MarkSaved();
        Assert.False(d.IsChanged);
    }

    [Fact]
    public void UndoesInSteps()
    {
        TextDocument d = Of("раз\r\nдва");
        string File() => Encoding.UTF8.GetString(d.ToBytes()!);
        TextPlace at = d.Insert(new(0, 3), "!")!.Value;
        at = d.Insert(at, "?")!.Value;
        at = d.Insert(at, "\n")!.Value;
        at = d.Insert(at, "х")!.Value;
        d.MarkSaved();
        for (int i = 0; i < 5; i++) at = d.Backspace(at);
        Assert.Equal("ра\r\nдва", File());

        Assert.Equal((new(0, 2), new(1, 1)), d.Undo());
        Assert.Equal("раз!?\r\nх\r\nдва", File());
        Assert.False(d.IsChanged); // as it was saved
        d.Undo();
        Assert.True(d.IsChanged);
        Assert.Equal((new(0, 5), new(0, 5)), d.Undo()); // the line break by itself
        Assert.Equal("раз!?\r\nдва", File());
        d.Undo();
        Assert.Equal("раз\r\nдва", File());
        Assert.Null(d.Undo());

        at = d.Insert(new(0, 0), "a")!.Value;
        d.Seal();
        d.Insert(at, "b");
        d.Undo();
        Assert.Equal("aраз\r\nдва", File());
    }

    [Fact]
    public void UndoneToTheEndItIsTheSameFile()
    {
        var random = new Random(2);
        byte[] file = "один\r\n🦔 два\nтри\n\n"u8.ToArray();
        for (int round = 0; round < 200; round++)
        {
            var d = new TextDocument(file);
            TextPlace at = default;
            for (int i = 0; i < 45; i++)
            {
                int what = random.Next(4);
                if (what == 0) { at = new(random.Next(d.LineCount), 0); d.Seal(); }
                else if (what == 1) at = d.Insert(at, "я\n🦔a"[random.Next(2)..][..1])!.Value;
                else at = d.Backspace(at);
            }
            while (d.Undo() != null) { }
            Assert.Equal(file, d.ToBytes());
            Assert.False(d.IsChanged);
        }
    }

    [Fact]
    public void OpensOnlyWhatItCanWriteBack()
    {
        using var data = new TempData();
        string path = Path.Combine(data.Dir, "t.txt");
        string? Problem(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            try { TextDocument.Open(path); return null; }
            catch (FileStoreException ex) { return ex.Message; }
        }
        Assert.Null(Problem(new byte[TextFile.MaxBytes]));
        Assert.Contains("256 КБ", Problem(new byte[TextFile.MaxBytes + 1]));
        Assert.Contains("испорчен", Problem([0xFF, 0xFE, 1])); // half a letter
        Assert.Contains("испорчен", Problem([0xFF, 0xFE, 0x00, 0xD8, 0x41, 0x00])); // half a pair
        Assert.Contains("испорчен", Problem([.. Utf8Mark, 0xC0]));
        Assert.Throws<FileStoreException>(() => TextDocument.Open(Path.Combine(data.Dir, "none")));

        // It does not grow so large that it could not be opened again.
        var full = new TextDocument(new byte[TextFile.MaxBytes - 1]);
        Assert.Null(full.Insert(new(0, 0), "я"));
        Assert.NotNull(full.Insert(new(0, 0), "z"));
        Assert.Null(full.Insert(new(0, 0), "z"));
        full.Backspace(new(0, 1));
        Assert.NotNull(full.Insert(new(0, 0), "z"));
    }

    [Fact]
    public void ShowsWhatTheFontsHave() =>
        Assert.Equal("\"а\" 'b' - ?\n", TextFile.Shown("“а”\u00A0‘b’ \u2011 \0\n"));
}
