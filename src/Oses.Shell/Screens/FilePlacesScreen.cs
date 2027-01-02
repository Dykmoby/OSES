using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>The file manager opens with this: where to look, and how much room is left.</summary>
internal sealed class FilePlacesScreen : Screen
{
    private FileSession _files = null!;
    private readonly ListView _list = new(new Rectangle(36, 62, 714, 234), Theme.RowHeight);
    /// <summary>Of the disk of the chosen place.</summary>
    private DiskSpace? _space;
    private string? _spaceOf;
    private long? _mine;
    private CancellationTokenSource? _measuring;
    private bool _closed, _scanned, _ejecting;

    public override string Title => S.Files;

    public override IReadOnlyList<Hint> Hints =>
        _files.Paste == null && Chosen is { Stick: not null, Opens: true }
            ? [new(Glyph.Cross, S.Open, Act.Confirm), new(Glyph.Circle, S.Close, Act.Back), new(Glyph.Triangle, S.UsbEject, Act.Triangle)]
            : [new(Glyph.Cross, S.Open, Act.Confirm), new(Glyph.Circle, _files.Paste != null ? S.Back : S.Close, Act.Back)];

    private FilePlace Chosen => _files.Places[Math.Min(_list.Selected, _files.Places.Count - 1)];

    public override void OnOpen()
    {
        _files = new FileSession(App.Sys);
        _list.Count = _files.Places.Count;
        try { _files.Store.EnsureRoot(); }
        catch (FileStoreException ex)
        {
            Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}");
            App.Push(Dialog.Failure(S.Sentence(ex.Message)));
        }
        _ = MeasureAsync();
        _ = WatchAsync();
    }

    /// <summary>Notices sticks for as long as the file manager is open, whatever screen of it is on top.</summary>
    private async Task WatchAsync()
    {
        while (!_closed)
        {
            // An operation that runs ends by itself when its stick is gone, and says so.
            bool busy = _ejecting || App.Above(this).Any(s => s is FileTransferScreen or BusyOverlay or FileFolderScreen { Busy: true });
            if (!busy && await Task.Run(_files.SticksChanged) && !_closed) await RescanAsync(announce: true);
            await Task.Delay(1000);
        }
    }

    private async Task RescanAsync(bool announce)
    {
        bool first = !_scanned;
        IReadOnlyList<FilePlace>? places = await _files.ScanAsync();
        if (_closed) return;
        _scanned = true;
        if (places == null) return;
        IReadOnlyList<FilePlace> before = _files.Places;
        List<FilePlace> gone = [.. before.Where(b => places.All(p => p.Path != b.Path))];
        List<FilePlace> added = [.. places.Where(p => before.All(b => b.Path != p.Path))];
        string chosen = Chosen.Path;
        _files.Places = places;
        _list.Count = _files.Places.Count;
        for (int i = 0; i < _files.Places.Count; i++)
            if (_files.Places[i].Path == chosen) _list.Selected = i;
        _list.Selected = Math.Clamp(_list.Selected, 0, _list.Count - 1);
        _list.EnsureVisible();
        if (gone.Count > 0) Leave(gone);
        if (App.Top is Dialog { IsFailure: true }) { } // it has said so already
        else if (announce && gone.Count > 0) App.Toast(S.UsbGone(gone[0].Name), sound: Sfx.Back);
        else if (announce && added.Count > 0 && !first) App.Toast(S.UsbFound(added[0].Name));
        App.Invalidate();
    }

    /// <summary>Closes what is open on sticks that are no longer there.</summary>
    private void Leave(IReadOnlyList<FilePlace> gone)
    {
        bool IsGone(string path) => gone.Any(g => path == g.Path || path.StartsWith(g.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        if (_files.Paste is { } job && IsGone(job.Items[0].Path)) _files.Paste = null;
        IReadOnlyList<Screen> above = App.Above(this);
        if (above.Any(s => s is FileEditScreen)) return; // the text in it is still there, and it leaves by itself
        if (!above.Any(s => s is FileFolderScreen f && IsGone(f.Folder))) return;
        foreach (Screen s in above)
            if (s is not Dialog { IsFailure: true }) App.Pop(s);
    }

    /// <summary>Closes everything above and opens this folder.</summary>
    public void GoTo(string folder, string? select)
    {
        CloseAbove();
        App.Push(new FileFolderScreen(_files, folder, select));
    }

    public void CloseAbove()
    {
        foreach (Screen s in App.Above(this)) App.Pop(s);
    }

    private async Task EjectAsync(FilePlace place)
    {
        _ejecting = true;
        var wait = new BusyOverlay(S.UsbEjecting, delay: 0.3);
        App.Push(wait);
        _measuring?.Cancel();
        CommandResult result = await _files.EjectAsync(place);
        await RescanAsync(announce: false);
        App.Pop(wait);
        _ejecting = false;
        if (result.Ok) App.Toast(S.UsbEjected(place.Name));
        else App.Push(Dialog.Failure(S.Sentence(result.Error!)));
    }

    public override void OnResume() => _ = MeasureAsync();

    public override void OnClose()
    {
        _closed = true;
        _measuring?.Cancel();
    }

    private async Task MeasureAsync()
    {
        _measuring?.Cancel();
        var cts = _measuring = new CancellationTokenSource();
        try
        {
            await ShowSpaceAsync();
            FileTotals mine = await Task.Run(() => _files.Store.Measure([_files.Store.Root], cts.Token));
            if (!cts.IsCancellationRequested) _mine = mine.Bytes;
        }
        catch (OperationCanceledException) { }
        catch (FileStoreException ex) { Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}"); }
        App.Invalidate();
    }

    private async Task ShowSpaceAsync()
    {
        string path = _spaceOf = Chosen.Opens ? Chosen.Path : _files.Store.Root;
        DiskSpace? space = null;
        try { space = await Task.Run(() => _files.Store.Space(path)); }
        catch (FileStoreException ex) { Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}"); }
        if (path != _spaceOf) return;
        _space = space;
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        _list.Choices = _files.Paste != null ? _files.Places.Count(p => p.Writable) : null;
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (_spaceOf != (Chosen.Opens ? Chosen.Path : _files.Store.Root)) _ = ShowSpaceAsync();
        if (_files.Paste is { } job && (input.Has(Act.Select) || input.Has(Act.Back) ||
            (input.Tap is { } tap && Raylib.CheckCollisionPointRec(tap, FileUi.TrayCancel))))
        {
            _files.Paste = null;
            App.Toast(S.FilesPasteCancelled(job.Move), sound: Sfx.Back);
            return;
        }
        if (input.Has(Act.Back)) Close();
        else if (input.Has(Act.Triangle) && _files.Paste == null && Chosen is { Stick: not null, Opens: true } stick) _ = EjectAsync(stick);
        else if (activated >= 0)
        {
            FilePlace place = _files.Places[activated];
            if (place.Opens) App.Push(new FileFolderScreen(_files, place.Path));
            else App.Push(Dialog.Failure(place.Stick!.State == UsbState.Bad ? S.UsbBad : S.UsbUnknown, place.Name));
        }
    }

    public override void Draw()
    {
        _list.BeginClip();
        for (int i = 0; i < _list.Count; i++)
        {
            FilePlace place = _files.Places[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, right = r.X + r.Width - 16;
            bool off = _files.Paste != null && !place.Writable;
            Icons.Draw(place.Icon, r.X + 31, cy, off ? Theme.TextFaint : ink.Icon);
            Ui.Draw.TextMid(Fonts.BodyBold, place.Name, r.X + 64, cy, off ? Theme.TextFaint : ink.Text);
            if (!off) Icons.Draw(Icon.Chevron, right - 9, cy, ink.Faint);
            right -= 34;
            if (i == 0)
            {
                Ui.Draw.TextMidRight(Fonts.Body, _mine is { } mine ? S.Size(mine) : "…", right, cy, ink.Value);
                continue;
            }
            if (place.Writable) continue;
            Color dim = off ? Theme.TextFaint : ink.Value;
            if (!place.Opens) { Ui.Draw.TextMidRight(Fonts.Small, S.UsbUnreadable, right, cy, dim); continue; }
            Icons.Draw(Icon.Lock, right - 11, cy, dim);
            Ui.Draw.TextMidRight(Fonts.Small, S.FilesReadOnly, right - 32, cy, dim);
        }
        _list.EndClip();
        if (_space is { Total: > 0 } space) DrawSpace(space);
        if (_files.Paste is { } job) FileUi.DrawTray(job.Move, S.FilesPasteWhere(job.Move, job.What));
    }

    private void DrawSpace(DiskSpace space)
    {
        const float left = 52, width = 682, y = 338, h = 14;
        Ui.Draw.TextMid(Fonts.BodyBold, S.FilesFree(S.Size(space.Free)), left, 314, Theme.Text);
        Ui.Draw.TextMidRight(Fonts.Body, S.FilesOf(S.Size(space.Total)), left + width, 314, Theme.TextDim);

        bool card = _files.StickOf(_spaceOf!) == null;
        long used = Math.Max(0, space.Total - space.Free), mine = card ? Math.Min(used, _mine ?? 0) : used;
        // What is there at all stays visible, however little it is.
        float Pixels(long bytes) => bytes == 0 ? 0 : MathF.Max(4, MathF.Round(width * bytes / space.Total));
        float mineW = Pixels(mine), usedW = MathF.Max(mineW, Pixels(used));
        var bar = new Rectangle(left, y, width, h);
        Ui.Draw.Panel(bar, h / 2, Theme.Raised);
        Part(0, mineW, Theme.Accent);
        Part(mineW + (mineW > 0 ? 2 : 0), usedW, Theme.TextFaint);

        if (_files.Paste != null || !card) return;
        float x = left;
        Legend(Theme.Accent, S.MyFiles, _mine is null ? "…" : S.Size(mine));
        Legend(Theme.TextFaint, S.FilesRest, _mine is null ? "…" : S.Size(used - mine));

        // The ends of the bar are round, so a part of it is the whole bar seen through a window.
        void Part(float from, float to, Color c)
        {
            if (to <= from) return;
            Raylib.BeginScissorMode((int)(left + from), (int)y, (int)(to - from), (int)h);
            Ui.Draw.Panel(bar, h / 2, c);
            Raylib.EndScissorMode();
        }

        void Legend(Color c, string name, string size)
        {
            Raylib.DrawCircleSector(new(x + 7, 386), 7, 0, 360, 24, c);
            x += 24;
            x += Ui.Draw.TextMid(Fonts.Small, name, x, 386, Theme.TextDim) + 8;
            x += Ui.Draw.TextMid(Fonts.Small, size, x, 386, Theme.Text) + 30;
        }
    }
}
