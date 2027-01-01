using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// The console's body with a slot and a cartridge per game, ←→ moves between them. ✕ or a tap on the middle one
/// launches: writes <c>launch</c> and exits with 0, the supervisor starts the game.
/// </summary>
internal sealed class MainScreen : Screen
{
    /// <summary>Upper edge of the body's front, which hides the lower part of the cartridges.</summary>
    private const int FrontY = 326;
    private const float SelectedY = 54, NeighbourY = 150, Spacing = 252;
    /// <summary>A game waits this long for the copy of its saves.</summary>
    private const double CopyWait = 10;
    private const double SlideTime = 0.18;

    private IReadOnlyList<InstalledPackage> _games = [];
    private readonly Dictionary<string, CartridgeIcon?> _icons = new();
    private int _selected;
    private float _slideFrom;
    private double _slideStart = double.NegativeInfinity;
    private LaunchAnimation? _launch;
    private double _launchedAt;
    private bool _exiting;
    private int _updatesRevision = -1;
    private Task? _autoCheck;
    private double _autoCheckAt = -1;

    public override bool HasPanel => false;

    public override IReadOnlyList<Hint> Hints =>
        _games.Count > 0
            ? [new(Glyph.Cross, S.Play, Act.Confirm), new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)]
            : [new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)];

    public override bool Animating => _launch != null;
    public override Sfx OpenSound => Sfx.None;
    public override (float Drop, float Darkness) Leaving => _launch is { } l ? (l.Drop, l.Darkness) : default;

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
            App.Push(Dialog.Failure(text, S.GameFailedTitle));
        }
        _ = CopySavesAsync();
        // Once per boot (cache lives in tmpfs): look for updates in the background a few seconds after start.
        if (App.Updates.CacheAge is null || App.Updates.CacheAge > TimeSpan.FromHours(6))
            _autoCheckAt = App.Now + 4;
    }

    public void Reload()
    {
        _games = PackageCatalog.LoadGames(null, Log.Info);
        UnloadIcons();
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _games.Count - 1));
        App.Invalidate();
    }

    public override void OnResume() => App.Invalidate();

    public override void Update(InputFrame input)
    {
        if (!_started) Start();
        if (_launch != null) { UpdateLaunch(_launch); return; }

        if (App.Updates.Revision != _updatesRevision) { _updatesRevision = App.Updates.Revision; App.Invalidate(); }
        if (_autoCheckAt >= 0 && App.Now >= _autoCheckAt && App.Status.Online)
        {
            _autoCheckAt = -1;
            _autoCheck = AutoCheckAsync();
        }

        if (Sliding) App.Invalidate();
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left or Act.Right when _games.Count > 0:
                    Select(ListView.Step(_selected, a == Act.Left ? -1 : +1, _games.Count, input.IsRepeat(a)));
                    break;
                case Act.L1: Select(0); break;
                case Act.R1: Select(_games.Count - 1); break;
                case Act.Confirm: if (_games.Count > 0) Launch(); return;
                case Act.Triangle: App.Push(new UpdatesScreen(this)); return;
                case Act.Menu: App.Push(new SettingsScreen(this)); return;
            }
        }

        // One step per swipe, however long it is.
        if (!input.PointerDown) _swiped = false;
        else if (!_swiped && MathF.Abs(input.Swipe.X) > 60 && MathF.Abs(input.Swipe.X) > MathF.Abs(input.Swipe.Y))
        {
            _swiped = true;
            Select(_selected + (input.Swipe.X < 0 ? 1 : -1));
        }
        if (input.Tap is { Y: > 40 and < Theme.BodyHeight } tap && _games.Count > 0)
        {
            float dx = tap.X - Theme.Width / 2f;
            if (MathF.Abs(dx) <= Cartridge.SelectedWidth / 2) Launch();
            else if (tap.Y is > NeighbourY and < FrontY) Select(_selected + MathF.Sign(dx));
        }
    }

    private bool _swiped;

    private void Select(int i)
    {
        i = Math.Clamp(i, 0, Math.Max(0, _games.Count - 1));
        if (i == _selected) return;
        _slideFrom = Position;
        _slideStart = App.Now;
        _selected = i;
        Sounds.Play(Sfx.Slide);
        App.Invalidate();
    }

    private bool Sliding => App.Now - _slideStart < SlideTime + 0.05; // one frame more: the resting picture

    /// <summary>Which game is in the middle: whole at rest, between two while the row slides.</summary>
    private float Position
    {
        get
        {
            double t = (App.Now - _slideStart) / SlideTime;
            if (t >= 1) return _selected;
            float rest = 1 - (float)t;
            return _selected + (_slideFrom - _selected) * rest * rest * rest;
        }
    }

    private async Task CopySavesAsync()
    {
        if (await App.Backups.CopyChangedAsync(_games, App.Status.Current.Time) is { } error)
            App.Toast(S.SavesAutoFailed(error), 6, Sfx.Error);
    }

    private void Launch()
    {
        _launch = new LaunchAnimation(FrontY);
        _launchedAt = App.Now;
        Sounds.Play(Sfx.Insert);
        App.Invalidate();
    }

    private void UpdateLaunch(LaunchAnimation launch)
    {
        if (_exiting) return;
        App.Invalidate();
        // The game must not write its saves while they are being copied. Usually the copy is long done.
        launch.Advance(App.Now, mayLeave: App.Backups.Idle.IsCompleted || App.Now - _launchedAt > CopyWait);
        if (!launch.Finished) return;
        try
        {
            RunFiles.WriteLaunch(_games[_selected].Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _launch = null;
            App.Push(Dialog.Failure(S.LaunchFailed(ex.Message)));
            return;
        }
        _exiting = true;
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

    private CartridgeIcon? IconOf(InstalledPackage g)
    {
        if (_icons.TryGetValue(g.Id, out CartridgeIcon? icon)) return icon;
        icon = g.IconPath != null && File.Exists(g.IconPath) ? CartridgeIcon.Load(g.IconPath) : null;
        _icons[g.Id] = icon;
        return icon;
    }

    public override void Draw()
    {
        Palette p = Theme.Palette;
        // The slot.
        Ui.Draw.Panel(new Rectangle(38, 292, 724, 60), 14, p.BodyShadow);
        Ui.Draw.Panel(new Rectangle(40, 296, 720, 60), 12, p.Ink);

        float position = Position;
        // The far ones first: the middle cartridge covers its neighbours while they move.
        foreach (int i in Enumerable.Range(0, _games.Count).Where(i => MathF.Abs(i - position) < 2).OrderByDescending(i => MathF.Abs(i - position)))
        {
            InstalledPackage g = _games[i];
            float d = i - position;
            float focus = MathF.Max(0, 1 - MathF.Abs(d));
            float y = NeighbourY + (SelectedY - NeighbourY) * focus;
            string? available = App.Updates.AvailableVersion(g);
            void DrawCartridge(float bottom) =>
                Cartridge.Draw(Theme.Width / 2f + d * Spacing, y, bottom, focus, g.Id, g.Name, IconOf(g), available ?? g.CurrentVersion ?? "", available != null);

            if (_launch != null && i == _selected)
            {
                _launch.Draw(DrawCartridge, y);
                continue;
            }
            if (_launch != null) y += (FrontY - NeighbourY) * _launch.NeighboursDown;
            if (y < FrontY) DrawCartridge(FrontY);
        }

        // The front of the body.
        Raylib.DrawRectangle(40, FrontY - 4, 720, 4, Raylib.Fade(Color.Black, 0.35f));
        Raylib.DrawRectangle(0, FrontY, Theme.Width, Theme.BodyHeight - FrontY, p.BodyBottom);
        Raylib.DrawRectangle(0, FrontY, Theme.Width, 3, p.BodyHighlight);
        Icons.Speaker(66, 384, p.SpeakerSlot);
        Icons.Speaker(Theme.Width - 66, 384, p.SpeakerSlot);

        string title = _launch != null ? S.Launching : _games.Count == 0 ? S.NoGamesTitle : _games[_selected].Name;
        var titleRect = new Rectangle(112, 352, Theme.Width - 224, 60);
        Ui.Draw.TextCentered(Ui.Draw.Width(Fonts.Name, title) <= titleRect.Width ? Fonts.Name : Fonts.Title, title, titleRect, p.OnBody);
        if (_games.Count == 0)
            Ui.Draw.Paragraph(Fonts.Body, S.NoGamesText, 120, 150, Theme.Width - 240, p.OnBody, center: true);
    }

    private static string? SignalName(int sig) => sig switch
    {
        1 => "SIGHUP", 2 => "SIGINT", 4 => "SIGILL", 6 => "SIGABRT", 7 => "SIGBUS", 8 => "SIGFPE", 9 => "SIGKILL",
        11 => "SIGSEGV", 13 => "SIGPIPE", 15 => "SIGTERM", _ => null,
    };

    public override void OnClose()
    {
        UnloadIcons();
    }

    private void UnloadIcons()
    {
        foreach (CartridgeIcon? icon in _icons.Values) icon?.Unload();
        _icons.Clear();
    }
}
