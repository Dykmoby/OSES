using Oses.Sdk;
using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// Settings → Кнопки геймпада: the system-wide remap. Each row is a button as games know it; ✕ on a row waits for
/// the physical button that should act as it (the two buttons swap). The last row resets the remap.
/// </summary>
internal sealed class GamepadScreen : Screen
{
    private const float HeaderH = 34;
    private static readonly PadButton[] Buttons = Enum.GetValues<PadButton>();

    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight) { Count = Buttons.Length + 1 };

    public override string Title => S.Gamepad;

    public override IReadOnlyList<Hint> Hints =>
        [new(Glyph.Cross, _list.Selected < Buttons.Length ? S.GamepadAssign : S.Select, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back)];

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (activated < 0) return;

        if (activated < Buttons.Length)
        {
            PadButton game = Buttons[activated];
            App.Push(new AssignButtonOverlay(game, physical => Apply(GamepadLayout.Remap.With(game, physical), S.GamepadChanged)));
        }
        else if (!GamepadLayout.Remap.IsDefault)
        {
            Apply(GamepadRemap.Default, S.GamepadResetDone);
        }
    }

    private void Apply(GamepadRemap remap, string done)
    {
        string? error = GamepadConfig.Save(remap);
        App.Toast(error == null ? done : S.GamepadSaveFailed(error), sound: error == null ? Sfx.Done : Sfx.Error);
        App.Invalidate();
    }

    public override void Draw()
    {
        Ui.Draw.TextMid(Fonts.Small, S.GamepadIntro, Theme.Content.X + 16, Theme.Content.Y + 13, Theme.TextDim, Theme.Content.Width - 32);
        GamepadRemap remap = GamepadLayout.Remap;
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2;
            if (i == Buttons.Length)
            {
                Ui.Draw.TextMid(Fonts.BodyBold, S.GamepadReset, r.X + 16, cy, remap.IsDefault ? ink.Faint : ink.Text);
                continue;
            }

            PadButton game = Buttons[i], physical = remap.PhysicalFor(game);
            Ui.Draw.ButtonGlyph(GamepadLayout.GlyphOf(game), r.X + 16, cy);
            Ui.Draw.TextMid(Fonts.Body, S.GamepadButtonRole(game), r.X + 106, cy, ink.Text);
            Glyph pressed = GamepadLayout.GlyphOf(physical);
            float right = r.X + r.Width - 16;
            Ui.Draw.ButtonGlyph(pressed, right - Ui.Draw.GlyphWidth(pressed), cy);
            if (physical == game) Ui.Draw.TextMidRight(Fonts.Small, S.GamepadAsPrinted, right - 90, cy, ink.Faint);
            else Icons.Draw(Icon.ArrowRight, right - 104, cy, ink.Icon);
        }
        _list.EndClip();
    }
}

/// <summary>Waits up to 5 s for one press of any physical pad button; a touch cancels.</summary>
internal sealed class AssignButtonOverlay : Screen
{
    private const double Timeout = 5;
    private readonly PadButton _game;
    private readonly Action<PadButton> _onPressed;
    private double _openedAt;
    private int _shownSeconds = -1;

    public AssignButtonOverlay(PadButton game, Action<PadButton> onPressed)
    {
        _game = game;
        _onPressed = onPressed;
    }

    public override bool IsOverlay => true;
    public override bool Animating => true;
    public override IReadOnlyList<Hint> Hints => [];

    public override void OnOpen() => _openedAt = App.Now;

    public override void Update(InputFrame input)
    {
        double elapsed = App.Now - _openedAt;
        if (input.Tap.HasValue || elapsed >= Timeout) { Close(); return; }
        int left = (int)Math.Ceiling(Timeout - elapsed);
        if (left != _shownSeconds) { _shownSeconds = left; App.Invalidate(); }
        // The press that opened this overlay is not a choice.
        if (elapsed < 0.15) return;
        if (GamepadLayout.PressedPhysical() is { } physical)
        {
            Close();
            _onPressed(physical);
        }
    }

    public override void Draw()
    {
        const float w = 600, pad = 32;
        List<string> lines = Ui.Draw.Wrap(Fonts.Small, S.GamepadCaptureText, w - 2 * pad);
        float lineH = Fonts.Small.Size + 6;
        float h = 28 + Fonts.Title.Size + 18 + 26 + 18 + lines.Count * lineH + 10 + Fonts.Small.Size + 26;
        var r = new Rectangle((Theme.Width - w) / 2, MathF.Round((Theme.BodyHeight - h) / 2), w, h);
        Ui.Draw.DialogPanel(r);

        float y = r.Y + 28;
        Ui.Draw.Text(Fonts.Title, S.GamepadCaptureTitle, r.X + pad, y, Theme.Text);
        y += Fonts.Title.Size + 18;
        Glyph g = GamepadLayout.GlyphOf(_game);
        float gw = Ui.Draw.ButtonGlyph(g, r.X + pad, y + 13);
        Ui.Draw.TextMid(Fonts.Body, S.GamepadButtonRole(_game), r.X + pad + gw + 14, y + 13, Theme.Accent);
        y += 26 + 18;
        foreach (string line in lines)
        {
            Ui.Draw.Text(Fonts.Small, line, r.X + pad, y, Theme.TextDim);
            y += lineH;
        }
        Ui.Draw.Text(Fonts.Small, S.GamepadCaptureCountdown(Math.Max(1, _shownSeconds)), r.X + pad, y + 10, Theme.TextFaint);
    }
}
