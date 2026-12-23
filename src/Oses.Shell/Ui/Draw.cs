using System.Numerics;
using Raylib_cs;

namespace Oses.Shell.Ui;

internal enum Glyph { Cross, Circle, Triangle, Square, Start, Select, L1, R1, L2, R2, L3, R3, DPad }

/// <summary>Drawing helpers: text with ellipsis and wrapping, rounded panels, drawn icons and button glyphs.</summary>
internal static class Draw
{
    private static readonly Dictionary<(uint, int, string), float> WidthCache = new();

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

    public static void TextRight(UiFont f, string s, float right, float y, Color c) => Text(f, s, right - Width(f, s), y, c);

    public static void TextCentered(UiFont f, string s, Rectangle r, Color c)
    {
        string fitted = Ellipsize(f, s, r.Width);
        Text(f, fitted, r.X + (r.Width - Width(f, fitted)) / 2, r.Y + (r.Height - f.Size) / 2 - 1, c);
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

    // ── Button glyphs (PlayStation style) ──

    /// <summary>Draws a controller button glyph centred at (cx, cy) and returns its width.</summary>
    public static float ButtonGlyph(Glyph g, float cx, float cy, float r = 11)
    {
        switch (g)
        {
            case Glyph.Cross:
            case Glyph.Circle:
            case Glyph.Triangle:
            case Glyph.Square:
                Raylib.DrawCircleV(new Vector2(cx, cy), r, Theme.PsButtonFill);
                float s = r * 0.48f;
                switch (g)
                {
                    case Glyph.Cross:
                        Raylib.DrawLineEx(new(cx - s, cy - s), new(cx + s, cy + s), 2.4f, Theme.PsCross);
                        Raylib.DrawLineEx(new(cx - s, cy + s), new(cx + s, cy - s), 2.4f, Theme.PsCross);
                        break;
                    case Glyph.Circle:
                        Raylib.DrawRing(new(cx, cy), s - 1.2f, s + 1.2f, 0, 360, 24, Theme.PsCircle);
                        break;
                    case Glyph.Triangle:
                        Vector2 a = new(cx, cy - s * 1.05f), b = new(cx - s * 1.05f, cy + s * 0.75f), c = new(cx + s * 1.05f, cy + s * 0.75f);
                        Raylib.DrawLineEx(a, b, 2.2f, Theme.PsTriangle);
                        Raylib.DrawLineEx(b, c, 2.2f, Theme.PsTriangle);
                        Raylib.DrawLineEx(c, a, 2.2f, Theme.PsTriangle);
                        break;
                    case Glyph.Square:
                        Raylib.DrawRectangleLinesEx(new Rectangle(cx - s * 0.85f, cy - s * 0.85f, s * 1.7f, s * 1.7f), 2.2f, Theme.PsSquare);
                        break;
                }
                return r * 2;
            case Glyph.DPad:
            {
                float a2 = r * 0.36f;
                Color col = Theme.TextDim;
                Raylib.DrawRectangleRec(new Rectangle(cx - a2, cy - r, a2 * 2, r * 2), col);
                Raylib.DrawRectangleRec(new Rectangle(cx - r, cy - a2, r * 2, a2 * 2), col);
                return r * 2;
            }
            default:
            {
                string label = GlyphLabel(g);
                UiFont f = Fonts.Small;
                float tw = Width(f, label) * 0.8f;
                float w = MathF.Max(tw + 14, r * 2);
                var rect = new Rectangle(cx - r, cy - r * 0.85f, w, r * 1.7f);
                Panel(rect, r * 0.85f, Theme.PsButtonFill);
                // Scaled-down label: drawn with the small font at 80 %.
                Raylib.DrawTextEx(f.Font, label, new Vector2(MathF.Round(rect.X + (w - tw) / 2), MathF.Round(cy - f.Size * 0.8f / 2)), f.Size * 0.8f, 0, Theme.Text);
                return w;
            }
        }
    }

    /// <summary>Text of the pill-shaped glyphs (Start, Select, shoulders, stick presses).</summary>
    public static string GlyphLabel(Glyph g) => g switch
    {
        Glyph.Start => "START", Glyph.Select => "SELECT", Glyph.L1 => "L1", Glyph.R1 => "R1",
        Glyph.L2 => "L2", Glyph.R2 => "R2", Glyph.L3 => "L3", _ => "R3",
    };

    /// <summary>Pill glyphs are drawn from their left edge plus the radius, round ones from the centre.</summary>
    public static bool IsPill(Glyph g) => g is not (Glyph.Cross or Glyph.Circle or Glyph.Triangle or Glyph.Square or Glyph.DPad);

    /// <summary>Width <see cref="ButtonGlyph"/> takes for a glyph of radius 11.</summary>
    public static float GlyphWidth(Glyph g) => IsPill(g) ? MathF.Max(Width(Fonts.Small, GlyphLabel(g)) * 0.8f + 14, 22) : 22;

    // ── Icons ──

    /// <summary>Wi-Fi fan: <paramref name="bars"/> of 3 lit; -1 draws a crossed-out icon.</summary>
    public static void WifiIcon(float x, float bottomY, float size, int bars, Color on, Color off)
    {
        Vector2 c = new(x + size / 2, bottomY);
        Raylib.DrawCircleSector(c, size * 0.16f, 225, 315, 8, bars >= 0 ? on : off);
        for (int i = 1; i <= 3; i++)
        {
            float r = size * (0.16f + i * 0.2f);
            Raylib.DrawRing(c, r - size * 0.09f, r, 225, 315, 16, bars >= i ? on : off);
        }
        if (bars < 0)
            Raylib.DrawLineEx(new(x + size * 0.1f, bottomY - size * 0.85f), new(x + size * 0.9f, bottomY - size * 0.05f), 2.5f, Theme.Danger);
    }

    public static int SignalBars(int? signal) => signal switch { null => 0, >= 70 => 3, >= 45 => 2, >= 20 => 1, _ => 0 };

    public static void BatteryIcon(float x, float y, float w, float h, int percent, bool charging)
    {
        Color frame = Theme.Text;
        Raylib.DrawRectangleLinesEx(new Rectangle(x, y, w, h), 2, frame);
        Raylib.DrawRectangleRec(new Rectangle(x + w, y + h * 0.3f, 3, h * 0.4f), frame);
        float fill = (w - 6) * Math.Clamp(percent, 0, 100) / 100f;
        Color c = percent <= 15 ? Theme.Danger : percent <= 30 ? Theme.Warning : Theme.Success;
        Raylib.DrawRectangleRec(new Rectangle(x + 3, y + 3, fill, h - 6), c);
        if (charging)
        {
            float cx = x + w / 2, cy = y + h / 2;
            Raylib.DrawTriangle(new(cx + 1, cy - h * 0.45f), new(cx - 4, cy + 1), new(cx + 1, cy + 1), Theme.Text);
            Raylib.DrawTriangle(new(cx - 1, cy - 1), new(cx + 4, cy - 1), new(cx - 1, cy + h * 0.45f), Theme.Text);
        }
    }

    public static void CheckMark(float cx, float cy, float s, Color c)
    {
        Raylib.DrawLineEx(new(cx - s * 0.5f, cy), new(cx - s * 0.12f, cy + s * 0.38f), 3, c);
        Raylib.DrawLineEx(new(cx - s * 0.12f, cy + s * 0.38f), new(cx + s * 0.55f, cy - s * 0.4f), 3, c);
    }

    public static void Lock(float x, float y, float s, Color c)
    {
        Raylib.DrawRing(new(x + s / 2, y + s * 0.42f), s * 0.2f, s * 0.31f, 180, 360, 12, c);
        Raylib.DrawRectangleRec(new Rectangle(x + s * 0.12f, y + s * 0.42f, s * 0.76f, s * 0.52f), c);
    }

    public static void Chevron(float cx, float cy, float s, Color c)
    {
        Raylib.DrawLineEx(new(cx - s * 0.25f, cy - s * 0.5f), new(cx + s * 0.25f, cy), 2.5f, c);
        Raylib.DrawLineEx(new(cx + s * 0.25f, cy), new(cx - s * 0.25f, cy + s * 0.5f), 2.5f, c);
    }

    public static void Spinner(float cx, float cy, float r, double time, Color c)
    {
        float start = (float)(time * 360 % 360);
        Raylib.DrawRing(new(cx, cy), r - 4, r, start, start + 270, 24, c);
    }

    public static void ProgressBar(Rectangle r, float fraction, Color fill)
    {
        Panel(r, r.Height / 2, Theme.Separator);
        float w = r.Width * Math.Clamp(fraction, 0, 1);
        if (w >= r.Height) Panel(new Rectangle(r.X, r.Y, w, r.Height), r.Height / 2, fill);
        else if (w > 0) Raylib.DrawCircleV(new(r.X + r.Height / 2, r.Y + r.Height / 2), r.Height / 2 * w / r.Height + 1, fill);
    }

    public static void ScrollBar(Rectangle track, float contentHeight, float scroll)
    {
        if (contentHeight <= track.Height) return;
        float h = MathF.Max(24, track.Height * track.Height / contentHeight);
        float y = track.Y + (track.Height - h) * (scroll / (contentHeight - track.Height));
        Panel(new Rectangle(track.X, y, track.Width, h), track.Width / 2, Theme.Separator);
    }
}
