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
    private const float RowHeight = 44;
    private static readonly PadButton[] Buttons = Enum.GetValues<PadButton>();

    private readonly ListView _list = new(
        new Rectangle(Theme.Margin, Theme.ContentTop + 40, Theme.Width - 2 * Theme.Margin - 10, Theme.ContentBottom - Theme.ContentTop - 44),
        RowHeight) { Count = Buttons.Length + 1 };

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
        App.Toast(error == null ? done : S.GamepadSaveFailed(error));
        App.Invalidate();
    }

    public override void Draw()
    {
        Ui.Draw.Text(Fonts.Small, S.GamepadIntro, Theme.Margin + 4, Theme.ContentTop + 10, Theme.TextDim);
        GamepadRemap remap = GamepadLayout.Remap;
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Rectangle r = _list.RowRect(i);
            bool sel = i == _list.Selected;
            var row = new Rectangle(r.X, r.Y + 3, r.Width, r.Height - 6);
            Ui.Draw.Panel(row, 10, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(row, 10, 2, Theme.Accent);
            float cy = row.Y + row.Height / 2;
            float ty = cy - Fonts.Body.Size / 2f - 1;

            if (i == Buttons.Length)
            {
                Ui.Draw.Text(Fonts.Body, S.GamepadReset, row.X + 18, ty, remap.IsDefault ? Theme.TextFaint : Theme.Text);
                continue;
            }

            PadButton game = Buttons[i];
            float x = row.X + 16;
            Glyph g = GamepadLayout.GlyphOf(game);
            float w = Ui.Draw.GlyphWidth(g);
            Ui.Draw.ButtonGlyph(g, Ui.Draw.IsPill(g) ? x + 11 : x + w / 2, cy);
            Ui.Draw.Text(Fonts.Body, S.GamepadButtonRole(game), x + 70, ty, Theme.Text);

            PadButton physical = remap.PhysicalFor(game);
            float right = row.X + row.Width - 16;
            Glyph pg = GamepadLayout.GlyphOf(physical);
            float pw = Ui.Draw.GlyphWidth(pg);
            Ui.Draw.ButtonGlyph(pg, Ui.Draw.IsPill(pg) ? right - pw + 11 : right - pw / 2, cy);
            string note = physical == game ? S.GamepadAsPrinted : "→";
            Ui.Draw.TextRight(Fonts.Small, note, right - 70, cy - Fonts.Small.Size / 2f - 1, physical == game ? Theme.TextFaint : Theme.Warning);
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
        const float w = 560;
        float textW = w - 64;
        List<string> lines = Ui.Draw.Wrap(Fonts.Body, S.GamepadCaptureText, textW);
        float textH = lines.Count * (Fonts.Body.Size + 7);
        float h = 32 + Fonts.Title.Size + 20 + 40 + 20 + textH + 20 + Fonts.Small.Size + 28;
        var r = new Rectangle((Theme.Width - w) / 2, MathF.Max(60, (Theme.Height - Theme.HintBarHeight - h) / 2), w, h);
        Ui.Draw.Panel(r, 16, Theme.Panel);
        Ui.Draw.PanelOutline(r, 16, 1.5f, Theme.Accent);

        float y = r.Y + 32;
        Ui.Draw.Text(Fonts.Title, S.GamepadCaptureTitle, r.X + 32, y, Theme.Text);
        y += Fonts.Title.Size + 20;
        Glyph g = GamepadLayout.GlyphOf(_game);
        float gw = Ui.Draw.GlyphWidth(g) * 1.6f;
        Ui.Draw.ButtonGlyph(g, Ui.Draw.IsPill(g) ? r.X + w / 2 - gw / 2 + 18 : r.X + w / 2, y + 20, Ui.Draw.IsPill(g) ? 11 : 18);
        y += 40 + 20;
        for (int i = 0; i < lines.Count; i++)
            Ui.Draw.Text(Fonts.Body, lines[i], r.X + 32, y + i * (Fonts.Body.Size + 7), Theme.TextDim);
        y += textH + 20;
        Ui.Draw.Text(Fonts.Small, S.GamepadCaptureCountdown(Math.Max(1, _shownSeconds)), r.X + 32, y, Theme.TextFaint);
    }
}
