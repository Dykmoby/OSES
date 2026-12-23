using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Settings → Заставка: ✕ chooses a screensaver (or a random one each time), △ shows it at once.</summary>
internal sealed class ScreensaverScreen : Screen
{
    private readonly ListView _list = new(
        new Rectangle(Theme.Margin, Theme.ContentTop + 44, Theme.Width - 2 * Theme.Margin, Theme.ContentBottom - Theme.ContentTop - 44),
        50) { Count = ScreensaverConfig.Ids.Length };
    private string _current = ScreensaverConfig.Load();

    public ScreensaverScreen() => _list.Selected = Array.IndexOf(ScreensaverConfig.Ids, _current);

    public override string Title => S.Screensaver;

    public override IReadOnlyList<Hint> Hints =>
        [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Triangle, S.SaverPreview, Act.Triangle), new(Glyph.Circle, S.Back, Act.Back)];

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle))
        {
            if (App.Sys.IsFake) App.Toast(S.SaverPreviewPc);
            else if (!ScreensaverConfig.RequestPreview(ScreensaverConfig.Ids[_list.Selected])) App.Toast(S.Error);
            return;
        }
        if (activated < 0) return;
        _current = ScreensaverConfig.Ids[activated];
        ScreensaverConfig.Save(_current);
        App.Invalidate();
    }

    public override void Draw()
    {
        Ui.Draw.Text(Fonts.Small, S.SaverIntro, Theme.Margin + 4, Theme.ContentTop + 12, Theme.TextDim);
        _list.BeginClip();
        for (int i = 0; i < ScreensaverConfig.Ids.Length; i++)
        {
            string id = ScreensaverConfig.Ids[i];
            Rectangle r = _list.RowRect(i);
            var row = new Rectangle(r.X, r.Y + 3, r.Width, r.Height - 6);
            bool sel = i == _list.Selected;
            Ui.Draw.Panel(row, 10, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(row, 10, 2, Theme.Accent);
            float cy = row.Y + row.Height / 2;
            Ui.Draw.Text(Fonts.Body, S.SaverName(id), row.X + 18, cy - Fonts.Body.Size / 2f - 1, Theme.Text);
            if (id == _current) Ui.Draw.CheckMark(row.X + row.Width - 28, cy, 18, Theme.Success);
        }
        _list.EndClip();
    }
}
