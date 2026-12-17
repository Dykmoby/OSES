using System.Numerics;
using Oses.Shell.Input;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// On-screen keyboard: Russian and Latin layouts, digits, symbols. Gamepad: D-pad moves, ✕ types the key,
/// □ erases, △ space, L1 shift, Select switches language, Start = done, ○ = cancel. Touch: tap keys.
/// PC: type on the real keyboard, Enter = done, Esc = cancel.
/// </summary>
internal sealed class KeyboardScreen : Screen
{
    private enum K { Char, Shift, Lang, Symbols, Space, Backspace, Done }
    private sealed record Key(K Kind, string Label, float Units = 1);

    private const string Digits = "1234567890";
    private static readonly string[] Ru = ["йцукенгшщзхъ", "фывапролджэ", "ячсмитьбюё"];
    private static readonly string[] En = ["qwertyuiop", "asdfghjkl", "zxcvbnm-_."];
    private static readonly string[] Sym = ["!@#$%^&*()", "-_=+[]{};:", "'\",.<>/?\\|~`"];

    private readonly string _title;
    private readonly string _prompt;
    private readonly int _maxLength;
    private readonly Action<string> _onDone;
    private string _text;
    private bool _russian;
    private bool _symbols;
    private bool _shift;
    private int _row, _col;
    private List<List<(Key Key, Rectangle Rect)>> _layout = [];

    private const float KbTop = 170, KbLeft = 20, KbWidth = 760, KeyH = 46, KeyGap = 6;

    public KeyboardScreen(string title, string prompt, string initial, int maxLength, Action<string> onDone, bool russianFirst = false)
    {
        _title = title;
        _prompt = prompt;
        _text = initial;
        _maxLength = maxLength;
        _onDone = onDone;
        _russian = russianFirst;
        _row = 1;
        Build();
    }

    public override string Title => _title;

    public override IReadOnlyList<Hint> Hints =>
    [
        new(Glyph.Start, S.KeyDone, Act.Menu),
        new(Glyph.Circle, S.Cancel, Act.Back),
        new(Glyph.Select, S.HintLang, Act.Select),
        new(Glyph.L1, S.HintShift, Act.L1),
        new(Glyph.Triangle, S.HintSpace, Act.Triangle),
        new(Glyph.Square, S.HintErase, Act.Square),
        new(Glyph.Cross, S.HintType, Act.Confirm),
    ];

    private void Build()
    {
        var rows = new List<List<Key>>();
        string[] letters = _symbols ? Sym : _russian ? Ru : En;
        rows.Add(Digits.Select(c => new Key(K.Char, c.ToString())).ToList());
        foreach (string line in letters)
            rows.Add(line.Select(c => new Key(K.Char, (_shift && !_symbols ? char.ToUpperInvariant(c) : c).ToString())).ToList());
        rows[^1].Insert(0, new Key(K.Shift, "⇧", 1.5f));
        rows[^1].Add(new Key(K.Backspace, "⌫", 1.5f));
        rows.Add(
        [
            new Key(K.Lang, _russian ? S.KeyLangEn : S.KeyLangRu, 1.6f),
            new Key(K.Symbols, _symbols ? (_russian ? S.KeyLetters : S.KeyLettersEn) : S.KeySymbols, 1.6f),
            new Key(K.Space, S.KeySpace, 5.2f),
            new Key(K.Done, S.KeyDone, 2.2f),
        ]);

        // Lay out: every row spans the same width; a key unit is the width of a letter key in a 12-unit row.
        float unit = (KbWidth - 11 * KeyGap) / 12;
        _layout = [];
        for (int r = 0; r < rows.Count; r++)
        {
            List<Key> row = rows[r];
            float units = row.Sum(k => k.Units);
            float rowW = units * unit + (row.Count - 1) * KeyGap;
            float scale = rowW > KbWidth ? (KbWidth - (row.Count - 1) * KeyGap) / (units * unit) : 1;
            if (r == rows.Count - 1) scale = (KbWidth - (row.Count - 1) * KeyGap) / (units * unit); // bottom row: full width
            rowW = units * unit * scale + (row.Count - 1) * KeyGap;
            float x = KbLeft + (KbWidth - rowW) / 2;
            float y = KbTop + r * (KeyH + KeyGap);
            var placed = new List<(Key, Rectangle)>();
            foreach (Key k in row)
            {
                float w = k.Units * unit * scale;
                placed.Add((k, new Rectangle(x, y, w, KeyH)));
                x += w + KeyGap;
            }
            _layout.Add(placed);
        }
        _row = Math.Clamp(_row, 0, _layout.Count - 1);
        _col = Math.Clamp(_col, 0, _layout[_row].Count - 1);
    }

