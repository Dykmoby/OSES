using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// Settings → Цвет меню: small pictures of the menu in every palette. Moving over them recolours the shell at once,
/// ✕ or a tap keeps the colour, ○ returns to the kept one.
/// </summary>
internal sealed class PaletteScreen : Screen
{
    private const int Columns = 3, Rows = 3;
    private const float GapX = 13, GapY = 11;
    private static readonly Rectangle Area = Theme.Content;
    private static readonly float TileW = (Area.Width - (Columns - 1) * GapX) / Columns;
    private static readonly float TileH = (Area.Height - (Rows - 1) * GapY) / Rows;

    private Palette _saved = Theme.Palette;
    private int _selected = Array.IndexOf(Palette.All, Theme.Palette);

    public override string Title => S.Palette;

    public override IReadOnlyList<Hint> Hints => [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back)];

    public override void Update(InputFrame input)
    {
        foreach (Act a in input.Actions)
        {
            int column = _selected % Columns, row = _selected / Columns, rows = (Palette.All.Length + Columns - 1) / Columns;
            switch (a)
            {
                case Act.Left: column = ListView.Step(column, -1, Columns, input.IsRepeat(a)); break;
                case Act.Right: column = ListView.Step(column, +1, Columns, input.IsRepeat(a)); break;
                case Act.Up: row = ListView.Step(row, -1, rows, input.IsRepeat(a)); break;
                case Act.Down: row = ListView.Step(row, +1, rows, input.IsRepeat(a)); break;
                case Act.Confirm: Save(); return;
                case Act.Back: Close(); return;
                default: continue;
            }
            Preview(Math.Min(row * Columns + column, Palette.All.Length - 1));
        }
        if (input.Tap is not { } tap) return;
        for (int i = 0; i < Palette.All.Length; i++)
        {
            if (!Raylib.CheckCollisionPointRec(tap, TileRect(i))) continue;
            Preview(i);
            Save();
            return;
        }
    }

    private void Preview(int i)
    {
        if (i != _selected) Sounds.Play(Sfx.Move);
        _selected = i;
        Theme.Use(Palette.All[i]);
        App.Invalidate();
    }

    private void Save()
    {
        if (_saved == Theme.Palette) return;
        _saved = Theme.Palette;
        PaletteConfig.Save(_saved);
        Sounds.Play(Sfx.Confirm);
        App.Invalidate();
    }

    public override void OnClose() => Theme.Use(_saved);

    private static Rectangle TileRect(int i) =>
        new(MathF.Round(Area.X + i % Columns * (TileW + GapX)), MathF.Round(Area.Y + i / Columns * (TileH + GapY)), MathF.Round(TileW), MathF.Round(TileH));

    public override void Draw()
    {
        for (int i = 0; i < Palette.All.Length; i++)
        {
            Palette p = Palette.All[i];
            Rectangle r = TileRect(i);
            if (i == _selected)
            {
                Ui.Draw.Panel(new Rectangle(r.X - 5, r.Y - 5, r.Width + 10, r.Height + 10), 14, Theme.Text);
                Ui.Draw.Panel(new Rectangle(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4), 11, Theme.Ink);
            }
            DrawTile(p, r);
            if (p == _saved)
            {
                Raylib.DrawCircleSector(new(r.X + r.Width - 20, r.Y + 20), 14, 0, 360, 32, p.Ink);
                Icons.Draw(Icon.Check, r.X + r.Width - 20, r.Y + 20, p.Accent);
            }
        }
    }

    /// <summary>The main screen in miniature.</summary>
    private static void DrawTile(Palette p, Rectangle r)
    {
        const float front = 68;
        float cx = r.X + r.Width / 2;
        Ui.Draw.Panel(r, 9, p.BodyTop);
        Ui.Draw.Panel(new Rectangle(r.X + 14, r.Y + front - 12, r.Width - 28, 24), 5, p.Ink);
        MiniCartridge(p, cx - 62, r.Y + 34, 44, r.Y + front, Theme.LabelColor("b"));
        MiniCartridge(p, cx + 62, r.Y + 34, 44, r.Y + front, Theme.LabelColor("a"));
        MiniCartridge(p, cx, r.Y + 12, 56, r.Y + front, p.Accent);
        var body = new Rectangle(r.X, r.Y + front, r.Width, r.Height - front);
        Ui.Draw.Panel(body, 9, p.BodyBottom);
        Raylib.DrawRectangleRec(new Rectangle(body.X, body.Y, body.Width, 12), p.BodyBottom);
        Raylib.DrawRectangleRec(new Rectangle(body.X, body.Y, body.Width, 2), p.BodyHighlight);
        Ui.Draw.TextCentered(Fonts.SmallBold, S.PaletteName(p.Id), body, p.OnBody);
    }

    private static void MiniCartridge(Palette p, float cx, float y, float w, float bottom, Color label)
    {
        float x = MathF.Round(cx - w / 2);
        Raylib.DrawRectangleRec(new Rectangle(x + 3, y, w - 6, 12), p.Plastic);
        Ui.Draw.Panel(new Rectangle(x, y + 9, w, bottom - y), 3, p.Plastic);
        Ui.Draw.Panel(new Rectangle(x + 5, y + 13, w - 10, bottom - y), 3, label);
    }
}
