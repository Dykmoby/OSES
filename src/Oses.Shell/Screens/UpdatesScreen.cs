using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// The system and every game: installed version and update state. Opening the screen checks everything that has an
/// update address; △ checks again; ✕ on a row with an update installs it.
/// </summary>
internal sealed class UpdatesScreen : Screen
{
    private sealed class Row
    {
        public required InstalledPackage Package;
        public bool Checking;
    }

    private readonly MainScreen _main;
    private readonly ListView _list = new(new Rectangle(Theme.Margin, Theme.ContentTop + 8, Theme.Width - 2 * Theme.Margin,
        Theme.ContentBottom - Theme.ContentTop - 8), 72);
    private readonly List<Row> _rows = [];
    private CancellationTokenSource? _checkCts;

    public UpdatesScreen(MainScreen main) => _main = main;

    public override string Title => S.UpdTitle;
    public override bool Animating => _rows.Any(r => r.Checking);

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var h = new List<Hint>();
            if (SelectedAvailable() != null) h.Add(new(Glyph.Cross, S.UpdInstall, Act.Confirm));
            h.Add(new(Glyph.Triangle, S.UpdCheck, Act.Triangle));
            h.Add(new(Glyph.Circle, S.Back, Act.Back));
            return h;
        }
    }

    public override void OnOpen()
    {
        LoadRows();
        _ = CheckAllAsync();
    }

    private void LoadRows()
    {
        _rows.Clear();
        if (PackageCatalog.LoadSystem() is { } sys) _rows.Add(new Row { Package = sys });
        foreach (InstalledPackage g in PackageCatalog.LoadGames()) _rows.Add(new Row { Package = g });
        _list.Count = _rows.Count;
        _list.EnsureVisible();
        App.Invalidate();
    }

    private async Task CheckAllAsync()
    {
        _checkCts?.Cancel();
        var cts = _checkCts = new CancellationTokenSource();
        List<Row> targets = _rows.Where(r => r.Package.UpdateUrl != null).ToList();
        foreach (Row r in targets) r.Checking = true;
        App.Invalidate();
        // One at a time: little memory, and the Pi's Wi-Fi gains nothing from parallel requests.
        foreach (Row r in targets)
        {
            if (cts.IsCancellationRequested) break;
            try
            {
                UpdateCheck c = await App.Updates.Backend.CheckAsync(r.Package, cts.Token);
                App.Updates.Set(c);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.Updates.Set(new UpdateCheck(r.Package, null, false, ex is OperationCanceledException ? S.CmdTimeout : ex.Message));
            }
            r.Checking = false;
            App.Invalidate();
        }
        foreach (Row r in targets) r.Checking = false;
        if (!cts.IsCancellationRequested) App.Updates.SaveCache();
        App.Invalidate();
    }

    private UpdateCheck? SelectedAvailable()
    {
        if (_rows.Count == 0) return null;
        Row row = _rows[Math.Clamp(_list.Selected, 0, _rows.Count - 1)];
        UpdateCheck? c = App.Updates.Get(row.Package.Id);
        return c is { IsNewer: true, Error: null, Manifest: not null } && !row.Checking ? c : null;
    }

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle)) { _ = CheckAllAsync(); return; }
        if (activated >= 0 && SelectedAvailable() is { } check)
        {
            string name = check.Package.IsSystem ? S.UpdSystemName : check.Package.Name;
            string text = string.Join("\n", new[] { check.Manifest!.Notes, check.Package.IsSystem ? S.UpdSystemRestartNote : null }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            App.Push(Dialog.Confirm(S.UpdInstallTitle(name, check.Manifest.Version, check.Package.IsSystem), text, S.UpdInstall,
                () => App.Push(new UpdateProgressScreen(check, name, OnInstalled))));
        }
    }

    private void OnInstalled(UpdateCheck check)
    {
        App.Updates.Forget(check.Package.Id);
        LoadRows();
        // Just installed: show it as up to date instead of "not checked".
        if (_rows.FirstOrDefault(r => r.Package.Id == check.Package.Id) is { } row)
            App.Updates.Set(new UpdateCheck(row.Package, check.Manifest, false, null));
        App.Updates.SaveCache();
        _main.Reload();
    }

    public override void OnClose() => _checkCts?.Cancel();

    public override void Draw()
    {
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Row row = _rows[i];
            InstalledPackage p = row.Package;
            Rectangle r = _list.RowRect(i);
            var box = new Rectangle(r.X, r.Y + 4, r.Width - 12, r.Height - 8);
            bool sel = i == _list.Selected;
            Ui.Draw.Panel(box, 10, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(box, 10, 2, Theme.Accent);

            string name = p.IsSystem ? S.UpdSystemName : p.Name;
            string version = $"{S.Version} {p.CurrentVersion ?? S.Unknown}" + (p.Pending ? $" · {S.UpdPending}" : "");
            Ui.Draw.TextFit(Fonts.BodyBold, name, box.X + 18, box.Y + 9, 360, Theme.Text);
            Ui.Draw.TextFit(Fonts.Small, version, box.X + 18, box.Y + 36, 400, p.Pending ? Theme.Warning : Theme.TextDim);

            (string status, Color color) = StatusOf(row);
            float right = box.X + box.Width - 18;
            float cy = box.Y + box.Height / 2;
            if (row.Checking)
            {
                Ui.Draw.Spinner(right - 12, cy, 12, App.Now, Theme.Accent);
                right -= 34;
            }
            Ui.Draw.TextRight(Fonts.Body, Ui.Draw.Ellipsize(Fonts.Body, status, 330), right, cy - Fonts.Body.Size / 2f - 1, color);
        }
        _list.EndClip();
    }

    private (string, Color) StatusOf(Row row)
    {
        InstalledPackage p = row.Package;
        if (p.UpdateUrl == null) return (S.UpdUnavailable, Theme.TextFaint);
        if (row.Checking) return (S.UpdChecking, Theme.TextDim);
        UpdateCheck? c = App.Updates.Get(p.Id);
        if (c == null) return (S.UpdNotChecked, Theme.TextDim);
        if (c.Error != null) return (c.Error, Theme.Danger);
        if (c.IsNewer && c.Manifest != null) return (S.UpdAvailable(c.Manifest.Version), Theme.Warning);
        return (S.UpdUpToDate, Theme.Success);
    }
}

