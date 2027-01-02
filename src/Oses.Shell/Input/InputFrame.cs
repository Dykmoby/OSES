using System.Numerics;
using System.Text;
using Raylib_cs;

namespace Oses.Shell.Input;

/// <summary>Logical actions. Directions repeat while held.</summary>
internal enum Act { Up, Down, Left, Right, Confirm, Back, Menu, Square, Triangle, L1, R1, Select }

/// <summary>Input of one loop tick, already mapped from gamepad, touch/mouse, keyboard or the test script.</summary>
internal sealed class InputFrame
{
    public readonly List<Act> Actions = new(4);
    /// <summary>Directions in <see cref="Actions"/> that come from holding the button, not from a new press.</summary>
    public readonly List<Act> Repeats = new(4);
    /// <summary>Finger/mouse released without dragging: a tap at this point.</summary>
    public Vector2? Tap;
    /// <summary>Where the current touch started (valid while <see cref="PointerDown"/> or on the tick of a tap).</summary>
    public Vector2 PointerStart;
    public bool PointerDown;
    /// <summary>How far the current touch has moved from its start.</summary>
    public Vector2 Swipe;
    /// <summary>Vertical drag this tick in pixels (positive: finger moved down) — scrolls lists.</summary>
    public float DragY;
    /// <summary>The right stick, which only moves the cursor in a text; repeats while held.</summary>
    public readonly List<Act> Caret = new(2);
    /// <summary>□ is being held, repeats like the directions. The press itself is <see cref="Act.Square"/>.</summary>
    public bool EraseRepeat;
    /// <summary>R2: a line break in a text.</summary>
    public bool LineBreak;
    /// <summary>Text typed on a physical keyboard (PC).</summary>
    public string Typed = "";
    /// <summary>Enter on a physical keyboard; also reported as <see cref="Act.Confirm"/>.</summary>
    public bool EnterKey;

    public bool Has(Act a) => Actions.Contains(a);
    public bool IsRepeat(Act a) => Repeats.Contains(a);
    public bool Any => Actions.Count > 0 || Tap.HasValue || DragY != 0 || Typed.Length > 0 || EnterKey || Caret.Count > 0 || EraseRepeat || LineBreak;

    public void Clear()
    {
        Actions.Clear();
        Repeats.Clear();
        Caret.Clear();
        EraseRepeat = LineBreak = false;
        Tap = null;
        DragY = 0;
        Typed = "";
        EnterKey = false;
    }
}

/// <summary>Turns a held button into repeated presses.</summary>
internal sealed class Repeater
{
    private double _heldSince = -1, _last;

    public (bool Fire, bool Repeat) Update(bool down, double now)
    {
        if (!down) { _heldSince = -1; return default; }
        if (_heldSince < 0)
        {
            _heldSince = _last = now;
            return (true, false);
        }
        if (now - _heldSince < InputReader.RepeatDelay || now - _last < InputReader.RepeatInterval) return default;
        _last = now;
        return (true, true);
    }
}

/// <summary>Reads raylib input once per tick into an <see cref="InputFrame"/>.</summary>
internal sealed class InputReader
{
    public const double RepeatDelay = 0.38, RepeatInterval = 0.085;
    private const float DragThreshold = 14;

    private static readonly Act[] Directions = [Act.Up, Act.Down, Act.Left, Act.Right];
    private readonly Repeater[] _directions = [new(), new(), new(), new()], _caret = [new(), new(), new(), new()];
    private readonly Repeater _erase = new();
    private const double LineBreakPause = 0.12;
    private double _lineBreakSeen = -1;

    private bool _pointerWasDown;
    private bool _dragging;
    private Vector2 _pointerStart;
    private Vector2 _pointerLast;

    public readonly InputFrame Frame = new();

    /// <summary>True while a direction is held: the loop keeps ticking quickly for key repeat.</summary>
    public bool DirectionHeld { get; private set; }

