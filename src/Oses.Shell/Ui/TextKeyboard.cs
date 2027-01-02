using System.Numerics;
using Oses.Shell.Input;
using Raylib_cs;

namespace Oses.Shell.Ui;

internal enum TextKey { Char, Shift, Erase, Language, Symbols, Space, Enter }

/// <summary>
/// The keys under a text of several lines: lower than <see cref="Screens.KeyboardScreen"/> and without a row of digits,
/// which are among the symbols, so that five lines of the text stay visible. Every special key shows its button.
/// </summary>
internal sealed class TextKeyboard
{
    private sealed record Key(TextKey Kind, string Label, Rectangle Rect, Glyph? Glyph = null);

    private const float Top = 214, Left = 38, Width = 724, KeyHeight = 46, Gap = 6, Edge = 76;
    private static readonly string[] Ru = ["йцукенгшщзхъ", "фывапролджэ", "ячсмитьбюё"];
    private static readonly string[] En = ["qwertyuiop", "asdfghjkl", "zxcvbnm'-?"];
    private static readonly string[] Symbols1 = ["1234567890-=", "!?:;\"«»()/%", "—№'@#*&+_…"];
    private static readonly string[] Symbols2 = ["1234567890-=", "[]{}<>\\|~^$", "`°×·−–•"];

    private bool _russian, _symbols, _shift;
    private int _row, _col;
    private Key[][] _rows = [];

    public TextKeyboard(bool russian)
    {
        _russian = russian;
        Build();
    }

    public bool ShowsSymbols => _symbols;

    private void Build()
    {
        string[] set = !_symbols ? _russian ? Ru : En : _shift ? Symbols2 : Symbols1;
        bool capitals = _shift && !_symbols;
        const float unit = (Width - 11 * Gap) / 12;
        float letter = (Width - 2 * Edge - (set[2].Length + 1) * Gap) / set[2].Length;
        _rows =
        [
            Row(0, Letters(set[0], unit)),
            Row(1, Letters(set[1], unit)),
            Row(2, [(TextKey.Shift, !_symbols ? "" : _shift ? "2/2" : "1/2", Edge, Glyph.L1), .. Letters(set[2], letter), (TextKey.Erase, "", Edge, Glyph.Square)]),
            Row(3,
            [
                (TextKey.Language, _russian ? S.KeyLangEn : S.KeyLangRu, 88, null),
                (TextKey.Symbols, !_symbols ? S.KeySymbols : _russian ? S.KeyLetters : S.KeyLettersEn, 108, Glyph.R1),
                (TextKey.Char, ",", 60, null), (TextKey.Space, S.KeySpace, 242, Glyph.Triangle), (TextKey.Char, ".", 60, null),
                (TextKey.Enter, S.KeyEnter, 136, Glyph.R2),
            ]),
        ];
        _col = Math.Clamp(_col, 0, _rows[_row].Length - 1);

        IEnumerable<(TextKey, string, float, Glyph?)> Letters(string letters, float width) =>
            letters.Select(c => (TextKey.Char, (capitals ? char.ToUpperInvariant(c) : c).ToString(), width, (Glyph?)null));

        static Key[] Row(int row, IEnumerable<(TextKey Kind, string Label, float Width, Glyph? Glyph)> keys)
        {
            var list = keys.ToList();
            float x = Left + (Width - list.Sum(k => k.Width) - (list.Count - 1) * Gap) / 2;
            return [.. list.Select(k =>
            {
                var rect = new Rectangle(x, Top + row * (KeyHeight + Gap), k.Width, KeyHeight);
                x += k.Width + Gap;
                return new Key(k.Kind, k.Label, rect, k.Glyph);
            })];
        }
    }

