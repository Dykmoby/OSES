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
                case Act.Left: _field = Math.Max(0, _field - 1); break;
                case Act.Right: _field = Math.Min(4, _field + 1); break;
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
                if (Raylib.CheckCollisionPointRec(tap, _upRects[i])) { _field = i; Change(i, +1); }
                else if (Raylib.CheckCollisionPointRec(tap, _downRects[i])) { _field = i; Change(i, -1); }
                else if (Raylib.CheckCollisionPointRec(tap, _fieldRects[i])) _field = i;
            }
            if (Raylib.CheckCollisionPointRec(tap, _applyRect)) _ = ApplyAsync();
        }
    }

    private void Change(int field, int d)
    {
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
            App.Push(Dialog.Message(S.Error, S.DtSetFailed(r.Error!)));
            return;
        }
        App.Status.Refresh();
        App.Toast(S.DtSet);
        Close();
    }

    public override void Draw()
    {
        Ui.Draw.Paragraph(Fonts.Body, S.DtHint, Theme.Margin + 8, Theme.ContentTop + 16, Theme.Width - 2 * Theme.Margin - 16, Theme.TextDim);

        string[] values = [_day.ToString("00"), _month.ToString("00"), _year.ToString(), _hour.ToString("00"), _minute.ToString("00")];
        float[] widths = [96, 96, 150, 96, 96];
        string[] seps = [".", ".", "", ":", ""];
        float gapAfterDate = 56;
        float total = widths.Sum() + 4 * 30 + gapAfterDate - 30;
        float x = (Theme.Width - total) / 2;
        float y = 212;
        for (int i = 0; i < 5; i++)
        {
            var r = new Rectangle(x, y, widths[i], 84);
            _fieldRects[i] = r;
            bool sel = i == _field;
            Ui.Draw.Panel(r, 12, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(r, 12, 2.5f, Theme.Accent);
            Ui.Draw.TextCentered(Fonts.Big, values[i], r, Theme.Text);
            Ui.Draw.TextCentered(Fonts.Small, S.DtFields[i], new Rectangle(r.X - 10, r.Y - 30, r.Width + 20, 22), sel ? Theme.Text : Theme.TextDim);

            // Touch arrows above and below the field.
            _upRects[i] = new Rectangle(r.X, r.Y - 72, r.Width, 40);
            _downRects[i] = new Rectangle(r.X, r.Y + r.Height + 2, r.Width, 40);
            float cx = r.X + r.Width / 2;
            Color ac = sel ? Theme.Text : Theme.TextFaint;
            float ut = r.Y - 58;
            Raylib.DrawTriangle(new(cx, ut), new(cx - 12, ut + 14), new(cx + 12, ut + 14), ac);
            float dt = r.Y + r.Height + 12;
            Raylib.DrawTriangle(new(cx - 12, dt), new(cx, dt + 14), new(cx + 12, dt), ac);

            x += widths[i];
            if (seps[i].Length > 0)
                Ui.Draw.TextCentered(Fonts.Big, seps[i], new Rectangle(x, y, 30, 84), Theme.TextDim);
            x += i == 2 ? gapAfterDate : 30;
        }

        _applyRect = new Rectangle((Theme.Width - 240) / 2f, 360, 240, 52);
        Ui.Draw.Panel(_applyRect, 10, Theme.Accent);
        Ui.Draw.TextCentered(Fonts.BodyBold, S.DtApply, _applyRect, Theme.Text);
    }
}
