using System.Numerics;
using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>
/// A game starts like a cassette in a video recorder: a bay comes up behind its cartridge, pulls the cartridge in and
/// shuts, then the whole picture goes down and dark. <see cref="Sfx.Insert"/> is one recording of all of it: change
/// the moments here and in tools/Sounds/build.py together.
/// </summary>
internal sealed class LaunchAnimation
{
    private const float BayUp = 0.30f, In = 0.34f, Locked = 0.84f, ShutterFrom = 0.97f, Shut = 1.10f, LeaveFrom = 1.20f, Dark = 1.80f, End = 1.85f;

    private const float CenterX = Theme.Width / 2f;
    /// <summary>The bay: its top edge and half width, then those of its opening.</summary>
    private const float Top = 44, HalfWidth = 158, OpeningTop = 62, OpeningHalf = 126;
    /// <summary>The point everything inside the bay shrinks to, and the scale at its back wall, where the cartridge stops.</summary>
    private const float VanishY = 200, BackScale = 0.78f;
    /// <summary>Visible height of a cartridge taken out of the slot.</summary>
    private const float CartridgeHeight = 272;

    private readonly float _frontY;
    private double? _last;
    private float _time;

    /// <param name="frontY">Upper edge of the body's front: the bay comes up from behind it.</param>
    public LaunchAnimation(float frontY) => _frontY = frontY;

    public bool Finished => _time >= End;

    /// <summary>The first call is the start: it comes in the tick after the one that plays the sound.</summary>
    /// <param name="mayLeave">False holds the picture on the shut bay until the shell is ready to exit.</param>
    public void Advance(double now, bool mayLeave)
    {
        float time = _time + (float)(now - (_last ?? now));
        _last = now;
        _time = mayLeave ? time : MathF.Min(time, MathF.Max(_time, LeaveFrom));
    }

    /// <summary>How far the neighbours have gone down to make room for the bay, 0–1.</summary>
    public float NeighboursDown => EaseInOut(Part(0, BayUp));

    /// <summary>How far the whole picture has gone down, in pixels.</summary>
    public float Drop
    {
        get
        {
            float p = Part(LeaveFrom, Dark);
            return Theme.Height * p * p;
        }
    }

    /// <summary>Black over the picture, 0–1.</summary>
    public float Darkness => Part(LeaveFrom + 0.1f, Dark);

    private float Part(float from, float to) => Math.Clamp((_time - from) / (to - from), 0, 1);
    private static float EaseInOut(float p) => p * p * (3 - 2 * p);

    /// <summary>Everything gives a little when the cartridge locks.</summary>
    private float Jolt => _time < Locked ? 0 : 5 * MathF.Exp(-(_time - Locked) / 0.05f);

    /// <summary>The bay with the cartridge in it. The body's front is drawn over its lower edge.</summary>
    /// <param name="drawCartridge">Draws the cartridge in its usual place, hidden below the given line.</param>
    public void Draw(Action<float> drawCartridge, float cartridgeY)
    {
        Palette p = Theme.Palette;
        float rise = 1 - EaseInOut(Part(0, BayUp));
        float y = MathF.Round(rise * (_frontY - Top) + Jolt), bottom = _frontY + 20;

        var housing = new Rectangle(CenterX - HalfWidth, Top + y, 2 * HalfWidth, bottom - Top);
        Ui.Draw.Panel(new Rectangle(housing.X - 3, housing.Y - 2, housing.Width + 6, housing.Height), 16, p.BodyShadow);
        Ui.Draw.Panel(housing, 14, p.BodyHighlight);
        Ui.Draw.Panel(new Rectangle(housing.X, housing.Y + 3, housing.Width, housing.Height), 14, p.BodyBottom);
        Vector2 lamp = new(CenterX + HalfWidth - 18, Top + y + 11);
        Raylib.DrawCircleSector(lamp, 6, 0, 360, 24, p.Ink);
        Raylib.DrawCircleSector(lamp, 4, 0, 360, 24, _time >= Locked ? Theme.Success : p.Engraving);

        // Inside: walls and a floor going to the back.
        var opening = new Rectangle(CenterX - OpeningHalf, OpeningTop + y, 2 * OpeningHalf, _frontY - OpeningTop);
        Ui.Draw.Panel(new Rectangle(opening.X - 3, opening.Y - 3, opening.Width + 6, opening.Height + 20), 8, p.BodyShadow);
        Color wall = Palette.Mix(p.Ink, p.Cream, 0.11f);
        Raylib.DrawRectangleRec(opening, wall);
        Vector2 frontLeft = new(opening.X, opening.Y + opening.Height), frontRight = new(opening.X + opening.Width, frontLeft.Y);
        Vector2 backLeft = Inside(frontLeft, y), backRight = Inside(frontRight, y), backTop = Inside(new(opening.X, opening.Y), y);
        Color floor = Palette.Mix(p.Ink, p.Cream, 0.22f);
        Raylib.DrawTriangle(frontLeft, frontRight, backRight, floor);
        Raylib.DrawTriangle(frontLeft, backRight, backLeft, floor);
        Raylib.DrawRectangleRec(new Rectangle(backTop.X, backTop.Y, backRight.X - backLeft.X, backLeft.Y - backTop.Y), p.Ink);

        float depth = EaseInOut(Part(In, Locked));
        if (depth <= 0)
        {
            drawCartridge(_frontY);
            return;
        }
        float scale = 1 - (1 - BackScale) * depth;
        Rlgl.PushMatrix();
        Rlgl.Translatef(CenterX, VanishY + y, 0);
        Rlgl.Scalef(scale, scale, 1);
        Rlgl.Translatef(-CenterX, -VanishY, 0);
        drawCartridge(cartridgeY + CartridgeHeight - Cartridge.BelowBottom);
        Rlgl.PopMatrix();
        Raylib.DrawRectangleRec(opening, Raylib.Fade(Color.Black, 0.3f * depth));

        float shut = Part(ShutterFrom, Shut);
        if (shut <= 0) return;
        var shutter = new Rectangle(opening.X, opening.Y, opening.Width, MathF.Round(opening.Height * shut * shut));
        Raylib.DrawRectangleRec(shutter, p.Plastic);
        float edge = shutter.Y + shutter.Height;
        for (float line = edge - 28; line > shutter.Y; line -= 28)
            Raylib.DrawRectangleRec(new Rectangle(shutter.X, line, shutter.Width, 2), Palette.Scale(p.Plastic, 0.7f));
        Raylib.DrawRectangleRec(new Rectangle(shutter.X, edge - 3, shutter.Width, 3), Palette.Mix(p.Plastic, Color.White, 0.2f));
    }

    /// <summary>Where a point of the opening's edge is on the back wall.</summary>
    private static Vector2 Inside(Vector2 v, float y) =>
        new(CenterX + (v.X - CenterX) * BackScale, VanishY + y + (v.Y - VanishY - y) * BackScale);
}
