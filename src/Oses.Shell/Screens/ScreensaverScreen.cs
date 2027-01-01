using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Settings → Заставка: ✕ chooses a screensaver (or a random one each time), △ shows it at once.</summary>
internal sealed class ScreensaverScreen : Screen
{
    private const float HeaderH = 34;
    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight) { Count = ScreensaverConfig.Ids.Length };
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
            if (App.Sys.IsFake) App.Toast(S.SaverPreviewPc, sound: Sfx.Error);
            else if (!ScreensaverConfig.RequestPreview(ScreensaverConfig.Ids[_list.Selected])) App.Toast(S.Error, sound: Sfx.Error);
            return;
        }
        if (activated < 0) return;
        _current = ScreensaverConfig.Ids[activated];
        ScreensaverConfig.Save(_current);
        Sounds.Play(Sfx.Confirm);
        App.Invalidate();
    }

    public override void Draw()
    {
        Ui.Draw.TextMid(Fonts.Small, S.SaverIntro, Theme.Content.X + 16, Theme.Content.Y + 13, Theme.TextDim, Theme.Content.Width - 32);
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            string id = ScreensaverConfig.Ids[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2;
            Ui.Draw.TextMid(Fonts.BodyBold, S.SaverName(id), r.X + 16, cy, ink.Text);
            if (id == _current) Icons.Draw(Icon.Check, r.X + r.Width - 28, cy, ink.Icon);
        }
        _list.EndClip();
    }
}
