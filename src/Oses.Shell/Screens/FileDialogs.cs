using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

internal enum FileAction { Copy, Move, Rename, Delete, Properties, Create, NewFolder, NewText, MarkAll, Edit }

/// <summary>What can be done with a file or with the marked ones, or what can be created.</summary>
internal sealed class FileMenu : Screen
{
    private const float Width = 460, HeaderHeight = 82;
    private readonly float _rowHeight;
    private readonly string _name, _details;
    private readonly IReadOnlyList<FileAction> _actions;
    private readonly string? _note;
    private readonly Action<FileAction> _onPick;
    private readonly Rectangle _rect;
    private readonly ListView _list;

    public FileMenu(string name, string details, IReadOnlyList<FileAction> actions, string? note, Action<FileAction> onPick)
    {
        (_name, _details, _actions, _note, _onPick) = (name, details, actions, note, onPick);
        _rowHeight = actions.Count + (note != null ? 1 : 0) > 6 ? 44 : 48;
        float h = HeaderHeight + actions.Count * _rowHeight + (note != null ? 40 : 0) + 12;
        _rect = new Rectangle((Theme.Width - Width) / 2, MathF.Round((Theme.BodyHeight - h) / 2), Width, h);
        _list = new ListView(new Rectangle(_rect.X + 10, _rect.Y + HeaderHeight, Width - 20, actions.Count * _rowHeight), _rowHeight) { Count = actions.Count };
    }

    public override bool IsOverlay => true;
    public override IReadOnlyList<Hint> Hints => [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Close, Act.Back)];

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        _list.Scroll = 0; // everything is visible
        if (changed) App.Invalidate();
        if (input.Has(Act.Back) || (input.Tap is { } tap && !Raylib.CheckCollisionPointRec(tap, _rect))) Close();
        else if (activated >= 0)
        {
            Close();
            Sounds.Play(Sfx.Confirm);
            _onPick(_actions[activated]);
        }
    }

    public override void Draw()
    {
        Ui.Draw.DialogPanel(_rect);
        Ui.Draw.Text(Fonts.BodyBold, FileUi.FitName(Fonts.BodyBold, _name, Width - 48), _rect.X + 24, _rect.Y + 14, Theme.Text);
        Ui.Draw.TextFit(Fonts.Small, _details, _rect.X + 24, _rect.Y + 46, Width - 48, Theme.TextDim);
        Raylib.DrawRectangle((int)_rect.X + 10, (int)(_rect.Y + HeaderHeight) - 5, (int)Width - 20, 1, Theme.Separator);
        for (int i = 0; i < _actions.Count; i++)
        {
            FileAction action = _actions[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            // From here on it is not about the file itself.
            if (i > 0 && action is FileAction.Create or FileAction.MarkAll) Raylib.DrawRectangle((int)r.X, (int)r.Y - 1, (int)r.Width, 1, Theme.TextFaint);
            bool danger = action == FileAction.Delete;
            (Icon icon, string label) = action switch
            {
                FileAction.Copy => (Icon.Copy, S.FilesCopy),
                FileAction.Move => (Icon.Move, S.FilesMove),
                FileAction.Rename => (Icon.Rename, S.FilesRename),
                FileAction.Delete => (Icon.Trash, S.FilesDelete),
                FileAction.Properties => (Icon.About, S.FilesProperties),
                FileAction.Create => (Icon.FolderNew, S.FilesCreate),
                FileAction.NewFolder => (Icon.Folder, S.FilesCreateFolder),
                FileAction.NewText => (Icon.FileText, S.FilesCreateText),
                FileAction.Edit => (Icon.FileText, S.FilesEdit),
                _ => (Icon.MarkAll, S.FilesMarkAll),
            };
            float cy = r.Y + r.Height / 2;
            Icons.Draw(icon, r.X + 29, cy, danger ? ink.Status(Theme.Danger) : ink.Icon);
            Ui.Draw.TextMid(Fonts.BodyBold, label, r.X + 62, cy, danger ? ink.Status(Theme.Danger) : ink.Text);
        }
        if (_note == null) return;
        float y = _rect.Y + HeaderHeight + _actions.Count * _rowHeight + 24;
        Icons.Draw(Icon.Lock, _rect.X + 35, y, Theme.TextDim);
        Ui.Draw.TextMid(Fonts.Small, _note, _rect.X + 58, y, Theme.TextDim, Width - 80);
    }
}

/// <summary>Copies or moves, asks about taken names and shows how it goes when it takes time.</summary>
internal sealed class FileTransferScreen : Screen
{
    public delegate void Finished(IReadOnlyList<string> paths, string? toast, FileStoreException? error, int linksLeft);

