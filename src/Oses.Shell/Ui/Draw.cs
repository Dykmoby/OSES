using System.Numerics;
using Oses.Shell.Input;
using Raylib_cs;

namespace Oses.Shell.Ui;

internal enum Glyph { Cross, Circle, Triangle, Square, Start, Select, L1, R1, L2, R2, L3, R3, DPad }

/// <summary>Colours of a list row: on the accent fill of the selected row only the dark ones are readable.</summary>
internal readonly record struct RowInk(bool Selected)
{
    public Color Text => Selected ? Theme.OnAccent : Theme.Text;
    public Color Value => Selected ? Theme.OnAccentDim : Theme.TextDim;
    public Color Faint => Selected ? Theme.OnAccentDim : Theme.TextFaint;
    public Color Icon => Selected ? Theme.OnAccent : Theme.Accent;
    /// <summary>A meaningful colour (green, amber, red), which only works on the dark panel.</summary>
    public Color Status(Color c) => Selected ? Theme.OnAccent : c;
}

/// <summary>Drawing helpers: text with ellipsis and wrapping, panels, list rows, buttons, button glyphs and small pictures.</summary>
internal static class Draw
{
    private static readonly Dictionary<(uint, int, string), float> WidthCache = new();

    // ── Text ──

    public static float Width(UiFont f, string s)
    {
        if (s.Length == 0) return 0;
        var key = (f.Font.Texture.Id, f.Size, s);
        if (WidthCache.TryGetValue(key, out float w)) return w;
        if (WidthCache.Count > 4000) WidthCache.Clear();
        w = Raylib.MeasureTextEx(f.Font, s, f.Size, 0).X;
        WidthCache[key] = w;
        return w;
    }

    public static void Text(UiFont f, string s, float x, float y, Color c)
    {
        if (s.Length == 0) return;
        Raylib.DrawTextEx(f.Font, s, new Vector2(MathF.Round(x), MathF.Round(y)), f.Size, 0, c);
    }

    /// <summary>Text cut with "…" to fit <paramref name="maxWidth"/>. Returns the drawn width.</summary>
    public static float TextFit(UiFont f, string s, float x, float y, float maxWidth, Color c)
    {
        string fitted = Ellipsize(f, s, maxWidth);
        Text(f, fitted, x, y, c);
        return Width(f, fitted);
    }

    /// <summary>One line centred vertically on <paramref name="cy"/>, cut to fit. Returns the drawn width.</summary>
    public static float TextMid(UiFont f, string s, float x, float cy, Color c, float maxWidth = float.MaxValue) =>
        TextFit(f, s, x, cy - f.Size / 2f, maxWidth, c);

    /// <summary>The same with the right edge at <paramref name="right"/>. Returns the drawn width.</summary>
    public static float TextMidRight(UiFont f, string s, float right, float cy, Color c, float maxWidth = float.MaxValue)
    {
        string fitted = Ellipsize(f, s, maxWidth);
        float w = Width(f, fitted);
        Text(f, fitted, right - w, cy - f.Size / 2f, c);
        return w;
    }

    public static void TextCentered(UiFont f, string s, Rectangle r, Color c)
    {
        string fitted = Ellipsize(f, s, r.Width);
        Text(f, fitted, r.X + (r.Width - Width(f, fitted)) / 2, r.Y + (r.Height - f.Size) / 2, c);
    }

