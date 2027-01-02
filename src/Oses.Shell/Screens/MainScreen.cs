using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// The console's body with a slot and a cartridge per game or a card per application, ←→ moves between them. L1/R1 or
/// the switch on the body chooses the section. ✕ or a tap on the middle one launches: writes <c>launch</c> and exits
/// with 0, the supervisor starts the program. The file manager is part of the shell and opens at once.
/// </summary>
internal sealed class MainScreen : Screen
{
    /// <summary>Upper edge of the body's front, which hides the lower part of the cartridges.</summary>
    private const int FrontY = 326;
    private const float SelectedY = 54, NeighbourY = 150, Spacing = 252;
    /// <summary>A game waits this long for the copy of its saves.</summary>
    private const double CopyWait = 10;
    private const double SlideTime = 0.18;

    /// <summary>The switch: its halves, the thumb moves between them.</summary>
    private const float SwitchX = 192, SwitchY = 388, SwitchWidth = 416, SwitchHeight = 40, HalfWidth = 160, GamesX = 238, AppsX = 402;
    /// <summary>A change of section: the old row goes behind the body, the new one comes up, the thumb slides.</summary>
    private const double RowOut = 0.12, RowInFrom = 0.08, SwitchTime = 0.28, ThumbTime = 0.22;
    private const float RowDrop = 280;
    private const double OpenTime = 0.16;

    private const int Games = 0, Apps = 1;
    /// <param name="Package">Null for the built-in file manager.</param>
    private sealed record Card(string Id, string Name, InstalledPackage? Package);
    private static readonly Card FilesCard = new("files", S.Files, null);