    private const double ShowAfter = 0.3;
    private readonly FileStore _store;
    private readonly PasteJob _job;
    private readonly string _folder;
    private readonly Finished _onFinished;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _lock = new();
    private FileProgress? _progress;
    private SynchronizationContext _ui = null!;
    private double _showAt;
    private bool _asking;
    private NameConflict? _allFiles, _allFolders;

    public FileTransferScreen(FileStore store, PasteJob job, string folder, Finished onFinished) =>
        (_store, _job, _folder, _onFinished) = (store, job, folder, onFinished);

    public override bool IsOverlay => true;
    public override bool Hidden => _asking || App.Now < _showAt;
    public override bool HoldsScreensaver => !_asking;
    public override bool Animating => !_asking;
    public override Sfx CloseSound => Sfx.None;
    public override IReadOnlyList<Hint> Hints => [new(Glyph.Circle, S.FilesAbort, Act.Back)];

    public override void OnOpen()
    {
        _ui = SynchronizationContext.Current!;
        _showAt = App.Now + ShowAfter;
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        IReadOnlyList<string> paths = [];
        int linksLeft = 0;
        string? toast = null;
        FileStoreException? error = null;
        try
        {
            TransferResult result = await Task.Run(() => _store.Transfer([.. _job.Items.Select(i => i.Path)], _folder, _job.Move, Ask, Report, _cts.Token));
            (paths, linksLeft) = (result.Paths, result.LinksLeft);
            int items = _progress?.Items ?? 0;
            // Folders are merged file by file, so the items done may not be the ones that were chosen.
            string what = items == _job.Items.Count ? _job.What : S.FilesObject(0, items);
            toast = items > 0 ? S.FilesDone(_job.Move, what) : S.FilesNothingDone;
        }
        catch (OperationCanceledException)
        {
            toast = _progress is { Item: > 1 } p ? S.FilesStopped(_job.Move, p.Item - 1, p.Items) : S.FilesPasteCancelled(_job.Move);
        }
        catch (FileStoreException ex) { error = ex; }
        Close();
        _onFinished(paths, toast, error, linksLeft);
    }

    private void Report(FileProgress p)
    {
        lock (_lock) _progress = p;
    }

    /// <summary>Called on the thread of the copying, which waits for the answer.</summary>
    private NameConflict Ask(FileConflict c)
    {
        if ((c.IsFolder ? _allFolders : _allFiles) is { } known) return known;
        var answer = new TaskCompletionSource<(NameConflict? Choice, bool ForAll)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ =>
        {
            _asking = true;
            App.Push(new FileConflictDialog(c, _job.Move, (choice, forAll) =>
            {
                _asking = false;
                _showAt = App.Now + ShowAfter;
                answer.SetResult((choice, forAll));
            }));
        }, null);
        (NameConflict? choice, bool forAll) = answer.Task.GetAwaiter().GetResult();
        if (choice is not { } chosen) throw new OperationCanceledException();
        if (forAll)
        {
            if (c.IsFolder) _allFolders = chosen; else _allFiles = chosen;
        }
        return chosen;
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Back)) _cts.Cancel();
    }

    public override void Draw()
    {
        FileProgress p;
        lock (_lock) p = _progress ?? default;
        var r = new Rectangle(100, 130, Theme.Width - 200, 178);
        float left = r.X + 32, right = r.X + r.Width - 32;
        Ui.Draw.DialogPanel(r);
        Ui.Draw.TextMid(Fonts.Title, S.FilesProgressTitle(_job.Move), left, r.Y + 46, Theme.Text);
        if (p.Items > 1) Ui.Draw.TextMidRight(Fonts.Body, S.FilesProgressItem(p.Item, p.Items), right, r.Y + 46, Theme.TextDim);
        float w = p.Total > 0 ? Ui.Draw.TextMidRight(Fonts.Small, S.UpdProgressBytes(p.Done, p.Total), right, r.Y + 98, Theme.Text) + 24 : 0;
        Ui.Draw.TextMid(Fonts.Small, p.Name != null ? FileUi.FitName(Fonts.Small, p.Name, right - left - w) : S.PleaseWait, left, r.Y + 98, Theme.TextDim);
        float part = p.Total > 0 ? (float)((double)p.Done / p.Total) : p.Items > 0 ? (p.Item - 1f) / p.Items : 0;
        Ui.Draw.ProgressBar(new Rectangle(left, r.Y + 126, r.Width - 64, 14), part, Theme.Accent, Theme.Raised);
    }
}

