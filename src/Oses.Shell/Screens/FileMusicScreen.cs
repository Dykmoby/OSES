using System.Numerics;
using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Plays the music of a folder, one file after another. It plays as long as this screen is open.</summary>
internal sealed class FileMusicScreen : Screen
{
    private const float Radius = 36, ButtonsY = 316;
    private static readonly Rectangle Bar = new(52, 226, 696, 10), VolumeBar = new(270, 387, 260, 10);
    private static readonly Vector2 PreviousAt = new(280, ButtonsY), PlayAt = new(400, ButtonsY), NextAt = new(520, ButtonsY);

    private readonly FileFolderScreen _folder;
    private readonly IReadOnlyList<FileItem> _songs;
    private readonly IReadOnlyList<string> _path;
    private MusicPlayer _player = null!;
    private VolumeControl _volume = null!;
    private int _index, _shown = -1;
    private bool _failed;
    /// <summary>This file came after the one before it, nobody chose it.</summary>
    private bool _cameByItself;

    public FileMusicScreen(FileFolderScreen folder, IReadOnlyList<FileItem> songs, int index, IReadOnlyList<string> path) =>
        (_folder, _songs, _index, _path) = (folder, songs, index, path);

    public override string Title => S.Music;
    public override bool HoldsScreensaver => !_failed && !_player.Paused;
    public override bool DrawsRest => HoldsScreensaver;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var back = new Hint(Glyph.Circle, S.Back, Act.Back);
            var actions = new Hint(Glyph.Triangle, S.FilesActions, Act.Triangle);
            return _failed ? [back, actions]
                : [new(Glyph.Cross, _player.Paused ? S.MusicPlay : S.MusicPause, Act.Confirm), back, actions, new(Glyph.DPad, S.MusicSeek, Act.Right)];
        }
    }

    public override void OnOpen()
    {
        _player = new MusicPlayer(OnEnded, OnFailed, () => App.Invalidate());
        _volume = new VolumeControl(App);
        _ = _volume.LoadAsync();
        Start(_index);
    }

    public override void OnClose()
    {
        _player.Dispose();
        _volume.Save();
    }

    private void Start(int index, bool byItself = false)
    {
        _index = index;
        _cameByItself = byItself;
        _failed = false;
        _folder.SelectItem(_songs[index]);
        _player.Play(_songs[index].Path);
        App.Invalidate();
    }

    private void OnEnded()
    {
        if (_folder.ClosedAsPulledOut(_songs[_index], this)) return;
        if (_index + 1 < _songs.Count) Start(_index + 1, byItself: true);
        else Stop();
    }

    private void OnFailed()
    {
        if (_folder.ClosedAsPulledOut(_songs[_index], this)) return;
        if (_cameByItself && _index + 1 < _songs.Count) Start(_index + 1, byItself: true);
        else _failed = true;
        App.Invalidate();
    }

    /// <summary>The last file is over: ready to play it again.</summary>
    private void Stop()
    {
        _player.SetPaused(true);
        _player.Seek(0, settle: false);
        App.Invalidate();
    }

    private void Toggle()
    {
        if (_failed) return;
        _player.SetPaused(!_player.Paused);
        App.Invalidate();
    }

    private void Next()
    {
        if (_index + 1 < _songs.Count) Start(_index + 1);
    }

    private void Previous()
    {
        // As everywhere: first to the beginning of this one.
        if (_index == 0 || (!_failed && _player.Position > 3)) Start(_index);
        else Start(_index - 1);
    }

    private void Step(int direction, bool held)
    {
        double step = _player.Duration > 1200 ? 15 : 5;
        _player.Seek(_player.Position + direction * step, held);
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle)) { _folder.OpenMenu(_songs[_index], this); return; }
        if (input.Has(Act.Confirm)) Toggle();
        if (input.Has(Act.L1)) Previous();
        if (input.Has(Act.R1)) Next();
        foreach (Act a in input.Actions)
            switch (a)
            {
                case Act.Left: Step(-1, input.IsRepeat(a)); break;
                case Act.Right: Step(1, input.IsRepeat(a)); break;
                case Act.Up: _ = _volume.SetAsync(_volume.Percent + 5); break;
                case Act.Down: _ = _volume.SetAsync(_volume.Percent - 5); break;
            }

        if (input.Tap is { } tap)
        {
            if (Vector2.Distance(tap, PlayAt) < Radius + 10) Toggle();
            else if (Vector2.Distance(tap, PreviousAt) < Radius + 10) Previous();
            else if (Vector2.Distance(tap, NextAt) < Radius + 10) Next();
        }
        if (input.PointerDown || input.Tap != null)
        {
            float x = input.PointerStart.X + input.Swipe.X;
            if (Grabbed(Bar, input.PointerStart) && _player.Duration > 0)
            {
                _player.Seek(_player.Duration * Part(Bar, x), settle: input.Tap == null);
                App.Invalidate();
            }
            else if (_volume.Exists && Grabbed(VolumeBar, input.PointerStart) && (int)MathF.Round(Part(VolumeBar, x) * 20) * 5 is var percent && percent != _volume.Percent)
                _ = _volume.SetAsync(percent);
        }

        if ((int)_player.Position != _shown) App.Invalidate();
    }

    private static bool Grabbed(Rectangle bar, Vector2 at) =>
        Raylib.CheckCollisionPointRec(at, new Rectangle(bar.X - 14, bar.Y - 18, bar.Width + 28, bar.Height + 36));

    private static float Part(Rectangle bar, float x) => Math.Clamp((x - bar.X) / bar.Width, 0, 1);

    // ── Drawing ──

    public override void Draw()
    {
        double at = _player.Position, all = _player.Duration;
        _shown = (int)at;
        FileUi.Header(_path, S.ViewNumber(_index + 1, _songs.Count));

        List<string> name = FileUi.WrapName(Fonts.Title, Path.GetFileNameWithoutExtension(_songs[_index].Name), 680);
        if (name.Count > 2) name = [name[0], FileUi.FitName(Fonts.Title, string.Join(" ", name.Skip(1)), 680)];
        for (int i = 0; i < name.Count; i++)
            Ui.Draw.TextCentered(Fonts.Title, name[i], new Rectangle(52, (name.Count == 1 ? 138 : 116) + i * 44, 696, 44), Theme.Text);

        if (_failed) Ui.Draw.Paragraph(Fonts.Small, S.MusicFailed, 120, 214, 560, Theme.Danger, center: true);
        else
        {
            float part = all > 0 ? (float)(at / all) : 0;
            Ui.Draw.ProgressBar(Bar, part, Theme.Accent, Theme.Raised);
            Raylib.DrawCircleSector(new(Bar.X + Bar.Width * part, Bar.Y + Bar.Height / 2), 10, 0, 360, 32, Theme.Accent);
            Ui.Draw.TextMid(Fonts.Small, S.Duration(at), Bar.X, 258, Theme.Text);
            Ui.Draw.TextMidRight(Fonts.Small, !_player.Loaded ? S.Loading : all > 0 ? S.Duration(all) : "", Bar.X + Bar.Width, 258, Theme.TextDim);
        }

        Button(PreviousAt, Icon.Previous, true);
        Button(PlayAt, _player.Paused || _failed ? Icon.Play : Icon.Pause, !_failed, main: true);
        Button(NextAt, Icon.Next, _index + 1 < _songs.Count);
        Glyph l1 = GamepadLayout.Shown(Glyph.L1), r1 = GamepadLayout.Shown(Glyph.R1);
        Ui.Draw.ButtonGlyph(l1, PreviousAt.X - Radius - 16 - Ui.Draw.GlyphWidth(l1), ButtonsY);
        Ui.Draw.ButtonGlyph(r1, NextAt.X + Radius + 16, ButtonsY);

        if (!_volume.Exists) return;
        float cy = VolumeBar.Y + VolumeBar.Height / 2;
        Icons.Draw(Icon.Volume, VolumeBar.X - 32, cy, Theme.TextDim);
        Ui.Draw.ProgressBar(VolumeBar, _volume.Percent / 100f, Theme.TextDim, Theme.Raised);
        Ui.Draw.TextMid(Fonts.Small, $"{_volume.Percent}%", VolumeBar.X + VolumeBar.Width + 18, cy, Theme.TextDim);
    }

    private static void Button(Vector2 at, Icon icon, bool enabled, bool main = false)
    {
        Raylib.DrawCircleSector(at, Radius, 0, 360, 48, main && enabled ? Theme.Accent : Theme.Raised);
        Icons.Draw(icon, at.X, at.Y, !enabled ? Theme.TextFaint : main ? Theme.OnAccent : Theme.Text);
    }

    public override void DrawRest(int place)
    {
        const float width = 420, height = 104;
        var random = new Random(place);
        float x = random.Next(20, (int)(Theme.Width - width - 20)), y = random.Next(20, (int)(Theme.Height - height - 20));
        Color text = Raylib.Fade(Theme.TextDim, 0.7f), faint = Raylib.Fade(Theme.TextDim, 0.45f);
        Ui.Draw.Text(Fonts.Clock, App.Status.Current.Time.ToString("HH:mm"), x, y, faint);
        Ui.Draw.Text(Fonts.Body, FileUi.FitName(Fonts.Body, Path.GetFileNameWithoutExtension(_songs[_index].Name), width), x, y + 40, text);
        double all = _player.Duration;
        Ui.Draw.Text(Fonts.Small, S.Duration(_player.Position) + (all > 0 ? " / " + S.Duration(all) : ""), x, y + 76, faint);
    }
}