/// <summary>Download and install with a progress bar. ○ cancels until the version switch starts.</summary>
internal sealed class UpdateProgressScreen : Screen
{
    private readonly UpdateCheck _check;
    private readonly string _name;
    private readonly Action<UpdateCheck> _onInstalled;
    private readonly CancellationTokenSource _cts = new();
    private UpdateProgress _progress = new(UpdateStage.Downloading, 0, 0);
    private bool _finished;
    private bool _systemDone;

    public UpdateProgressScreen(UpdateCheck check, string name, Action<UpdateCheck> onInstalled)
    {
        _check = check;
        _name = name;
        _onInstalled = onInstalled;
    }

    public override bool IsOverlay => true;
    public override bool Animating => !_finished;

    private bool CanCancel => !_finished && _progress.Stage is UpdateStage.Downloading or UpdateStage.Verifying or UpdateStage.Extracting;

    public override IReadOnlyList<Hint> Hints => CanCancel ? [new(Glyph.Circle, S.UpdCancelHint, Act.Back)] : [];

    public override void OnOpen() => _ = RunAsync();

    private async Task RunAsync()
    {
        // Progress is reported from the download thread; Progress<T> posts it to the UI thread (MainThreadContext).
        var progress = new Progress<UpdateProgress>(p => { _progress = p; App.Invalidate(); });
        try
        {
            await App.Updates.Backend.InstallAsync(_check, progress, _cts.Token);
            _finished = true;
            if (_check.Package.IsSystem)
            {
                _systemDone = true;
                App.Invalidate();
                await Task.Delay(1500);
                App.Exit(App.ExitRestartSystem);
                return;
            }
            Close();
            App.Toast(S.UpdInstalled(_name, _check.Manifest!.Version));
            _onInstalled(_check);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            _finished = true;
            Close();
            App.Toast(S.UpdCancelled);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _finished = true;
            Close();
            App.Push(Dialog.Message(S.Error, S.UpdFailed(ex.Message)));
        }
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Back) && CanCancel) _cts.Cancel();
    }

    public override void Draw()
    {
        var r = new Rectangle(110, 140, Theme.Width - 220, 172);
        Ui.Draw.Panel(r, 16, Theme.Panel);
        Ui.Draw.PanelOutline(r, 16, 1.5f, Theme.Separator);
        Ui.Draw.TextFit(Fonts.Title, $"{_name} {_check.Manifest!.Version}", r.X + 32, r.Y + 28, r.Width - 64, Theme.Text);

        if (_systemDone)
        {
            Ui.Draw.CheckMark(r.X + 46, r.Y + 112, 26, Theme.Success);
            Ui.Draw.Text(Fonts.Body, S.UpdSystemInstalled, r.X + 76, r.Y + 100, Theme.Text);
            return;
        }

        string stage = _progress.Stage switch
        {
            UpdateStage.Downloading => S.UpdStageDownloading,
            UpdateStage.Verifying => S.UpdStageVerifying,
            UpdateStage.Extracting => S.UpdStageExtracting,
            UpdateStage.Switching => S.UpdStageSwitching,
            _ => S.UpdStageDone,
        };
        Ui.Draw.Text(Fonts.Body, stage, r.X + 32, r.Y + 84, Theme.TextDim);

        long total = _progress.Total > 0 ? _progress.Total : _check.Manifest.Size;
        bool downloading = _progress.Stage == UpdateStage.Downloading;
        if (downloading)
            Ui.Draw.TextRight(Fonts.Body, S.UpdProgressBytes(_progress.Done, total), r.X + r.Width - 32, r.Y + 84, Theme.Text);
        float fraction = !downloading ? 1 : total > 0 ? (float)_progress.Done / total : 0;
        var bar = new Rectangle(r.X + 32, r.Y + 126, r.Width - 64, 14);
        if (downloading || _progress.Stage == UpdateStage.Done)
            Ui.Draw.ProgressBar(bar, fraction, Theme.Accent);
        else
        {
            // Stages without byte counts: an indeterminate stripe.
            Ui.Draw.Panel(bar, 7, Theme.Separator);
            float w = bar.Width * 0.25f;
            float x = bar.X + (float)((App.Now * 0.8 % 1.0) * (bar.Width - w));
            Ui.Draw.Panel(new Rectangle(x, bar.Y, w, bar.Height), 7, Theme.Accent);
        }
    }
}