/// <summary>The name is taken: skip, replace (merge folders) or keep both.</summary>
internal sealed class FileConflictDialog : Screen
{
    private static readonly NameConflict[] Choices = [NameConflict.Skip, NameConflict.Replace, NameConflict.KeepBoth];
    private readonly FileConflict _conflict;
    private readonly bool _move;
    private readonly Action<NameConflict?, bool> _onAnswer;
    private readonly FileItem? _old, _new;
    private readonly Rectangle _rect;
    private readonly Rectangle[] _buttons;
    private readonly Rectangle _check;
    private int _selected = 2;
    private bool _forAll;

    /// <param name="onAnswer">Null — stop it all.</param>
    public FileConflictDialog(FileConflict conflict, bool move, Action<NameConflict?, bool> onAnswer)
    {
        (_conflict, _move, _onAnswer) = (conflict, move, onAnswer);
        (_old, _new) = (Look(conflict.Target), Look(conflict.Source));
        float h = 306 + (CanRepeat ? 54 : 0);
        _rect = new Rectangle(100, MathF.Round((Theme.BodyHeight - h) / 2), 600, h);
        _check = new Rectangle(_rect.X + 32, _rect.Y + 186, 536, 44);
        float y = _rect.Y + h - 28 - 54;
        _buttons = [.. Enumerable.Range(0, 3).Select(i => new Rectangle(_rect.X + 32 + i * 181.5f, y, 173, 54))];
    }

    private bool CanRepeat => _conflict.Left > 0;

    private static FileItem? Look(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return new FileItem(path, info.Name, info is DirectoryInfo, false, info is FileInfo { Exists: true } f ? f.Length : 0, info.LastWriteTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public override bool IsOverlay => true;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var hints = new List<Hint> { new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.FilesInterrupt, Act.Back) };
            if (CanRepeat) hints.Add(new(Glyph.Square, S.FilesForAll, Act.Square));
            return hints;
        }
    }

    public override void Update(InputFrame input)
    {
        foreach (Act a in input.Actions)
        {
            switch (a)
            {
                case Act.Left or Act.Right:
                    int next = Math.Clamp(_selected + (a == Act.Left ? -1 : 1), 0, 2);
                    if (next != _selected) Sounds.Play(Sfx.Move);
                    _selected = next;
                    break;
                case Act.Square when CanRepeat: ToggleAll(); break;
                case Act.Confirm: Finish(Choices[_selected]); return;
                case Act.Back: Finish(null); return;
            }
        }
        if (input.Tap is not { } tap) return;
        if (CanRepeat && Raylib.CheckCollisionPointRec(tap, _check)) ToggleAll();
        for (int i = 0; i < 3; i++)
            if (Raylib.CheckCollisionPointRec(tap, _buttons[i])) { Finish(Choices[i]); return; }
    }

    private void ToggleAll()
    {
        _forAll = !_forAll;
        Sounds.Play(Sfx.Move);
    }

    private void Finish(NameConflict? choice)
    {
        Close();
        if (choice != null) Sounds.Play(Sfx.Confirm);
        _onAnswer(choice, _forAll);
    }

    public override void Draw()
    {
        bool folder = _conflict.IsFolder;
        float left = _rect.X + 32;
        Ui.Draw.DialogPanel(_rect);
        Ui.Draw.Text(Fonts.Title, folder ? S.FolderExists : S.FileExists, left, _rect.Y + 26, Theme.Text);
        Ui.Draw.Text(Fonts.Small, FileUi.FitName(Fonts.Small, Path.GetFileName(_conflict.Source), 536), left, _rect.Y + 66, Theme.TextDim);
        Side(left, S.FilesThereNow, _old);
        Side(left + 275, S.FilesComing(_move), _new);
        if (CanRepeat)
        {
            float cy = _check.Y + _check.Height / 2;
            Ui.Draw.Panel(new Rectangle(left, cy - 13, 26, 26), 6, _forAll ? Theme.Accent : Theme.TextFaint);
            if (_forAll) Icons.Draw(Icon.Check, left + 13, cy, Theme.OnAccent);
            else Ui.Draw.Panel(new Rectangle(left + 2, cy - 11, 22, 22), 4, Theme.Ink);
            Ui.Draw.TextMid(Fonts.Small, S.FilesSameForRest(folder), left + 38, cy, Theme.Text);
        }
        string[] labels = [S.FilesSkip, folder ? S.FilesMerge : S.FilesReplace, folder ? S.FilesKeepBothFolders : S.FilesKeepBoth];
        for (int i = 0; i < 3; i++) Ui.Draw.Button(_buttons[i], labels[i], i == _selected, danger: i == 1 && !folder);

        void Side(float x, string title, FileItem? item)
        {
            var r = new Rectangle(x, _rect.Y + 102, 261, 74);
            Ui.Draw.Panel(r, 10, Theme.Raised);
            Ui.Draw.Text(Fonts.Small, title, x + 14, r.Y + 11, Theme.TextDim);
            if (item != null) Ui.Draw.TextFit(Fonts.SmallBold, FileUi.Details(item, App.Status.Current.Time), x + 14, r.Y + 40, 233, Theme.Text);
        }
    }
}