    public void Move(Act direction)
    {
        int count = _rows[_row].Length;
        if (direction is Act.Left or Act.Right)
        {
            _col = (_col + (direction == Act.Left ? count - 1 : 1)) % count;
            return;
        }
        Rectangle from = _rows[_row][_col].Rect;
        float middle = from.X + from.Width / 2;
        _row = (_row + (direction == Act.Up ? _rows.Length - 1 : 1)) % _rows.Length;
        Key nearest = _rows[_row].MinBy(k => MathF.Abs(k.Rect.X + k.Rect.Width / 2 - middle))!;
        _col = Array.IndexOf(_rows[_row], nearest);
    }

    /// <summary>The key under this point becomes the chosen one. The gaps belong to the keys around them.</summary>
    public bool Choose(Vector2 point)
    {
        for (int r = 0; r < _rows.Length; r++)
            for (int c = 0; c < _rows[r].Length; c++)
            {
                if (!Raylib.CheckCollisionPointRec(point, Around(_rows[r][c]))) continue;
                (_row, _col) = (r, c);
                return true;
            }
        return false;
    }

    public bool IsErase(Vector2 point) => Raylib.CheckCollisionPointRec(point, Around(_rows[2][^1]));

    private static Rectangle Around(Key k) => new(k.Rect.X - Gap / 2, k.Rect.Y - Gap / 2, k.Rect.Width + Gap, k.Rect.Height + Gap);

    /// <summary>What the chosen key does. Its letter; the keys that only change the keyboard have done it already.</summary>
    public (TextKey Kind, string Letter) Press()
    {
        Key key = _rows[_row][_col];
        switch (key.Kind)
        {
            case TextKey.Shift: Shift(); break;
            case TextKey.Language: SwitchLanguage(); break;
            case TextKey.Symbols: SwitchSymbols(); break;
            case TextKey.Char when _shift && !_symbols: Shift(); break; // for one letter
        }
        return (key.Kind, key.Label);
    }

    /// <summary>Among the symbols it is the other page of them.</summary>
    public void Shift()
    {
        _shift = !_shift;
        Build();
    }

    public void SwitchSymbols()
    {
        (_symbols, _shift) = (!_symbols, false);
        Build();
    }

    public void SwitchLanguage()
    {
        (_russian, _shift, _symbols) = (!_russian, _shift && !_symbols, false);
        Build();
    }

    public void Draw()
    {
        for (int r = 0; r < _rows.Length; r++)
            for (int c = 0; c < _rows[r].Length; c++)
                DrawKey(_rows[r][c], r == _row && c == _col);
    }

    private void DrawKey(Key key, bool selected)
    {
        bool on = key.Kind == TextKey.Shift && _shift, letter = key.Kind is TextKey.Char or TextKey.Space;
        Color back = selected ? Theme.Accent : on ? Theme.TextDim : letter ? Theme.Raised : Theme.Separator;
        Color ink = selected ? Theme.OnAccent : on ? Theme.Ink : letter ? Theme.Text : Theme.Accent;
        Rectangle r = key.Rect;
        Ui.Draw.Panel(r, 8, back);
        if (key.Kind == TextKey.Char)
        {
            Ui.Draw.TextCentered(Fonts.BodyBold, key.Label, r, ink);
            return;
        }
        Icon? icon = key.Kind == TextKey.Erase ? Icon.Backspace : key.Kind == TextKey.Shift && key.Label.Length == 0 ? Icon.Shift : null;
        float body = icon != null ? 26 : Ui.Draw.Width(Fonts.SmallBold, key.Label), cy = r.Y + r.Height / 2;
        float x = r.X + (r.Width - body) / 2;
        if (key.Glyph is { } g)
        {
            Glyph glyph = GamepadLayout.Shown(g);
            float w = Ui.Draw.GlyphWidth(glyph) + (key.Kind == TextKey.Shift ? 3 : 7);
            if (w + body <= r.Width - 4) // another button, after a remap, may be too wide
            {
                x = MathF.Round(x - w / 2);
                Ui.Draw.ButtonGlyph(glyph, x, cy);
                x += w;
            }
        }
        if (icon is { } picture) Icons.Draw(picture, x + 13, cy, ink);
        else Ui.Draw.TextMid(Fonts.SmallBold, key.Label, x, cy, ink);
    }
}
