using Oses.Shell.Input;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Centered dialog with a title, text and one to three buttons.</summary>
internal class Dialog : Screen
{
    private readonly string _title;
    private readonly string _text;
    private readonly string[] _buttons;
    private readonly Action<int>? _onResult;
    private int _selected;
    private Rectangle[] _buttonRects = [];

    /// <param name="onResult">Index of the chosen button, or -1 for ○.</param>
    public Dialog(string title, string text, string[] buttons, Action<int>? onResult, bool danger = false, int initial = 0)
    {
        _title = title;
        _text = text;
        _buttons = buttons;
        _onResult = onResult;
        DangerButton = danger ? buttons.Length - 1 : -1;
        _selected = initial;
    }

    public static Dialog Message(string title, string text, Action? onClose = null) =>
        new(title, text, [S.Ok], _ => onClose?.Invoke());

    /// <summary>A message that something went wrong: the same, but heard as an error.</summary>
    public static Dialog Failure(string text, string title = S.Error, Action? onClose = null) =>
        new(title, text, [S.Ok], _ => onClose?.Invoke()) { IsFailure = true };

    public static Dialog Confirm(string title, string text, string confirmLabel, Action onConfirm, bool danger = false) =>
        // Safe default: the cancel button is selected first for dangerous actions.
        new(title, text, [S.Cancel, confirmLabel], i => { if (i == 1) onConfirm(); }, danger, danger ? 0 : 1);

    public bool IsFailure { get; init; }
    public int DangerButton { get; init; }
    /// <summary>What ○ is called.</summary>
    public string BackLabel { get; init; } = S.Cancel;
    public override bool IsOverlay => true;
    public override Sfx OpenSound => IsFailure ? Sfx.Error : Sfx.Confirm;

    public override IReadOnlyList<Hint> Hints =>
        _buttons.Length > 1 ? [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, BackLabel, Act.Back)]
                            : [new(Glyph.Cross, S.Ok, Act.Confirm)];

    public override void Update(InputFrame input)
    {
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left: Select(_selected - 1); break;
                case Act.Right: Select(_selected + 1); break;
                case Act.Confirm: Finish(_selected); return;
                case Act.Back: Finish(_buttons.Length == 1 ? 0 : -1); return;
            }
        }
        if (input.Tap is { } tap)
            for (int i = 0; i < _buttonRects.Length; i++)
                if (Raylib.CheckCollisionPointRec(tap, _buttonRects[i])) { Finish(i); return; }
    }

    private void Select(int i)
    {
        i = Math.Clamp(i, 0, _buttons.Length - 1);
        if (i == _selected) return;
        _selected = i;
        Sounds.Play(Sfx.Move);
    }

    private void Finish(int result)
    {
        Close();
        if (result > 0) Sounds.Play(Sfx.Confirm); // the first button only closes the dialog
        _onResult?.Invoke(result);
    }

    public override void Draw()
    {
        const float w = 600, pad = 32, buttonH = 54, gap = 14;
        const float textW = w - 2 * pad;
        // A long title (the name of a game) goes to a second line rather than being cut.
        List<string> title = Ui.Draw.Wrap(Fonts.Title, _title, textW);
        List<string> lines = _text.Length > 0 ? Ui.Draw.Wrap(Fonts.Small, _text, textW) : [];
        float titleLine = Fonts.Title.Size + 2, textLine = Fonts.Small.Size + 6;
        float h = 26 + title.Count * titleLine + 14 + lines.Count * textLine + 20 + buttonH + 28;
        var r = new Rectangle((Theme.Width - w) / 2, MathF.Round(MathF.Max(6, (Theme.BodyHeight - h) / 2)), w, h);
        Ui.Draw.DialogPanel(r);

        float y = r.Y + 26;
        foreach (string line in title)
        {
            Ui.Draw.Text(Fonts.Title, line, r.X + pad, y, Theme.Text);
            y += titleLine;
        }
        y += 14;
        foreach (string line in lines)
        {
            Ui.Draw.Text(Fonts.Small, line, r.X + pad, y, Theme.TextDim);
            y += textLine;
        }
        y += 20;

        float bw = _buttons.Length == 1 ? 200 : (textW - gap * (_buttons.Length - 1)) / _buttons.Length;
        _buttonRects = new Rectangle[_buttons.Length];
        float bx = r.X + w - pad - (bw * _buttons.Length + gap * (_buttons.Length - 1));
        for (int i = 0; i < _buttons.Length; i++)
        {
            _buttonRects[i] = new Rectangle(bx + i * (bw + gap), y, bw, buttonH);
            Ui.Draw.Button(_buttonRects[i], _buttons[i], i == _selected, danger: i == DangerButton);
        }
    }
}

/// <summary>Modal "please wait" with a spinner; closed by its owner.</summary>
internal sealed class BusyOverlay : Screen
{
    private readonly string _text;
    private readonly double _delay;
    private double _openedAt;

    /// <param name="delay">Shown only when the work takes longer than this, in seconds.</param>
    public BusyOverlay(string text, double delay = 0) => (_text, _delay) = (text, delay);

    public override void OnOpen() => _openedAt = App.Now;
    public override bool Hidden => App.Now - _openedAt < _delay;
    public override bool HoldsScreensaver => true;
    public override Sfx OpenSound => _delay > 0 ? Sfx.None : Sfx.Confirm;
    public override bool IsOverlay => true;
    public override bool Animating => true;
    public override Sfx CloseSound => Sfx.None;
    public override IReadOnlyList<Hint> Hints => [];
    public override void Update(InputFrame input) { }

    public override void Draw()
    {
        float w = MathF.Max(320, Ui.Draw.Width(Fonts.Body, _text) + 124);
        var r = new Rectangle(MathF.Round((Theme.Width - w) / 2), 172, w, 92);
        Ui.Draw.DialogPanel(r);
        Ui.Draw.Spinner(r.X + 50, r.Y + r.Height / 2, 18, App.Now, Theme.Accent);
        Ui.Draw.TextMid(Fonts.Body, _text, r.X + 86, r.Y + r.Height / 2, Theme.Text);
    }
}