/// <summary>The whole name and what is known about a file or a folder.</summary>
internal sealed class FilePropertiesDialog : Screen
{
    private readonly FileSession _files;
    private readonly FileItem _item;
    private readonly string _name, _where;
    private readonly CancellationTokenSource _cts = new();
    private FileTotals? _inside;
    private ImageHeader? _image;
    private Rectangle _button;

    public FilePropertiesDialog(FileSession files, FileItem item, IReadOnlyList<string> where)
    {
        _files = files;
        _item = item;
        _name = files.NameOf(item.Path);
        _where = string.Join(" / ", where);
    }

    public override bool IsOverlay => true;
    public override IReadOnlyList<Hint> Hints => [new(Glyph.Cross, S.Ok, Act.Confirm)];
    public override void OnClose() => _cts.Cancel();

    public override void OnOpen()
    {
        if (_item is { IsFolder: true, IsLink: false }) _ = MeasureAsync();
        else if (FileUi.KindOf(_item) == FileKind.Image) _image = ImageHeader.Read(_item.Path);
    }

    private async Task MeasureAsync()
    {
        try
        {
            FileTotals inside = await Task.Run(() => _files.Store.Measure([_item.Path], _cts.Token));
            _inside = inside;
            App.Invalidate();
        }
        catch (OperationCanceledException) { }
        catch (FileStoreException ex) { Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}"); }
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Confirm) || input.Has(Act.Back) || (input.Tap is { } tap && Raylib.CheckCollisionPointRec(tap, _button))) Close();
    }

    public override void Draw()
    {
        DateTimeOffset now = App.Status.Current.Time;
        bool folder = _item is { IsFolder: true, IsLink: false };
        var rows = new List<(string, string)> { (S.PropType, FileUi.TypeOf(_item)) };
        rows.Add((S.PropSize, !folder ? S.Size(_item.Size) : _inside is { } t ? S.Size(t.Bytes) : "…"));
        if (folder) rows.Add((S.PropInside, _inside is { } i ? S.FilesInside(i.Folders, i.Files) : "…"));
        if (_image is { } image) rows.Add((S.PropPixels, $"{image.Width}×{image.Height}"));
        rows.Add((S.PropChanged, FileUi.Date(_item.Modified, now, withYear: true)));
        rows.Add((S.PropWhere, _where));

        const float w = 600, pad = 32, textW = w - 2 * pad;
        UiFont font = Fonts.BodyBold;
        List<string> name = FileUi.WrapName(font, _name, textW);
        if (name.Count > 2) name = FileUi.WrapName(font = Fonts.SmallBold, _name, textW);
        bool tight = name.Count > 2;
        float nameLine = font.Size + 4, rowLine = tight ? 28 : 32;
        float h = 26 + 36 + 14 + name.Count * nameLine + 10 + rows.Count * rowLine + 16 + 54 + (tight ? 20 : 28);
        var r = new Rectangle((Theme.Width - w) / 2, MathF.Round(MathF.Max(4, (Theme.BodyHeight - h) / 2)), w, h);
        Ui.Draw.DialogPanel(r);
        float x = r.X + pad, y = r.Y + 26;
        Ui.Draw.Text(Fonts.Title, S.FilesProperties, x, y, Theme.Text);
        y += 50;
        foreach (string line in name)
        {
            Ui.Draw.Text(font, line, x, y, Theme.Text);
            y += nameLine;
        }
        y += 10;
        foreach ((string label, string value) in rows)
        {
            Ui.Draw.TextMid(Fonts.Small, label, x, y + 14, Theme.TextDim);
            Ui.Draw.TextMid(Fonts.Small, value, x + 118, y + 14, Theme.Text, textW - 118);
            y += rowLine;
        }
        _button = new Rectangle(r.X + w - pad - 200, y + 16, 200, 54);
        Ui.Draw.Button(_button, S.Ok, selected: true);
    }
}
