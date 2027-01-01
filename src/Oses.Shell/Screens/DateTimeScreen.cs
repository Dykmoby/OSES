using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Manual date and time, offered only when NTP is not synchronised. ←→ field, ↑↓ value, ✕ apply.</summary>
internal sealed class DateTimeScreen : Screen
{
    private int _field;
    private int _day, _month, _year, _hour, _minute;
    private Rectangle[] _fieldRects = new Rectangle[5];
    private Rectangle[] _upRects = new Rectangle[5];
    private Rectangle[] _downRects = new Rectangle[5];
    private Rectangle _applyRect;

    public override string Title => S.DtTitle;

    public override IReadOnlyList<Hint> Hints =>
        [new(Glyph.Cross, S.DtApply, Act.Confirm), new(Glyph.DPad, S.HintValue, Act.Up), new(Glyph.Circle, S.Back, Act.Back)];

    public override void OnOpen()
    {
        DateTimeOffset t = App.Status.Current.Time;
        (_day, _month, _year, _hour, _minute) = (t.Day, t.Month, t.Year, t.Hour, t.Minute);
    }

    public override void Update(InputFrame input)
    {
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left: Select(Math.Max(0, _field - 1)); break;
                case Act.Right: Select(Math.Min(4, _field + 1)); break;
                case Act.Up: Change(_field, +1); break;
                case Act.Down: Change(_field, -1); break;
                case Act.Confirm: _ = ApplyAsync(); return;
                case Act.Back: Close(); return;
            }
        }
        if (input.Tap is { } tap)
        {
            for (int i = 0; i < 5; i++)
            {
                if (Raylib.CheckCollisionPointRec(tap, _upRects[i])) { Select(i); Change(i, +1); }
                else if (Raylib.CheckCollisionPointRec(tap, _downRects[i])) { Select(i); Change(i, -1); }
                else if (Raylib.CheckCollisionPointRec(tap, _fieldRects[i])) Select(i);
            }
            if (Raylib.CheckCollisionPointRec(tap, _applyRect)) _ = ApplyAsync();
        }
    }

    private void Select(int field)
    {
        if (field == _field) return;
        _field = field;
        Sounds.Play(Sfx.Move);
    }

    private void Change(int field, int d)
    {
        Sounds.Play(Sfx.Move);
        static int Wrap(int v, int min, int max) => v < min ? max : v > max ? min : v;
        switch (field)
        {
            case 0: _day = Wrap(_day + d, 1, DateTime.DaysInMonth(_year, _month)); break;
            case 1: _month = Wrap(_month + d, 1, 12); break;
            case 2: _year = Math.Clamp(_year + d, 2024, 2099); break;
            case 3: _hour = Wrap(_hour + d, 0, 23); break;
            case 4: _minute = Wrap(_minute + d, 0, 59); break;
        }
        _day = Math.Min(_day, DateTime.DaysInMonth(_year, _month));
    }

    private async Task ApplyAsync()
    {
        var busy = new BusyOverlay(S.PleaseWait);
        App.Push(busy);
        CommandResult r = await App.Sys.SetTimeAsync(new DateTime(_year, _month, _day, _hour, _minute, 0, DateTimeKind.Local));
        App.Pop(busy);
        if (!r.Ok)
        {
            App.Push(Dialog.Failure(S.DtSetFailed(r.Error!)));
            return;
        }
        App.Status.Refresh();
        App.Toast(S.DtSet);
        Close();
    }

    public override void Draw()
    {
        Rectangle area = Theme.Content;
        Ui.Draw.TextMid(Fonts.Small, S.DtHint, area.X + 16, area.Y + 13, Theme.TextDim, area.Width - 32);

        string[] values = [_day.ToString("00"), _month.ToString("00"), _year.ToString(), _hour.ToString("00"), _minute.ToString("00")];
        float[] widths = [100, 100, 180, 100, 100];
        string[] seps = [".", ".", "", ":", ""];
        const float gap = 26, gapAfterDate = 40, h = 84, y = 190;
        float x = (Theme.Width - (widths.Sum() + 3 * gap + gapAfterDate)) / 2;
        for (int i = 0; i < 5; i++)
        {
            var r = new Rectangle(x, y, widths[i], h);
            _fieldRects[i] = r;
            bool sel = i == _field;
            Ui.Draw.Panel(r, 10, sel ? Theme.Accent : Theme.Raised);
            Ui.Draw.TextCentered(Fonts.Big, values[i], r, sel ? Theme.OnAccent : Theme.Text);
            Ui.Draw.TextCentered(Fonts.Small, S.DtFields[i], new Rectangle(r.X - 12, 104, r.Width + 24, 26), sel ? Theme.Text : Theme.TextDim);

            // Touch arrows above and below the field.
            _upRects[i] = new Rectangle(r.X, y - 54, r.Width, 48);
            _downRects[i] = new Rectangle(r.X, y + h + 6, r.Width, 48);
            float cx = r.X + r.Width / 2;
            Color arrow = sel ? Theme.Accent : Theme.TextFaint;
            float up = y - 32, down = y + h + 18;
            Raylib.DrawTriangle(new(cx, up), new(cx - 13, up + 15), new(cx + 13, up + 15), arrow);
            Raylib.DrawTriangle(new(cx - 13, down), new(cx, down + 15), new(cx + 13, down), arrow);

            x += widths[i];
            if (seps[i].Length > 0)
                Ui.Draw.TextCentered(Fonts.Big, seps[i], new Rectangle(x, y, gap, h), Theme.TextDim);
            x += i == 2 ? gapAfterDate : gap;
        }

        _applyRect = new Rectangle((Theme.Width - 240) / 2f, 350, 240, 54);
        Ui.Draw.Button(_applyRect, S.DtApply, selected: true);
    }
}
