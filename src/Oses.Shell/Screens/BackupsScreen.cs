using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Settings → Сохранения, when there are several games: which one.</summary>
internal sealed class BackupGamesScreen : Screen
{
    private readonly IReadOnlyList<InstalledPackage> _games;
    private readonly ListView _list;

    private BackupGamesScreen(IReadOnlyList<InstalledPackage> games)
    {
        _games = games;
        _list = new ListView(Theme.ListArea(), Theme.RowHeight) { Count = games.Count };
    }

    /// <summary>The list of games, or the copies at once when there is only one game.</summary>
    public static Screen Open()
    {
        IReadOnlyList<InstalledPackage> games = [.. PackageCatalog.LoadGames().Where(g => g.Game!.HasBackups)];
        return games.Count switch
        {
            0 => Dialog.Message(S.Saves, S.NoGamesTitle + "."),
            1 => new BackupsScreen(games[0]),
            _ => new BackupGamesScreen(games),
        };
    }

    public override string Title => S.Saves;

    public override IReadOnlyList<Hint> Hints => [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back)];

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) Close();
        else if (activated >= 0) App.Push(new BackupsScreen(_games[activated]));
    }

    public override void Draw()
    {
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, right = r.X + r.Width - 16;
            Icons.Draw(Icon.Chevron, right - 9, cy, ink.Faint);
            Ui.Draw.TextMid(Fonts.BodyBold, _games[i].Name, r.X + 16, cy, ink.Text, right - 40 - r.X - 16);
        }
        _list.EndClip();
    }
}

/// <summary>Copies of one game's saves: ✕ puts the chosen one back, △ makes a copy now.</summary>
internal sealed class BackupsScreen : Screen
{
    private const float HeaderH = 34;
    private readonly InstalledPackage _game;
    private readonly SaveBackups _backups;
    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight);
    private IReadOnlyList<SaveBackup> _copies = [];
    private string? _current;

    public BackupsScreen(InstalledPackage game)
    {
        _game = game;
        _backups = new SaveBackups(game.Game!);
    }

    public override string Title => S.Saves;

    public override IReadOnlyList<Hint> Hints => _copies.Count > 0
        ? [new(Glyph.Cross, S.SavesRestore, Act.Confirm), new(Glyph.Triangle, S.SavesCopyNow, Act.Triangle), new(Glyph.Circle, S.Back, Act.Back)]
        : [new(Glyph.Triangle, S.SavesCopyNow, Act.Triangle), new(Glyph.Circle, S.Back, Act.Back)];

    public override void OnOpen() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            (_copies, _current) = await App.Backups.Run(() => (_backups.List(), _backups.CurrentFingerprint()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Push(Dialog.Failure(ex.Message));
        }
        _list.Count = _copies.Count;
        _list.EnsureVisible();
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle)) { _ = CopyAsync(); return; }
        if (activated < 0) return;

        SaveBackup copy = _copies[activated];
        if (copy.Fingerprint == _current) App.Toast(S.SavesAlreadyCurrent, sound: Sfx.Confirm);
        else App.Push(Dialog.Confirm(S.SavesRestoreTitle(Date(copy)), S.SavesRestoreText, S.SavesRestore, () => _ = RestoreAsync(copy), danger: true));
    }

    private async Task CopyAsync()
    {
        DateTimeOffset now = App.Status.Current.Time;
        await RunAsync(S.SavesCopying, () =>
            _backups.Create(now) != null ? S.SavesCopied : _backups.CurrentFingerprint() == null ? S.SavesNothing : S.SavesNothingNew);
    }

    private async Task RestoreAsync(SaveBackup copy)
    {
        DateTimeOffset now = App.Status.Current.Time;
        await RunAsync(S.SavesRestoring, () => { _backups.Restore(copy, now); return S.SavesRestored(Date(copy)); });
    }

    private async Task RunAsync(string busyText, Func<string> operation)
    {
        var busy = new BusyOverlay(busyText);
        App.Push(busy);
        string? done = null, error = null;
        try { done = await App.Backups.Run(operation); }
        catch (SaveBackupException ex)
        {
            Log.Warn($"saves of {_game.Id}: {ex.Message} {ex.InnerException?.Message}");
            error = ex.Message;
        }
        App.Pop(busy);
        await LoadAsync();
        if (done != null) App.Toast(done);
        else App.Push(Dialog.Failure(S.SavesFailed(error!)));
    }

    private string Date(SaveBackup copy) => FormatDate(copy.Time, App.Status.Current.Time);

    /// <summary>In the time zone of <paramref name="now"/>; the year only when it is another one.</summary>
    internal static string FormatDate(DateTimeOffset time, DateTimeOffset now)
    {
        DateTimeOffset t = time.ToOffset(now.Offset);
        return $"{t.Day} {S.MonthsShort[t.Month - 1]}{(t.Year != now.Year ? $" {t.Year}" : "")}, {t:HH:mm}";
    }

    public override void Draw()
    {
        Rectangle area = Theme.Content;
        Ui.Draw.TextMid(Fonts.Small, S.SavesIntro(_game.Name), area.X + 16, area.Y + 13, Theme.TextDim, area.Width - 32);
        if (_copies.Count == 0)
        {
            Ui.Draw.Paragraph(Fonts.Body, S.SavesNone, area.X + 60, 200, area.Width - 120, Theme.TextDim, center: true);
            return;
        }

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            SaveBackup copy = _copies[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, right = r.X + r.Width - 16;
            Ui.Draw.TextMid(Fonts.BodyBold, Date(copy), r.X + 16, cy, ink.Text);
            Ui.Draw.TextMidRight(Fonts.Body, S.Size(copy.Size), right, cy, ink.Value);
            if (copy.Fingerprint != _current) continue;
            right -= 130;
            Icons.Draw(Icon.Check, right - 12, cy, ink.Icon);
            Ui.Draw.TextMidRight(Fonts.Body, S.SavesCurrent, right - 32, cy, ink.Value);
        }
        _list.EndClip();
    }
}
