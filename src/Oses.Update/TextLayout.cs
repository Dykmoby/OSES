namespace Oses.Update;

/// <summary>
/// The rows a <see cref="TextDocument"/> takes on the screen: long lines are wrapped at words, which changes nothing in
/// the file. After an edit only the lines it touched are measured again.
/// </summary>
public sealed class TextLayout
{
    private static readonly int[] OneRow = [0];

    private readonly TextDocument _text;
    private readonly float _width;
    private readonly Func<char, float> _measure;
    /// <summary>For every line, where its rows begin.</summary>
    private readonly List<int[]> _rows = [];

    public int RowCount { get; private set; }

    /// <param name="measure">Width of a character on the screen; of a pair the first one has it all, the second has 0.</param>
    public TextLayout(TextDocument text, float width, Func<char, float> measure)
    {
        (_text, _width, _measure) = (text, width, measure);
        for (int i = 0; i < text.LineCount; i++) _rows.Add(Wrap(text[i]));
        RowCount = _rows.Sum(r => r.Length);
    }

    /// <summary>The text has changed from this line on, and its number of lines may have too.</summary>
    /// <param name="last">The last changed line, as they are counted now.</param>
    public void Update(int first, int last)
    {
        int old = last - first + 1 - (_text.LineCount - _rows.Count);
        for (int i = first; i < first + old; i++) RowCount -= _rows[i].Length;
        _rows.RemoveRange(first, old);
        var rows = new int[last - first + 1][];
        for (int i = 0; i < rows.Length; i++) RowCount += (rows[i] = Wrap(_text[first + i])).Length;
        _rows.InsertRange(first, rows);
    }

    /// <summary>What a row shows: characters from Start to End of the line.</summary>
    public (int Line, int Start, int End) Row(int row)
    {
        int line = 0;
        while (row >= _rows[line].Length) row -= _rows[line++].Length;
        int[] starts = _rows[line];
        return (line, starts[row], row + 1 < starts.Length ? starts[row + 1] : _text[line].Length);
    }

    /// <summary>A place where a line is wrapped belongs to the lower row.</summary>
    public (int Row, float X) Find(TextPlace at)
    {
        int row = 0;
        for (int i = 0; i < at.Line; i++) row += _rows[i].Length;
        int[] starts = _rows[at.Line];
        int inside = starts.Length - 1;
        while (starts[inside] > at.Column) inside--;
        string text = _text[at.Line];
        float x = 0;
        for (int i = starts[inside]; i < at.Column; i++) x += _measure(text[i]);
        return (row + inside, MathF.Min(x, _width)); // spaces at the end of a row may stand out
    }

    /// <summary>The place in this row nearest to <paramref name="x"/>.</summary>
    public TextPlace Nearest(int row, float x)
    {
        (int line, int start, int end) = Row(Math.Clamp(row, 0, RowCount - 1));
        string text = _text[line];
        // The place after the last character of a wrapped row is the beginning of the next one.
        var last = new TextPlace(line, end);
        if (end < text.Length) last = _text.Before(last);
        var at = new TextPlace(line, start);
        float left = 0;
        while (at.CompareTo(last) < 0)
        {
            TextPlace next = _text.After(at);
            float w = 0;
            for (int i = at.Column; i < next.Column; i++) w += _measure(text[i]);
            if (left + w / 2 > x) break;
            left += w;
            at = next;
        }
        return at;
    }

    private int[] Wrap(string line)
    {
        List<int>? starts = null;
        int start = 0, word = 0; // the beginning of the row and of the last word in it
        float width = 0, beforeWord = 0;
        for (int i = 0; i < line.Length; i++)
        {
            float w = _measure(line[i]);
            bool space = line[i] is ' ' or '\t';
            if (width + w > _width && !space && i > start)
            {
                bool atWord = word > start;
                (starts ??= [0]).Add(start = atWord ? word : i);
                width = atWord ? width - beforeWord : 0;
                word = start;
                beforeWord = 0;
            }
            width += w;
            if (space) (word, beforeWord) = (i + 1, width);
        }
        return starts == null ? OneRow : [.. starts];
    }
}
