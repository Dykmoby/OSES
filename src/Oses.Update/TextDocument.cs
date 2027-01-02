using System.Text;

namespace Oses.Update;

/// <param name="Column">In front of this character of the line.</param>
public readonly record struct TextPlace(int Line, int Column) : IComparable<TextPlace>
{
    public int CompareTo(TextPlace other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
}

/// <summary>
/// A text file being edited. The encoding and the line breaks, each of its own line, stay as they were in the file, so
/// what was not touched is written back byte for byte.
/// </summary>
public sealed class TextDocument
{
    private const int MaxUndo = 50;

    private readonly record struct Line(string Text, string End);

    /// <summary>What can be undone in one step: at this place one text, as it is in the file, became another.</summary>
    private sealed class Edit
    {
        public TextPlace From;
        public string Removed = "", Inserted = "";
        public int StateBefore;
    }

    private readonly TextEncoding _encoding;
    private readonly string _newLine;
    private readonly List<Line> _lines;
    private int _size;
    private readonly List<Edit> _undo = [];
    /// <summary>The next edit does not join the last one.</summary>
    private bool _sealed = true;
    /// <summary>Every edit gives the text a new number, undoing it brings the old one back.</summary>
    private int _state, _lastState, _savedState;

    /// <summary>It is not as <see cref="MarkSaved"/> has last seen it.</summary>
    public bool IsChanged => _state != _savedState;
    public bool IsEmpty => _lines.Count == 1 && _lines[0].Text.Length == 0;
    public bool CanUndo => _undo.Count > 0;

    public int LineCount => _lines.Count;
    public string this[int line] => _lines[line].Text;
    public TextPlace End => new(_lines.Count - 1, _lines[^1].Text.Length);

    public TextDocument(ReadOnlySpan<byte> data)
    {
        _encoding = TextFormat.Detect(data);
        _lines = Split(_encoding.Decode(data));
        _size = data.Length;
        // As most of the file has it; a new file gets what Linux uses.
        _newLine = _lines.Where(l => l.End.Length > 0).GroupBy(l => l.End).MaxBy(g => g.Count())?.Key ?? "\n";
    }

    /// <summary>The file as a whole, or an exception with a text for the user.</summary>
    public static TextDocument Open(string path)
    {
        byte[] data;
        bool cut;
        try { data = TextFile.ReadBytes(path, out cut); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new FileStoreException("не удалось открыть файл", ex); }
        if (cut) throw new FileStoreException($"файл больше {TextFile.MaxBytes / 1024} КБ, здесь его можно только читать");
        var document = new TextDocument(data);
        if (document.ToBytes() is not { } same || !same.AsSpan().SequenceEqual(data))
            throw new FileStoreException("в файле есть испорченные места, после правки они бы изменились. Его можно только читать");
        return document;
    }

    /// <summary>Null when something in it cannot be written in the encoding of the file.</summary>
    public byte[]? ToBytes()
    {
        var text = new StringBuilder(_size);
        foreach (Line line in _lines) text.Append(line.Text).Append(line.End);
        return _encoding.Encode(text.ToString());
    }

    public void MarkSaved()
    {
        _savedState = _state;
        Seal();
    }

    /// <summary>What is typed or erased next is undone apart from what was before: the cursor has moved, or time has passed.</summary>
    public void Seal() => _sealed = true;

    /// <summary>Whether the encoding of the file has these letters.</summary>
    public bool CanHold(string text) => _encoding.Encode(text) != null;

    /// <param name="text">A line break in it is «\n».</param>
    /// <returns>The place after it, or null when the file would become too large to be opened again or its encoding has no such letters.</returns>
    public TextPlace? Insert(TextPlace at, string text)
    {
        string inFile = text.Replace("\n", _newLine);
        if (SizeOf(inFile) is not { } size || _size + size > TextFile.MaxBytes) return null;
        TextPlace end = Splice(at, at, inFile);
        _size += size;
        bool breaks = text.Contains('\n');
        if (_sealed || breaks || _undo is not [.., { Inserted.Length: > 0 }]) Remember(at);
        _undo[^1].Inserted += inFile;
        _sealed = breaks;
        _state = ++_lastState;
        return end;
    }

    /// <summary>Removes the letter or the line break before this place. Returns where it was.</summary>
    public TextPlace Backspace(TextPlace at)
    {
        TextPlace from = Before(at);
        if (from == at) return at;
        string removed = from.Line == at.Line ? _lines[from.Line].Text[from.Column..at.Column] : _lines[from.Line].End;
        Splice(from, at, "");
        _size -= SizeOf(removed) ?? 0;
        if (_sealed || _undo is not [.., { Removed.Length: > 0 }]) Remember(at);
        Edit edit = _undo[^1];
        edit.From = from;
        edit.Removed = removed + edit.Removed;
        _sealed = false;
        _state = ++_lastState;
        return from;
    }

    /// <summary>Takes the last edit back. Returns from where to where the text has changed, or null when there is none.</summary>
    public (TextPlace From, TextPlace To)? Undo()
    {
        if (_undo.Count == 0) return null;
        Edit edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        TextPlace to = Splice(edit.From, EndOf(Split(edit.Inserted), edit.From), edit.Removed);
        _size += (SizeOf(edit.Removed) ?? 0) - (SizeOf(edit.Inserted) ?? 0);
        _state = edit.StateBefore;
        _sealed = true;
        return (edit.From, to);
    }

    private void Remember(TextPlace at)
    {
        if (_undo.Count == MaxUndo) _undo.RemoveAt(0);
        _undo.Add(new Edit { From = at, StateBefore = _state });
    }

    /// <summary>Puts a text, with line breaks as they are in the file, in place of another. Returns where it ends.</summary>
    private TextPlace Splice(TextPlace from, TextPlace to, string text)
    {
        List<Line> added = Split(text);
        TextPlace end = EndOf(added, from);
        Line last = _lines[to.Line];
        string head = _lines[from.Line].Text[..from.Column], tail = last.Text[to.Column..];
        added[0] = added[0] with { Text = head + added[0].Text };
        added[^1] = new Line(added[^1].Text + tail, last.End);
        _lines[from.Line] = added[0];
        _lines.RemoveRange(from.Line + 1, to.Line - from.Line);
        _lines.InsertRange(from.Line + 1, added.Skip(1));
        return end;
    }

    private static TextPlace EndOf(List<Line> text, TextPlace from) =>
        new(from.Line + text.Count - 1, text[^1].Text.Length + (text.Count == 1 ? from.Column : 0));

    /// <summary>One letter back, through the line break too. A letter may take two characters.</summary>
    public TextPlace Before(TextPlace at)
    {
        if (at.Column == 0) return at.Line == 0 ? at : new TextPlace(at.Line - 1, _lines[at.Line - 1].Text.Length);
        string text = _lines[at.Line].Text;
        bool pair = at.Column > 1 && char.IsSurrogatePair(text[at.Column - 2], text[at.Column - 1]);
        return at with { Column = at.Column - (pair ? 2 : 1) };
    }

    public TextPlace After(TextPlace at)
    {
        string text = _lines[at.Line].Text;
        if (at.Column == text.Length) return at.Line == _lines.Count - 1 ? at : new TextPlace(at.Line + 1, 0);
        bool pair = at.Column + 1 < text.Length && char.IsSurrogatePair(text[at.Column], text[at.Column + 1]);
        return at with { Column = at.Column + (pair ? 2 : 1) };
    }

    private int? SizeOf(string text) => _encoding.Encode(text)?.Length - _encoding.Encode("")!.Length;

    private static List<Line> Split(string text)
    {
        var lines = new List<Line>();
        int start = 0;
        for (int i = text.AsSpan().IndexOfAny('\r', '\n'); i >= 0;)
        {
            int length = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            lines.Add(new Line(text[start..i], length == 2 ? "\r\n" : text[i] == '\r' ? "\r" : "\n"));
            start = i + length;
            int next = text.AsSpan(start).IndexOfAny('\r', '\n');
            i = next < 0 ? -1 : start + next;
        }
        lines.Add(new Line(text[start..], ""));
        return lines;
    }
}
