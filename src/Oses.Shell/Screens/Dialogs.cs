using Oses.Shell.Input;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Centered dialog with a title, text and one or two buttons.</summary>
internal class Dialog : Screen
{
    private readonly string _title;
    private readonly string _text;
    private readonly string[] _buttons;
    private readonly Action<int>? _onResult;
    private readonly Color _accent;
    private int _selected;
    private Rectangle[] _buttonRects = [];

    /// <param name="onResult">Index of the chosen button, or -1 for ○.</param>
    public Dialog(string title, string text, string[] buttons, Action<int>? onResult, bool danger = false, int initial = 0)
    {
        _title = title;
        _text = text;
        _buttons = buttons;
        _onResult = onResult;
        _accent = danger ? Theme.Danger : Theme.Accent;
        _selected = initial;
    }

    public static Dialog Message(string title, string text, Action? onClose = null) =>
        new(title, text, [S.Ok], _ => onClose?.Invoke());

    public static Dialog Confirm(string title, string text, string confirmLabel, Action onConfirm, bool danger = false) =>
        // Safe default: the cancel button is selected first for dangerous actions.
        new(title, text, [S.Cancel, confirmLabel], i => { if (i == 1) onConfirm(); }, danger, danger ? 0 : 1);

    public override bool IsOverlay => true;

    public override IReadOnlyList<Hint> Hints =>
        _buttons.Length > 1 ? [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Cancel, Act.Back)]
                            : [new(Glyph.Cross, S.Ok, Act.Confirm)];

    public override void Update(InputFrame input)
    {
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left: _selected = Math.Max(0, _selected - 1); break;
                case Act.Right: _selected = Math.Min(_buttons.Length - 1, _selected + 1); break;
                case Act.Confirm: Finish(_selected); return;
                case Act.Back: Finish(_buttons.Length == 1 ? 0 : -1); return;
            }
        }
        if (input.Tap is { } tap)
            for (int i = 0; i < _buttonRects.Length; i++)
                if (Raylib.CheckCollisionPointRec(tap, _buttonRects[i])) { Finish(i); return; }
    }

    private void Finish(int result)
    {
        Close();
        _onResult?.Invoke(result);
    }

    public override void Draw()
    {
        const float w = 560;
        float textW = w - 64;
        List<string> lines = Ui.Draw.Wrap(Fonts.Body, _text, textW);
        float textH = lines.Count * (Fonts.Body.Size + 7);
        float h = 32 + Fonts.Title.Size + 16 + textH + 28 + 52 + 28;
        var r = new Rectangle((Theme.Width - w) / 2, MathF.Max(60, (Theme.Height - Theme.HintBarHeight - h) / 2), w, h);
        Ui.Draw.Panel(r, 16, Theme.Panel);
        Ui.Draw.PanelOutline(r, 16, 1.5f, Theme.Separator);

        float y = r.Y + 32;
        Ui.Draw.TextFit(Fonts.Title, _title, r.X + 32, y, textW, Theme.Text);
        y += Fonts.Title.Size + 16;
        for (int i = 0; i < lines.Count; i++)
            Ui.Draw.Text(Fonts.Body, lines[i], r.X + 32, y + i * (Fonts.Body.Size + 7), Theme.TextDim);
        y += textH + 28;

        float bw = _buttons.Length == 1 ? 180 : (w - 64 - 16) / 2;
        _buttonRects = new Rectangle[_buttons.Length];
        float bx = r.X + r.Width - 32 - (bw * _buttons.Length + 16 * (_buttons.Length - 1));
        for (int i = 0; i < _buttons.Length; i++)
        {
            var b = new Rectangle(bx + i * (bw + 16), y, bw, 52);
            _buttonRects[i] = b;
            bool sel = i == _selected;
            bool primary = i == _buttons.Length - 1 && _buttons.Length > 1;
            Ui.Draw.Panel(b, 10, sel ? (primary ? _accent : Theme.Accent) : Theme.PanelHover);
            if (sel) Ui.Draw.PanelOutline(b, 10, 2, Theme.Text);
            Ui.Draw.TextCentered(Fonts.BodyBold, _buttons[i], b, Theme.Text);
        }
    }
}

/// <summary>Modal "please wait" with a spinner; closed by its owner.</summary>
internal sealed class BusyOverlay : Screen
{
    private readonly string _text;
    public BusyOverlay(string text) => _text = text;
    public override bool IsOverlay => true;
    public override bool Animating => true;
    public override IReadOnlyList<Hint> Hints => [];
    public override void Update(InputFrame input) { }

    public override void Draw()
    {
        float w = MathF.Max(320, Ui.Draw.Width(Fonts.Body, _text) + 140);
        var r = new Rectangle((Theme.Width - w) / 2, 180, w, 96);
        Ui.Draw.Panel(r, 16, Theme.Panel);
        Ui.Draw.PanelOutline(r, 16, 1.5f, Theme.Separator);
        Ui.Draw.Spinner(r.X + 52, r.Y + r.Height / 2, 18, App.Now, Theme.Accent);
        Ui.Draw.Text(Fonts.Body, _text, r.X + 92, r.Y + (r.Height - Fonts.Body.Size) / 2 - 1, Theme.Text);
    }
}