    public override void Update(InputFrame input)
    {
        // Physical keyboard (PC).
        if (input.EnterKey) { Finish(); return; }
        foreach (char c in input.Typed) Type(c.ToString());

        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left: _col = (_col - 1 + _layout[_row].Count) % _layout[_row].Count; break;
                case Act.Right: _col = (_col + 1) % _layout[_row].Count; break;
                case Act.Up: MoveRow(-1); break;
                case Act.Down: MoveRow(+1); break;
                case Act.Confirm: Press(_layout[_row][_col].Key); break;
                case Act.Square: Erase(); break;
                case Act.Triangle: Type(" "); break;
                case Act.L1: _shift = !_shift; Build(); break;
                case Act.R1: _symbols = !_symbols; Build(); break;
                case Act.Select: _russian = !_russian; _symbols = false; Build(); break;
                case Act.Menu: Finish(); return;
                case Act.Back: Close(); return;
            }
        }

        if (input.Tap is { } tap)
        {
            for (int r = 0; r < _layout.Count; r++)
                for (int c = 0; c < _layout[r].Count; c++)
                    if (Raylib.CheckCollisionPointRec(tap, _layout[r][c].Rect))
                    {
                        _row = r;
                        _col = c;
                        Press(_layout[r][c].Key);
                        return;
                    }
        }
    }

    private void MoveRow(int dir)
    {
        Rectangle cur = _layout[_row][_col].Rect;
        float cx = cur.X + cur.Width / 2;
        _row = (_row + dir + _layout.Count) % _layout.Count;
        int best = 0;
        float bestDist = float.MaxValue;
        for (int c = 0; c < _layout[_row].Count; c++)
        {
            Rectangle r = _layout[_row][c].Rect;
            float d = MathF.Abs(r.X + r.Width / 2 - cx);
            if (d < bestDist) { bestDist = d; best = c; }
        }
        _col = best;
    }

    private void Press(Key k)
    {
        switch (k.Kind)
        {
            case K.Char:
                Type(k.Label);
                if (_shift) { _shift = false; Build(); }
                break;
            case K.Shift: _shift = !_shift; Build(); break;
            case K.Lang: _russian = !_russian; _symbols = false; Build(); break;
            case K.Symbols: _symbols = !_symbols; Build(); break;
            case K.Space: Type(" "); break;
            case K.Backspace: Erase(); break;
            case K.Done: Finish(); break;
        }
    }

    private void Type(string s)
    {
        if (_text.Length + s.Length <= _maxLength) _text += s;
    }

    private void Erase()
    {
        if (_text.Length > 0) _text = _text[..^1];
    }

    private void Finish()
    {
        Close();
        _onDone(_text);
    }

    public override void Draw()
    {
        // Prompt and text field.
        Ui.Draw.TextFit(Fonts.Body, _prompt, KbLeft + 4, Theme.ContentTop + 10, KbWidth - 90, Theme.TextDim);
        var field = new Rectangle(KbLeft, Theme.ContentTop + 42, KbWidth, 56);
        Ui.Draw.Panel(field, 10, Theme.Panel);
        Ui.Draw.PanelOutline(field, 10, 2, Theme.Accent);
        UiFont f = Fonts.Title;
        // Show the end of the text when it is longer than the field.
        string shown = _text;
        float maxW = field.Width - 40;
        while (shown.Length > 0 && Ui.Draw.Width(f, shown) > maxW) shown = shown[1..];
        if (shown.Length < _text.Length) shown = "…" + shown[1..];
        float tx = field.X + 16;
        float ty = field.Y + (field.Height - f.Size) / 2 - 1;
        Ui.Draw.Text(f, shown, tx, ty, Theme.Text);
        float caretX = tx + Ui.Draw.Width(f, shown) + 2;
        Raylib.DrawRectangle((int)caretX, (int)field.Y + 12, 2, (int)field.Height - 24, Theme.Accent);
        string count = $"{_text.Length}/{_maxLength}";
        Ui.Draw.TextRight(Fonts.Small, count, field.X + field.Width - 4, Theme.ContentTop + 13, Theme.TextFaint);

        // Keys.
        for (int r = 0; r < _layout.Count; r++)
        {
            for (int c = 0; c < _layout[r].Count; c++)
            {
                (Key k, Rectangle rect) = _layout[r][c];
                bool sel = r == _row && c == _col;
                bool special = k.Kind != K.Char && k.Kind != K.Space;
                Color bg = sel ? Theme.Accent : k.Kind == K.Done ? Theme.AccentDim : special ? Theme.PanelHover : Theme.Panel;
                if (k.Kind == K.Shift && _shift && !sel) bg = Theme.AccentDim;
                Ui.Draw.Panel(rect, 8, bg);
                if (sel) Ui.Draw.PanelOutline(rect, 8, 2, Theme.Text);
                UiFont kf = k.Kind == K.Char ? Fonts.Title : Fonts.Body;
                Ui.Draw.TextCentered(kf, k.Label, rect, Theme.Text);
            }
        }
    }
}
