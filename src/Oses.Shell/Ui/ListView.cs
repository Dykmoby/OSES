using Oses.Shell.Input;
using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>
/// Vertical list state: selection, scrolling (D-pad, L1/R1 pages, touch drag, wheel) and taps. Up on the first row
/// goes to the last one and back, but only on a new press: holding the button stops at the end.
/// The owner draws the rows using <see cref="Draw.Row"/> between <see cref="BeginClip"/> and <see cref="EndClip"/>.
/// </summary>
internal sealed class ListView
{
    public Rectangle Area;
    public float RowHeight;
    public int Count;
    /// <summary>Only the first rows can be selected, the rest are just shown. Null — all of them.</summary>
    public int? Choices;
    public int Selected;
    public float Scroll;

    /// <summary>Free space kept under the selected row, so it does not touch the edge of the panel.</summary>
    private const float BottomPadding = 10;

    public ListView(Rectangle area, float rowHeight)
    {
        Area = area;
        RowHeight = rowHeight;
    }

    public float ContentHeight => Count * RowHeight + BottomPadding;
    private float MaxScroll => MathF.Max(0, ContentHeight - Area.Height);
    private int PageRows => Math.Max(1, (int)(Area.Height / RowHeight) - 1);

    public Rectangle RowRect(int i) => new(Area.X, Area.Y + i * RowHeight - Scroll, Area.Width, RowHeight);

    public (int First, int Last) VisibleRange()
    {
        if (Count == 0) return (0, -1);
        int first = Math.Max(0, (int)(Scroll / RowHeight));
        int last = Math.Min(Count - 1, (int)((Scroll + Area.Height) / RowHeight));
        return (first, last);
    }

    /// <summary>Handles input. Returns the activated row (✕ or tap) or -1. <paramref name="changed"/> — redraw needed.</summary>
    public int Update(InputFrame input, out bool changed)
    {
        changed = false;
        if (Count == 0) { Selected = 0; Scroll = 0; return -1; }
        int choices = Choices ?? Count;
        int before = Selected;
        float scrollBefore = Scroll;
        int activated = -1;

        foreach (Act a in input.Actions)
        {
            if (choices == 0) break;
            switch (a)
            {
                case Act.Up: Selected = Step(Selected, -1, choices, input.IsRepeat(a)); break;
                case Act.Down: Selected = Step(Selected, +1, choices, input.IsRepeat(a)); break;
                case Act.L1: Selected = Math.Max(0, Selected - PageRows); break;
                case Act.R1: Selected = Math.Min(choices - 1, Selected + PageRows); break;
                case Act.Confirm: activated = Selected; break;
            }
        }
        if (Selected != before)
        {
            EnsureVisible();
            Sounds.Play(Sfx.Move);
        }

        if (input.DragY != 0 && (Raylib.CheckCollisionPointRec(input.PointerStart, Area) || !input.PointerDown))
            Scroll = Math.Clamp(Scroll - input.DragY, 0, MaxScroll);

        if (input.Tap is { } tap && Raylib.CheckCollisionPointRec(tap, Area))
        {
            int row = (int)((tap.Y - Area.Y + Scroll) / RowHeight);
            if (row >= 0 && row < choices)
            {
                Selected = row;
                activated = row;
            }
        }

        Selected = Math.Clamp(Selected, 0, Math.Max(0, choices - 1));
        changed = Selected != before || Scroll != scrollBefore || activated >= 0;
        return activated;
    }

    /// <summary>The neighbour of <paramref name="i"/>, wrapping around the ends unless the button is being held.</summary>
    public static int Step(int i, int delta, int count, bool held)
    {
        int next = i + delta;
        return next >= 0 && next < count ? next : held ? i : next < 0 ? count - 1 : 0;
    }

    public void EnsureVisible()
    {
        if (Count == 0) return;
        Selected = Math.Clamp(Selected, 0, Count - 1);
        float top = Selected * RowHeight;
        if (top < Scroll) Scroll = top;
        else if (top + RowHeight + BottomPadding > Scroll + Area.Height) Scroll = top + RowHeight + BottomPadding - Area.Height;
        Scroll = Math.Clamp(Scroll, 0, MaxScroll);
    }

    public void BeginClip() =>
        Raylib.BeginScissorMode((int)Area.X, (int)Area.Y, (int)Area.Width, (int)Area.Height);

    public void EndClip(bool scrollBar = true)
    {
        Raylib.EndScissorMode();
        if (Scroll > 0) Raylib.DrawRectangle((int)Area.X, (int)Area.Y, (int)Area.Width, 1, Theme.Separator); // rows go on above
        if (scrollBar)
            Draw.ScrollBar(new Rectangle(Area.X + Area.Width + 8, Area.Y + 2, 6, Area.Height - 14), ContentHeight, Area.Height, Scroll);
    }
}
