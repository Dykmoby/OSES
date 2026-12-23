using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Game grid. ✕/tap launches: writes <c>launch</c> and exits with 0, the supervisor starts the game.</summary>
internal sealed class MainScreen : Screen
{
    private const int Columns = 3;
    private const float TileW = 236, TileH = 172, Gap = 18;
    private const float IconSize = 96;

    private IReadOnlyList<InstalledPackage> _games = [];
    private readonly Dictionary<string, Texture2D?> _icons = new();
    private int _selected;
    private float _scroll;
    private bool _launching;
    private int _updatesRevision = -1;
    private readonly Rectangle _area = new(0, Theme.ContentTop + 6, Theme.Width, Theme.ContentBottom - Theme.ContentTop - 6);
    private Task? _autoCheck;
    private double _autoCheckAt = -1;

    public override string Title => S.GamesTitle;

    public override IReadOnlyList<Hint> Hints =>
        _games.Count > 0
            ? [new(Glyph.Cross, S.Play, Act.Confirm), new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)]
            : [new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)];

    public override bool Animating => _launching;

    private bool _started;

    private void Start()
    {
        _started = true;
        Reload();
        if (RunFiles.TakeLastExit() is { } last && !last.IsNormal)
        {
            string name = _games.FirstOrDefault(g => g.Id == last.Id)?.Name ?? last.Id ?? "?";
            string text = last.Signal is int sig && sig != 15
                ? S.GameFailedSignal(name, sig, SignalName(sig))
                : S.GameFailedCode(name, last.Code ?? -1);
            if (last.Seconds is double sec) text += " " + S.GameFailedAfter(sec);
            App.Push(Dialog.Message(S.GameFailedTitle, text));
        }
        // Once per boot (cache lives in tmpfs): look for updates in the background a few seconds after start.
        if (App.Updates.CacheAge is null || App.Updates.CacheAge > TimeSpan.FromHours(6))
            _autoCheckAt = App.Now + 4;
    }

    public void Reload()
    {
        _games = PackageCatalog.LoadGames(null, Log.Info);
        foreach (Texture2D? t in _icons.Values)
            if (t is { } tex) Raylib.UnloadTexture(tex);
        _icons.Clear();
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _games.Count - 1));
        App.Invalidate();
    }

    public override void OnResume() => App.Invalidate();

    public override void Update(InputFrame input)
    {
        if (!_started) Start();
        if (_launching) return;

        if (App.Updates.Revision != _updatesRevision) { _updatesRevision = App.Updates.Revision; App.Invalidate(); }
        if (_autoCheckAt >= 0 && App.Now >= _autoCheckAt && App.Status.Online)
        {
            _autoCheckAt = -1;
            _autoCheck = AutoCheckAsync();
        }

        int before = _selected;
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left: if (_selected % Columns > 0) _selected--; break;
                case Act.Right: if (_selected % Columns < Columns - 1 && _selected + 1 < _games.Count) _selected++; break;
                case Act.Up or Act.Down when _games.Count > 0:
                    int rows = (_games.Count + Columns - 1) / Columns;
                    int row = ListView.Step(_selected / Columns, a == Act.Up ? -1 : +1, rows, input.IsRepeat(a));
                    // The last row may be shorter: take its last tile then.
                    if (row != _selected / Columns) _selected = Math.Min(row * Columns + _selected % Columns, _games.Count - 1);
                    break;
                case Act.Confirm: if (_games.Count > 0) Launch(_games[_selected]); return;
                case Act.Triangle: App.Push(new UpdatesScreen(this)); return;
                case Act.Menu: App.Push(new SettingsScreen(this)); return;
            }
        }
        if (_selected != before) EnsureVisible();

        if (input.DragY != 0)
        {
            _scroll = Math.Clamp(_scroll - input.DragY, 0, MaxScroll);
            App.Invalidate();
        }
        if (input.Tap is { } tap && Raylib.CheckCollisionPointRec(tap, _area))
        {
            for (int i = 0; i < _games.Count; i++)
            {
                if (Raylib.CheckCollisionPointRec(tap, TileRect(i)))
                {
                    _selected = i;
                    Launch(_games[i]);
                    return;
                }
            }
        }
    }

    private float RowStride => TileH + Gap;
    private float MaxScroll => MathF.Max(0, ((_games.Count + Columns - 1) / Columns) * RowStride - Gap - _area.Height + 12);

    private Rectangle TileRect(int i)
    {
        float gridW = Columns * TileW + (Columns - 1) * Gap;
        float x0 = (Theme.Width - gridW) / 2;
        return new Rectangle(x0 + i % Columns * (TileW + Gap), _area.Y + 6 + i / Columns * RowStride - _scroll, TileW, TileH);
    }

    private void EnsureVisible()
    {
        float top = _selected / Columns * RowStride;
        if (top < _scroll) _scroll = top;
        else if (top + TileH + 12 > _scroll + _area.Height) _scroll = top + TileH + 12 - _area.Height;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    private void Launch(InstalledPackage game)
    {
        try
        {
            RunFiles.WriteLaunch(game.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Push(Dialog.Message(S.Error, S.LaunchFailed(ex.Message)));
            return;
        }
        _launching = true;
        App.Exit(App.ExitNormal);
    }

    private async Task AutoCheckAsync()
    {
        List<InstalledPackage> packages = [.. _games.Where(g => g.UpdateUrl != null)];
        if (PackageCatalog.LoadSystem() is { UpdateUrl: not null } sys) packages.Insert(0, sys);
        foreach (InstalledPackage p in packages)
        {
            try
            {
                UpdateCheck c = await App.Updates.Backend.CheckAsync(p, CancellationToken.None).ConfigureAwait(true);
                App.Updates.Set(c);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Warn($"auto update check {p.Id}: {ex.Message}");
            }
        }
        App.Updates.SaveCache();
    }

    private Texture2D? Icon(InstalledPackage g)
    {
        if (_icons.TryGetValue(g.Id, out Texture2D? t)) return t;
        Texture2D? tex = null;
        if (g.IconPath != null && File.Exists(g.IconPath))
        {
            Texture2D loaded = Raylib.LoadTexture(g.IconPath);
            if (loaded.Id != 0)
            {
                Raylib.SetTextureFilter(loaded, TextureFilter.Bilinear);
                tex = loaded;
            }
        }
        _icons[g.Id] = tex;
        return tex;
    }

    public override void Draw()
    {
        if (_games.Count == 0)
        {
            var box = new Rectangle(120, 150, Theme.Width - 240, 160);
            Ui.Draw.TextCentered(Fonts.Title, S.NoGamesTitle, new Rectangle(box.X, box.Y, box.Width, 40), Theme.Text);
            Ui.Draw.Paragraph(Fonts.Body, S.NoGamesText, box.X, box.Y + 56, box.Width, Theme.TextDim, center: true);
            return;
        }

        Raylib.BeginScissorMode((int)_area.X, (int)_area.Y, (int)_area.Width, (int)_area.Height);
        for (int i = 0; i < _games.Count; i++)
        {
            Rectangle r = TileRect(i);
            if (r.Y + r.Height < _area.Y || r.Y > _area.Y + _area.Height) continue;
            DrawTile(_games[i], r, i == _selected);
        }
        Raylib.EndScissorMode();
        Ui.Draw.ScrollBar(new Rectangle(Theme.Width - 10, _area.Y, 4, _area.Height),
            ((_games.Count + Columns - 1) / Columns) * RowStride + 12, _scroll);

        if (_launching)
        {
            Raylib.DrawRectangle(0, 0, Theme.Width, Theme.Height, Theme.Dim);
            string name = _games[_selected].Name;
            var r = new Rectangle(200, 190, 400, 90);
            Ui.Draw.Panel(r, 16, Theme.Panel);
            Ui.Draw.TextCentered(Fonts.Title, S.Launching, new Rectangle(r.X, r.Y + 10, r.Width, 40), Theme.Text);
            Ui.Draw.TextCentered(Fonts.Body, name, new Rectangle(r.X + 20, r.Y + 48, r.Width - 40, 30), Theme.TextDim);
        }
    }

    private void DrawTile(InstalledPackage g, Rectangle r, bool selected)
    {
        Ui.Draw.Panel(r, 14, selected ? Theme.PanelHover : Theme.Panel);
        if (selected) Ui.Draw.PanelOutline(r, 14, 3, Theme.Accent);

        var iconRect = new Rectangle(r.X + (r.Width - IconSize) / 2, r.Y + 14, IconSize, IconSize);
        if (Icon(g) is { } tex)
        {
            Raylib.DrawTexturePro(tex, new Rectangle(0, 0, tex.Width, tex.Height), iconRect, default, 0, Color.White);
        }
        else
        {
            Ui.Draw.Panel(iconRect, 18, Theme.TileColor(g.Id));
            string letter = g.Name.Length > 0 ? char.ToUpperInvariant(g.Name[0]).ToString() : "?";
            Ui.Draw.TextCentered(Fonts.Big, letter, iconRect, Theme.Text);
        }

        Ui.Draw.TextCentered(Fonts.BodyBold, g.Name, new Rectangle(r.X + 12, r.Y + 118, r.Width - 24, 26), Theme.Text);
        string? available = App.Updates.AvailableVersion(g);
        Ui.Draw.TextCentered(Fonts.Small, available != null ? $"{g.CurrentVersion} → {available}" : g.CurrentVersion ?? "",
            new Rectangle(r.X + 12, r.Y + 143, r.Width - 24, 22), available != null ? Theme.Warning : Theme.TextDim);

        if (available != null)
        {
            // Badge: amber dot with an up arrow in the top-right corner of the tile.
            float cx = r.X + r.Width - 16, cy = r.Y + 16;
            Raylib.DrawCircleV(new(cx, cy), 13, Theme.Warning);
            Ui.Draw.TextCentered(Fonts.BodyBold, "↑", new Rectangle(cx - 13, cy - 13, 26, 26), Theme.Background);
        }
    }

    private static string? SignalName(int sig) => sig switch
    {
        1 => "SIGHUP", 2 => "SIGINT", 4 => "SIGILL", 6 => "SIGABRT", 7 => "SIGBUS", 8 => "SIGFPE", 9 => "SIGKILL",
        11 => "SIGSEGV", 13 => "SIGPIPE", 15 => "SIGTERM", _ => null,
    };

    public override void OnClose()
    {
        foreach (Texture2D? t in _icons.Values)
            if (t is { } tex) Raylib.UnloadTexture(tex);
        _icons.Clear();
    }
}