    /// <param name="ignore">A script presses the buttons now.</param>
    public InputFrame Read(double now, bool ignore = false)
    {
        InputFrame f = Frame;
        f.Clear();
        if (ignore) return f;
        GamepadLayout.RefreshPads(now);

        // ── Directions with repeat: keyboard arrows, D-pad, left stick ──
        DirectionHeld = false;
        for (int d = 0; d < 4; d++)
        {
            bool down = DirectionDown(Directions[d]);
            DirectionHeld |= down;
            (bool fire, bool repeat) = _directions[d].Update(down, now);
            if (fire) f.Actions.Add(Directions[d]);
            if (repeat) f.Repeats.Add(Directions[d]);

            bool caret = GamepadLayout.RightStick(Directions[d]);
            DirectionHeld |= caret;
            if (_caret[d].Update(caret, now).Fire) f.Caret.Add(Directions[d]);
        }

        // ── Gamepad buttons ──
        foreach (int pad in GamepadLayout.Pads)
        {
            foreach ((GamepadButton button, Act action) in GamepadLayout.Buttons)
                if (Raylib.IsGamepadButtonPressed(pad, button) && !f.Actions.Contains(action))
                    f.Actions.Add(action);
        }
        // R2 of the console bounces, so a press counts only after the button has been up for a while.
        bool lineBreak = GamepadLayout.Pads.Any(p => Raylib.IsGamepadButtonPressed(p, GamepadLayout.LineBreak));
        if (lineBreak && now - _lineBreakSeen >= LineBreakPause) f.LineBreak = true;
        if (lineBreak || GamepadLayout.Pads.Any(p => Raylib.IsGamepadButtonDown(p, GamepadLayout.LineBreak))) _lineBreakSeen = now;
        bool erase = GamepadLayout.Pads.Any(p => Raylib.IsGamepadButtonDown(p, GamepadLayout.Erase));
        DirectionHeld |= erase;
        f.EraseRepeat = _erase.Update(erase, now).Repeat;

        // ── Keyboard (PC) ──
        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter))
        {
            f.EnterKey = true;
            f.Actions.Add(Act.Confirm);
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) f.Actions.Add(Act.Back);
        if (Raylib.IsKeyPressed(KeyboardKey.Tab) || Raylib.IsKeyPressed(KeyboardKey.F1)) f.Actions.Add(Act.Menu);
        if (Raylib.IsKeyPressed(KeyboardKey.F2)) f.Actions.Add(Act.Triangle);
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) f.Actions.Add(Act.Square);
        if (Raylib.IsKeyPressed(KeyboardKey.F3)) f.Actions.Add(Act.Select);
        if (Raylib.IsKeyPressed(KeyboardKey.PageUp)) f.Actions.Add(Act.L1);
        if (Raylib.IsKeyPressed(KeyboardKey.PageDown)) f.Actions.Add(Act.R1);

        int ch;
        StringBuilder? typed = null;
        while ((ch = Raylib.GetCharPressed()) != 0)
        {
            if (ch < 32 || ch > 0xFFFF) continue;
            (typed ??= new StringBuilder()).Append((char)ch);
        }
        if (typed != null) f.Typed = typed.ToString();

        // ── Touch / mouse: tap = select + confirm, drag = scroll ──
        // raylib DRM reports the touchscreen as the left mouse button (BTN_TOUCH) with ABS_X/ABS_Y as the mouse
        // position, so the mouse API covers both the console's touch and a PC mouse.
        bool pointerDown = Raylib.IsMouseButtonDown(MouseButton.Left);
        Vector2 pos = Raylib.GetMousePosition();
        if (pointerDown && !_pointerWasDown)
        {
            _pointerStart = pos;
            _pointerLast = pos;
            _dragging = false;
        }
        else if (pointerDown)
        {
            if (!_dragging && Vector2.Distance(pos, _pointerStart) > DragThreshold)
                _dragging = true;
            if (_dragging)
                f.DragY = pos.Y - _pointerLast.Y;
            _pointerLast = pos;
        }
        else if (_pointerWasDown && !_dragging)
        {
            f.Tap = _pointerStart;
        }
        _pointerWasDown = pointerDown;
        f.PointerDown = pointerDown;
        f.PointerStart = _pointerStart;
        f.Swipe = pointerDown ? pos - _pointerStart : default;

        float wheel = Raylib.GetMouseWheelMove();
        if (wheel != 0) f.DragY += wheel * 60;

        return f;
    }

    private static bool DirectionDown(Act dir)
    {
        KeyboardKey key = dir switch { Act.Up => KeyboardKey.Up, Act.Down => KeyboardKey.Down, Act.Left => KeyboardKey.Left, _ => KeyboardKey.Right };
        if (Raylib.IsKeyDown(key)) return true;

        GamepadButton dpad = dir switch
        {
            Act.Up => GamepadButton.LeftFaceUp, Act.Down => GamepadButton.LeftFaceDown,
            Act.Left => GamepadButton.LeftFaceLeft, _ => GamepadButton.LeftFaceRight,
        };
        foreach (int pad in GamepadLayout.Pads)
        {
            if (Raylib.IsGamepadButtonDown(pad, dpad)) return true;
            float v = dir is Act.Up or Act.Down
                ? Raylib.GetGamepadAxisMovement(pad, GamepadAxis.LeftY)
                : Raylib.GetGamepadAxisMovement(pad, GamepadAxis.LeftX);
            if (dir is Act.Up or Act.Left ? v < -GamepadLayout.StickThreshold : v > GamepadLayout.StickThreshold) return true;
        }
        return false;
    }
}