    public static string Ellipsize(UiFont f, string s, float maxWidth)
    {
        if (Width(f, s) <= maxWidth) return s;
        int lo = 0, hi = s.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Width(f, s[..mid].TrimEnd() + "…") <= maxWidth) lo = mid; else hi = mid - 1;
        }
        return lo == 0 ? "…" : s[..lo].TrimEnd() + "…";
    }

    /// <summary>Greedy word wrap; long words are cut with ellipsis.</summary>
    public static List<string> Wrap(UiFont f, string s, float maxWidth)
    {
        var lines = new List<string>();
        foreach (string paragraph in s.Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (Width(f, candidate) <= maxWidth) { line = candidate; continue; }
                if (line.Length > 0) lines.Add(line);
                line = Width(f, word) <= maxWidth ? word : Ellipsize(f, word, maxWidth);
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>Draws wrapped text and returns its height.</summary>
    public static float Paragraph(UiFont f, string s, float x, float y, float maxWidth, Color c, float lineGap = 6, bool center = false)
    {
        List<string> lines = Wrap(f, s, maxWidth);
        float lineHeight = f.Size + lineGap;
        for (int i = 0; i < lines.Count; i++)
        {
            float lx = center ? x + (maxWidth - Width(f, lines[i])) / 2 : x;
            Text(f, lines[i], lx, y + i * lineHeight, c);
        }
        return lines.Count * lineHeight - lineGap;
    }

    // ── Panels ──

    public static void Panel(Rectangle r, float radius, Color c)
    {
        float roundness = MathF.Min(1f, radius * 2 / MathF.Max(1, MathF.Min(r.Width, r.Height)));
        Raylib.DrawRectangleRounded(r, roundness, 8, c);
    }

    public static void PanelOutline(Rectangle r, float radius, float thick, Color c)
    {
        float roundness = MathF.Min(1f, radius * 2 / MathF.Max(1, MathF.Min(r.Width, r.Height)));
        Raylib.DrawRectangleRoundedLinesEx(r, roundness, 8, thick, c);
    }

    /// <summary>A dark panel sunk into the console's body: shadow along the top edge, light along the bottom one.</summary>
    public static void InsetPanel(Rectangle r, float radius)
    {
        Panel(new Rectangle(r.X - 2, r.Y - 4, r.Width + 4, r.Height + 6), radius + 2, Theme.Palette.BodyShadow);
        Panel(new Rectangle(r.X - 2, r.Y + 2, r.Width + 4, r.Height + 2), radius + 2, Theme.Palette.BodyHighlight);
        Panel(r, radius, Theme.Ink);
    }

    /// <summary>The panel of a dialog, over the dimmed screen.</summary>
    public static void DialogPanel(Rectangle r)
    {
        Panel(new Rectangle(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6), 19, Theme.Accent);
        Panel(r, 16, Theme.Ink);
    }

    /// <summary>
    /// Background of row <paramref name="i"/>: an accent fill when selected, otherwise a line between it and the next
    /// one. Returns the colours to draw the row with.
    /// </summary>
    public static RowInk Row(ListView list, int i)
    {
        Rectangle r = list.RowRect(i);
        if (i == list.Selected) Panel(r, 10, Theme.Accent);
        else if (i + 1 < list.Count && i + 1 != list.Selected)
            Raylib.DrawRectangle((int)r.X, (int)(r.Y + r.Height) - 1, (int)r.Width, 1, Theme.Separator);
        return new RowInk(i == list.Selected);
    }

    public static void Button(Rectangle r, string label, bool selected, bool danger = false)
    {
        Color fill = !selected ? Theme.Raised : danger ? Theme.DangerFill : Theme.Accent;
        Color text = !selected ? (danger ? Theme.Danger : Theme.Text) : danger ? Theme.OnDanger : Theme.OnAccent;
        Panel(r, 10, fill);
        TextCentered(Fonts.SmallBold, label, r, text);
    }

    // ── Button glyphs (PlayStation style) ──

    private const float GlyphRadius = 13;

    /// <summary>
    /// Draws a controller button starting at <paramref name="x"/>, centred vertically on <paramref name="cy"/>.
    /// Returns its width, <see cref="GlyphWidth"/>.
    /// </summary>
    public static float ButtonGlyph(Glyph g, float x, float cy)
    {
        const float r = GlyphRadius;
        float w = GlyphWidth(g);
        float cx = x + w / 2;
        if (IsPill(g))
        {
            var rect = new Rectangle(x, cy - r, w, r * 2);
            Panel(rect, r, Theme.Raised);
            TextCentered(Fonts.Pill, GlyphLabel(g), rect, Theme.Text);
            return w;
        }
        Raylib.DrawCircleSector(new(cx, cy), r, 0, 360, 32, Theme.Raised);
        switch (g)
        {
            case Glyph.Cross: Icons.Draw(Icon.PsCross, cx, cy, Theme.PsCross); break;
            case Glyph.Circle: Icons.Draw(Icon.PsCircle, cx, cy, Theme.PsCircle); break;
            case Glyph.Triangle: Icons.Draw(Icon.PsTriangle, cx, cy, Theme.PsTriangle); break;
            case Glyph.Square: Icons.Draw(Icon.PsSquare, cx, cy, Theme.PsSquare); break;
            case Glyph.DPad:
                const float arm = 2.8f, len = 8.5f;
                Raylib.DrawRectangleRec(new Rectangle(cx - arm, cy - len, arm * 2, len * 2), Theme.Text);
                Raylib.DrawRectangleRec(new Rectangle(cx - len, cy - arm, len * 2, arm * 2), Theme.Text);
                break;
        }
        return w;
    }

    /// <summary>Text of the pill-shaped glyphs (Start, Select, shoulders, stick presses).</summary>
    private static string GlyphLabel(Glyph g) => g switch
    {
        Glyph.Start => "START", Glyph.Select => "SELECT", Glyph.L1 => "L1", Glyph.R1 => "R1",
        Glyph.L2 => "L2", Glyph.R2 => "R2", Glyph.L3 => "L3", _ => "R3",
    };

    private static bool IsPill(Glyph g) => g is not (Glyph.Cross or Glyph.Circle or Glyph.Triangle or Glyph.Square or Glyph.DPad);

    public static float GlyphWidth(Glyph g) => IsPill(g) ? MathF.Round(Width(Fonts.Pill, GlyphLabel(g))) + 20 : GlyphRadius * 2;

    // ── Small pictures ──

    /// <summary>24 px Wi-Fi fan: <paramref name="bars"/> of 3 lit; -1 draws it crossed out.</summary>
    public static void WifiIcon(float cx, float cy, int bars, Color c)
    {
        Color off = Raylib.Fade(c, 0.28f);
        Icons.Draw(Icon.WifiDot, cx, cy, bars >= 0 ? c : off);
        for (int i = 1; i <= 3; i++) Icons.Draw(Icon.WifiDot + i, cx, cy, bars >= i ? c : off);
        if (bars < 0) Icons.Draw(Icon.WifiOff, cx, cy, c);
    }

    public static int SignalBars(int? signal) => signal switch { null => 0, >= 70 => 3, >= 45 => 2, >= 20 => 1, _ => 0 };

    /// <summary>Battery 30×16 in one colour, its left edge at <paramref name="x"/>. A bolt while charging.</summary>
    public static void BatteryIcon(float x, float cy, int percent, bool charging, Color c)
    {
        const float w = 27, h = 16;
        float y = cy - h / 2;
        Raylib.DrawRectangleLinesEx(new Rectangle(x, y, w, h), 2, c);
        Raylib.DrawRectangleRec(new Rectangle(x + w, y + 5, 3, 6), c);
        if (charging)
        {
            float cx = x + w / 2;
            Raylib.DrawTriangle(new(cx + 2, cy - 6), new(cx - 5, cy + 1), new(cx + 1, cy + 1), c);
            Raylib.DrawTriangle(new(cx - 1, cy - 1), new(cx - 2, cy + 6), new(cx + 5, cy - 1), c);
        }
        else
        {
            Raylib.DrawRectangleRec(new Rectangle(x + 4, y + 4, (w - 8) * Math.Clamp(percent, 0, 100) / 100f, h - 8), c);
        }
    }

    public static void Spinner(float cx, float cy, float r, double time, Color c)
    {
        float start = (float)(time * 360 % 360);
        Raylib.DrawRing(new(cx, cy), r - 4, r, start, start + 270, 32, c);
    }

    public static void ProgressBar(Rectangle r, float fraction, Color fill, Color track)
    {
        Panel(r, r.Height / 2, track);
        float w = r.Width * Math.Clamp(fraction, 0, 1);
        if (w > 0) Panel(new Rectangle(r.X, r.Y, MathF.Max(w, r.Height), r.Height), r.Height / 2, fill);
    }

    public static void ScrollBar(Rectangle track, float contentHeight, float viewHeight, float scroll)
    {
        if (contentHeight <= viewHeight) return;
        float h = MathF.Max(24, track.Height * viewHeight / contentHeight);
        float y = track.Y + (track.Height - h) * (scroll / (contentHeight - viewHeight));
        Panel(track, track.Width / 2, Theme.Separator);
        Panel(new Rectangle(track.X, y, track.Width, h), track.Width / 2, Theme.Palette.ScrollThumb);
    }
}