    private IReadOnlyList<InstalledPackage> _packages = [];
    private readonly IReadOnlyList<Card>[] _sections = [[], [FilesCard]];
    private readonly int[] _selections = [0, 0];
    private int _section;
    private double _switchStart = double.NegativeInfinity;
    private float _thumbFrom;
    /// <summary>How far each row was behind the body when the change began, 0–1.</summary>
    private readonly float[] _downFrom = [0, 1];
    private double _openStart = double.NegativeInfinity;
    private bool _opening;
    private readonly Dictionary<string, CartridgeIcon?> _icons = new();
    private IReadOnlyList<Card> Cards => _sections[_section];
    private int Selected { get => _selections[_section]; set => _selections[_section] = value; }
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
        Cards.Count > 0
            ? [new(Glyph.Cross, _section == Apps ? S.Open : S.Play, Act.Confirm), new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)]
            : [new(Glyph.Triangle, S.Updates, Act.Triangle), new(Glyph.Start, S.Settings, Act.Menu)];

    public override bool Animating => _launch != null || _opening;
    public override Sfx OpenSound => Sfx.None;
    public override (float Drop, float Darkness) Leaving => _launch is { } l ? (l.Drop, l.Darkness) : default;

    private bool _started;

    private void Start()
    {
        _started = true;
        Reload();
        LastExitInfo? last = RunFiles.TakeLastExit();
        ShowCard(last?.Id);
        if (last is { IsNormal: false })
        {
            InstalledPackage? package = _packages.FirstOrDefault(g => g.Id == last.Id);
            string name = package?.Name ?? last.Id ?? "?";
            bool app = package?.Game!.IsApp == true;
            string text = last.Signal is int sig && sig != 15
                ? S.GameFailedSignal(name, sig, SignalName(sig), app)
                : S.GameFailedCode(name, last.Code ?? -1, app);
            if (last.Seconds is double sec) text += " " + S.GameFailedAfter(sec, app);
            App.Push(Dialog.Failure(text, app ? S.AppFailedTitle : S.GameFailedTitle));
        }
        _ = CopySavesAsync();
        // Once per boot (cache lives in tmpfs): look for updates in the background a few seconds after start.
        if (App.Updates.CacheAge is null || App.Updates.CacheAge > TimeSpan.FromHours(6))
            _autoCheckAt = App.Now + 4;
    }

    public void Reload()
    {
        _packages = PackageCatalog.LoadGames(null, Log.Info);
        ILookup<bool, Card> cards = _packages.ToLookup(p => p.Game!.IsApp, p => new Card(p.Id, p.Name, p));
        _sections[Games] = [.. cards[false]];
        _sections[Apps] = [FilesCard, .. cards[true]];
        for (int i = 0; i < _sections.Length; i++) _selections[i] = Math.Clamp(_selections[i], 0, Math.Max(0, _sections[i].Count - 1));
        UnloadIcons();
        App.Invalidate();
    }

    /// <summary>After a program the shell starts anew: it opens where the program was started.</summary>
    private void ShowCard(string? id)
    {
        for (int section = 0; section < _sections.Length; section++)
            for (int i = 0; i < _sections[section].Count; i++)
                if (_sections[section][i] is { Package: not null } card && card.Id == id)
                {
                    _section = section;
                    _selections[section] = i;
                }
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

        if (_opening)
        {
            App.Invalidate();
            if (App.Now - _openStart < OpenTime) return;
            _opening = false;
            App.Push(new FilePlacesScreen());
            return;
        }

        if (Sliding || Switching) App.Invalidate();
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left or Act.Right when Cards.Count > 0:
                    Select(ListView.Step(Selected, a == Act.Left ? -1 : +1, Cards.Count, input.IsRepeat(a)));
                    break;
                case Act.L1: SwitchTo(Games); break;
                case Act.R1: SwitchTo(Apps); break;
                case Act.Confirm: if (Cards.Count > 0) Launch(); return;
                case Act.Triangle: App.Push(new UpdatesScreen(this)); return;
                case Act.Menu: App.Push(new SettingsScreen(this)); return;
            }
        }

        // One step per swipe, however long it is.
        if (!input.PointerDown) _swiped = false;
        else if (!_swiped && MathF.Abs(input.Swipe.X) > 60 && MathF.Abs(input.Swipe.X) > MathF.Abs(input.Swipe.Y))
        {
            _swiped = true;
            Select(Selected + (input.Swipe.X < 0 ? 1 : -1));
        }
        if (input.Tap is not { Y: > 40 and < Theme.BodyHeight } tap) return;
        float dx = tap.X - Theme.Width / 2f;
        if (tap.Y >= SwitchY - 4)
        {
            if (MathF.Abs(dx) <= SwitchWidth / 2) SwitchTo(dx < 0 ? Games : Apps);
        }
        else if (Cards.Count > 0)
        {
            if (MathF.Abs(dx) <= Cartridge.SelectedWidth / 2) Launch();
            else if (tap.Y is > NeighbourY and < FrontY) Select(Selected + MathF.Sign(dx));
        }
    }

    private bool _swiped;

    private void Select(int i)
    {
        i = Math.Clamp(i, 0, Math.Max(0, Cards.Count - 1));
        if (i == Selected) return;
        _slideFrom = Position;
        _slideStart = App.Now;
        Selected = i;
        Sounds.Play(Sfx.Slide);
        App.Invalidate();
    }

    private void SwitchTo(int section)
    {
        if (section == _section) return;
        // Pressed again on the way: everything goes on from where it is.
        (float thumb, float games, float apps) = (Thumb, Down(Games), Down(Apps));
        (_thumbFrom, _downFrom[Games], _downFrom[Apps]) = (thumb, games, apps);
        _section = section;
        _switchStart = App.Now;
        _slideStart = double.NegativeInfinity;
        Sounds.Play(Sfx.Slide);
        App.Invalidate();
    }

    private bool Switching => App.Now - _switchStart < SwitchTime + 0.05;

    private float SwitchPart(double from, double to) => (float)Math.Clamp((App.Now - _switchStart - from) / (to - from), 0, 1);

    /// <summary>0 — the thumb is on the games, 1 — on the applications.</summary>
    private float Thumb
    {
        get
        {
            float p = SwitchPart(0, ThumbTime);
            return _thumbFrom + (_section - _thumbFrom) * p * p * (3 - 2 * p);
        }
    }

    /// <summary>How far the row of a section is behind the body, 0–1.</summary>
    private float Down(int section)
    {
        float from = _downFrom[section];
        if (section != _section)
        {
            float p = SwitchPart(0, RowOut);
            return from + (1 - from) * p * p;
        }
        float rest = 1 - SwitchPart(RowInFrom, SwitchTime);
        return from * rest * rest * rest;
    }

    private bool Sliding => App.Now - _slideStart < SlideTime + 0.05; // one frame more: the resting picture

    /// <summary>Which game is in the middle: whole at rest, between two while the row slides.</summary>
    private float Position
    {
        get
        {
            double t = (App.Now - _slideStart) / SlideTime;
            if (t >= 1) return Selected;
            float rest = 1 - (float)t;
            return Selected + (_slideFrom - Selected) * rest * rest * rest;
        }
    }

    private async Task CopySavesAsync()
    {
        if (await App.Backups.CopyChangedAsync(_packages, App.Status.Current.Time) is { } error)
            App.Toast(S.SavesAutoFailed(error), 6, Sfx.Error);
    }

    private void Launch()
    {
        _switchStart = double.NegativeInfinity;
        if (Cards[Selected].Package == null)
        {
            _opening = true;
            _openStart = App.Now;
            App.Invalidate();
            return;
        }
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
            RunFiles.WriteLaunch(Cards[Selected].Id);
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
        List<InstalledPackage> packages = [.. _packages.Where(g => g.UpdateUrl != null)];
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

        for (int section = 0; section < _sections.Length; section++)
            if (Down(section) is < 1 and var down)
                DrawRow(section, down * RowDrop);

        // The front of the body.
        Raylib.DrawRectangle(40, FrontY - 4, 720, 4, Raylib.Fade(Color.Black, 0.35f));
        Raylib.DrawRectangle(0, FrontY, Theme.Width, Theme.BodyHeight - FrontY, p.BodyBottom);
        Raylib.DrawRectangle(0, FrontY, Theme.Width, 3, p.BodyHighlight);
        Icons.Speaker(66, 384, p.SpeakerSlot);
        Icons.Speaker(Theme.Width - 66, 384, p.SpeakerSlot);

        // The name changes while both rows are behind the body.
        int named = Switching && App.Now - _switchStart < RowInFrom ? 1 - _section : _section;
        IReadOnlyList<Card> cards = _sections[named];
        string title = _launch != null ? S.Launching : cards.Count == 0 ? S.NoGamesTitle : cards[_selections[named]].Name;
        var titleRect = new Rectangle(112, 332, Theme.Width - 224, 52);
        Ui.Draw.TextCentered(Ui.Draw.Width(Fonts.Name, title) <= titleRect.Width ? Fonts.Name : Fonts.Title, title, titleRect, p.OnBody);
        if (cards.Count == 0)
            Ui.Draw.Paragraph(Fonts.Body, S.NoGamesText, 120, 150, Theme.Width - 240, p.OnBody, center: true);
        DrawSwitch();
    }

    /// <param name="drop">How far the row has gone down behind the body, in pixels.</param>
    private void DrawRow(int section, float drop)
    {
        IReadOnlyList<Card> cards = _sections[section];
        int selected = _selections[section];
        float position = section == _section ? Position : selected;
        // The far ones first: the middle cartridge covers its neighbours while they move.
        foreach (int i in Enumerable.Range(0, cards.Count).Where(i => MathF.Abs(i - position) < 2).OrderByDescending(i => MathF.Abs(i - position)))
        {
            float d = i - position;
            float focus = MathF.Max(0, 1 - MathF.Abs(d));
            float y = NeighbourY + (SelectedY - NeighbourY) * focus + drop;
            CartridgeLook look = LookOf(cards[i]);
            void DrawCartridge(float bottom) => Cartridge.Draw(Theme.Width / 2f + d * Spacing, y, bottom, focus, look);

            if (section == _section && i == selected)
            {
                if (_launch != null)
                {
                    _launch.Draw(DrawCartridge, y);
                    continue;
                }
                if (_opening)
                {
                    float p = MathF.Min(1, (float)((App.Now - _openStart) / OpenTime));
                    y += (FrontY - SelectedY) * p * p;
                }
            }
            else if (_launch != null) y += (FrontY - NeighbourY) * _launch.NeighboursDown;
            if (y < FrontY) DrawCartridge(FrontY);
        }
    }

    private CartridgeLook LookOf(Card card)
    {
        if (card.Package is not { } package) return new CartridgeLook(card.Id, card.Name, IsApp: true, IsFiles: true);
        string? available = App.Updates.AvailableVersion(package);
        return new CartridgeLook(card.Id, card.Name, package.Game!.IsApp, IconOf(package), available ?? package.CurrentVersion ?? "", available != null);
    }

    private void DrawSwitch()
    {
        const float cy = SwitchY + SwitchHeight / 2;
        Ui.Draw.InsetPanel(new Rectangle(SwitchX, SwitchY, SwitchWidth, SwitchHeight), 14);
        Glyph left = GamepadLayout.Shown(Glyph.L1), right = GamepadLayout.Shown(Glyph.R1);
        Ui.Draw.ButtonGlyph(left, SwitchX + 6, cy);
        Ui.Draw.ButtonGlyph(right, SwitchX + SwitchWidth - 6 - Ui.Draw.GlyphWidth(right), cy);

        float pos = Thumb;
        var thumb = new Rectangle(MathF.Round(GamesX + (AppsX - GamesX) * pos), SwitchY + 4, HalfWidth, SwitchHeight - 8);
        bool resting = pos is 0 or 1;
        if (!resting) Labels(Theme.TextDim, Theme.TextDim);
        Ui.Draw.Panel(thumb, 10, Theme.Accent);
        if (resting)
        {
            Labels(pos == 0 ? Theme.OnAccent : Theme.TextDim, pos == 1 ? Theme.OnAccent : Theme.TextDim);
            return;
        }
        // The labels change their colour exactly along the edge of the thumb.
        Raylib.BeginScissorMode((int)thumb.X, (int)thumb.Y, (int)thumb.Width, (int)thumb.Height);
        Labels(Theme.OnAccent, Theme.OnAccent);
        Raylib.EndScissorMode();

        static void Labels(Color games, Color apps)
        {
            Ui.Draw.TextCentered(Fonts.SmallBold, S.Games, new Rectangle(GamesX, SwitchY, HalfWidth, SwitchHeight), games);
            Ui.Draw.TextCentered(Fonts.SmallBold, S.Apps, new Rectangle(AppsX, SwitchY, HalfWidth, SwitchHeight), apps);
        }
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
