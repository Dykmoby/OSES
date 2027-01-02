using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// One folder; an inner one opens as another screen above it. ✕ opens, □ marks, △ shows what can be done. While
/// something is being carried (<see cref="FileSession.Paste"/>) only folders can be chosen and □ puts it here.
/// </summary>
internal sealed class FileFolderScreen : Screen
{
    private const float IconZone = 64, MoreZone = 64;

    private readonly FileSession _files;
    private readonly string _path;
    private readonly IReadOnlyList<string> _names;
    private readonly bool _writable;
    private readonly ListView _list = new(Theme.ListArea(FileUi.HeaderHeight), FileUi.RowHeight);
    private readonly HashSet<string> _marks = [];
    private IReadOnlyList<FileItem>? _items;
    private int _folders;
    private string? _marksSize;
    private int _loading, _measuring;
    /// <summary>A command is running: the buttons wait.</summary>
    private bool _busy;
    private bool _closed;

    private readonly string? _first;

    /// <param name="select">Path of the item to put the cursor on.</param>
    public FileFolderScreen(FileSession files, string path, string? select = null)
    {
        _first = select;
        _files = files;
        _path = path;
        _names = files.PathOf(path);
        _writable = files.Store.CanWrite(path);
    }

    public override string Title => _names[^1];
    public string Folder => _path;
    public bool Busy => _busy;

    private FileItem? Current => _items is { Count: > 0 } items && _list.Selected < items.Count ? items[_list.Selected] : null;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var back = new Hint(Glyph.Circle, S.Back, Act.Back);
            var open = new Hint(Glyph.Cross, S.Open, Act.Confirm);
            var create = new Hint(Glyph.Triangle, S.FilesNewFolder, Act.Triangle);
            if (_items == null) return [back];
            if (_files.Paste is { } job)
            {
                var hints = new List<Hint>();
                if (_writable) hints.Add(new(Glyph.Square, S.FilesPasteHere(job.Move), Act.Square));
                if (_folders > 0) hints.Add(open);
                if (_writable) hints.Add(create);
                return [.. hints, back];
            }
            if (Current is not { } item) return _writable ? [new(Glyph.Triangle, S.FilesCreate, Act.Triangle), back] : [back];
            var actions = new Hint(Glyph.Triangle, S.FilesActions, Act.Triangle);
            if (_marks.Count > 0)
                return [new(Glyph.Cross, _marks.Contains(item.Path) ? S.FilesUnmark : S.FilesMark, Act.Confirm), actions, new(Glyph.Circle, S.FilesUnmarkAll, Act.Back)];
            bool opens = FileUi.KindOf(item) is FileKind.Folder or FileKind.Image or FileKind.Music or FileKind.Text;
            return [opens ? open : new(Glyph.Cross, S.FilesProperties, Act.Confirm), back, actions, new(Glyph.Square, S.FilesMark, Act.Square)];
        }
    }

    public override void OnOpen() => _ = LoadAsync(_first);
    public override void OnResume() => _ = LoadAsync();
    public override void OnClose() => _closed = true;

    /// <param name="select">Path of the item to put the cursor on; by default it stays on the same one.</param>
    private async Task LoadAsync(string? select = null)
    {
        int id = ++_loading;
        select ??= Current?.Path;
        IReadOnlyList<FileItem> items;
        try { items = await Task.Run(() => _files.Store.List(_path)); }
        catch (FileStoreException ex)
        {
            if (id != _loading || _closed) return;
            Close();
            Report(ex);
            return;
        }
        if (id != _loading || _closed) return;
        _items = items;
        _folders = items.Count(i => i.IsFolder);
        _list.Count = items.Count;
        if (select != null)
            for (int i = 0; i < items.Count; i++)
                if (items[i].Path == select) _list.Selected = i;
        _marks.RemoveWhere(m => items.All(i => i.Path != m));
        FitList();
        _ = MeasureMarksAsync();
        App.Invalidate();
    }

    /// <summary>The strip at the bottom takes room from the list, and files cannot be chosen then.</summary>
    private void FitList()
    {
        Rectangle area = Theme.ListArea(FileUi.HeaderHeight);
        if (_files.Paste != null) area.Height = FileUi.Tray.Y - 6 - area.Y;
        _list.Area = area;
        _list.Choices = _files.Paste != null ? _folders : null;
        _list.Selected = Math.Clamp(_list.Selected, 0, Math.Max(0, (_list.Choices ?? _list.Count) - 1));
        _list.EnsureVisible();
    }

    private void Report(FileStoreException ex)
    {
        Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}");
        App.Push(_files.IsPulledOut([_path, .. _files.Paste?.Items.Select(i => i.Path) ?? []]) ? Dialog.Failure(S.UsbPulled, S.UsbPulledTitle)
            : ex is NoSpaceException full
            ? Dialog.Failure(S.FilesNoSpace(S.Size(full.Needed), S.Size(full.Free), full.OnCard), S.FilesNoSpaceTitle)
            : Dialog.Failure(S.Sentence(ex.Message)));
    }

    // ── Input ──

    public override void Update(InputFrame input)
    {
        if (_busy) return;
        if (_items == null)
        {
            if (input.Has(Act.Back)) Close();
            return;
        }
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();

        if (_files.Paste is { } job)
        {
            if (input.Has(Act.Select) || (input.Tap is { } at && Raylib.CheckCollisionPointRec(at, FileUi.TrayCancel))) EndPaste(S.FilesPasteCancelled(job.Move));
            else if (input.Has(Act.Back)) Close();
            else if (input.Has(Act.Square) && _writable) PasteHere(job);
            else if (input.Has(Act.Triangle) && _writable) CreateFolder();
            else if (activated >= 0) Open(_items[activated]);
            return;
        }

        if (input.Has(Act.Back))
        {
            if (_marks.Count == 0) { Close(); return; }
            _marks.Clear();
            Sounds.Play(Sfx.Back);
            App.Invalidate();
        }
        else if (input.Has(Act.Triangle))
        {
            if (Current is { } item) OpenMenu(item);
            else if (_writable) OpenCreateMenu();
        }
        else if (input.Has(Act.Square))
        {
            if (Current is { } item) ToggleMark(item);
        }
        else if (activated >= 0)
        {
            FileItem item = _items[activated];
            float x = input.Tap is { } tap ? tap.X - _list.Area.X : IconZone;
            if (_marks.Count > 0 || x < IconZone) ToggleMark(item);
            else if (x > _list.Area.Width - MoreZone) OpenMenu(item);
            else Open(item);
        }
    }

    private void ToggleMark(FileItem item)
    {
        if (!_marks.Remove(item.Path)) _marks.Add(item.Path);
        Sounds.Play(Sfx.Move);
        _ = MeasureMarksAsync();
        App.Invalidate();
    }

    private async Task MeasureMarksAsync()
    {
        int id = ++_measuring;
        List<FileItem> marked = Marked();
        _marksSize = null;
        if (marked.Count == 0) return;
        if (marked.All(m => !m.IsFolder)) { _marksSize = S.Size(marked.Sum(m => m.Size)); return; }
        try
        {
            FileTotals totals = await Task.Run(() => _files.Store.Measure(marked.Select(m => m.Path)));
            if (id != _measuring) return;
            _marksSize = S.Size(totals.Bytes);
            App.Invalidate();
        }
        catch (FileStoreException ex) { Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}"); }
    }

    private List<FileItem> Marked() => [.. _items!.Where(i => _marks.Contains(i.Path))];

    private void Open(FileItem item)
    {
        switch (FileUi.KindOf(item))
        {
            case FileKind.Folder: App.Push(new FileFolderScreen(_files, item.Path)); break;
            case FileKind.Image:
                List<FileItem> images = [.. _items!.Where(i => FileUi.KindOf(i) == FileKind.Image)];
                App.Push(new FileImageScreen(this, images, images.IndexOf(item)));
                break;
            case FileKind.Music:
                List<FileItem> songs = [.. _items!.Where(i => FileUi.KindOf(i) == FileKind.Music)];
                App.Push(new FileMusicScreen(this, songs, songs.IndexOf(item), _names));
                break;
            case FileKind.Text: App.Push(new FileTextScreen(this, item, _names)); break;
            default: ShowProperties(item); break;
        }
    }

    private void ShowProperties(FileItem item) => App.Push(new FilePropertiesDialog(_files, item, _names));

    // ── Actions ──

    private void OpenMenu(FileItem item)
    {
        List<FileItem> marked = Marked();
        if (marked.Count == 0) { OpenMenu(item, viewer: null); return; }
        FileAction[] actions = _writable ? [FileAction.Copy, FileAction.Move, FileAction.Delete, FileAction.MarkAll] : [FileAction.Copy, FileAction.MarkAll];
        App.Push(new FileMenu(S.FilesMarked(marked.Count, null), _marksSize ?? "…", actions, _writable ? null : S.FilesReadOnlyNote, a => Do(a, marked)));
    }

    /// <param name="viewer">The screen that shows the file: it closes when the file is going to change or to be carried.</param>
    public void OpenMenu(FileItem item, Screen? viewer)
    {
        var actions = new List<FileAction> { FileAction.Copy };
        if (CanEdit(item)) actions.Insert(0, FileAction.Edit);
        if (_writable) actions.AddRange([FileAction.Move, FileAction.Rename, FileAction.Delete]);
        actions.Add(FileAction.Properties);
        if (_writable && viewer == null) actions.Add(FileAction.Create);
        string? note = !_writable ? S.FilesReadOnlyNote : FileUi.KindOf(item) == FileKind.Text && item.Size > TextFile.MaxBytes ? S.FilesTooBigToEdit : null;
        App.Push(new FileMenu(_files.NameOf(item.Path), FileUi.Details(item, App.Status.Current.Time), actions, note, a =>
        {
            if (viewer != null && a is not (FileAction.Properties or FileAction.Edit))
            {
                App.Pop(viewer);
                SelectItem(item);
            }
            Do(a, [item]);
        }));
    }

    public bool CanEdit(FileItem item) =>
        _writable && FileUi.KindOf(item) == FileKind.Text && !item.IsLink && item.Size <= TextFile.MaxBytes;

    /// <summary>Opens the editor over this folder or over the viewer.</summary>
    public async Task EditAsync(FileItem item)
    {
        if (_busy) return;
        _busy = true;
        Screen from = App.Top;
        try
        {
            FileEditScreen editor = await FileEditScreen.OpenAsync(_files, item.Path);
            if (App.Top == from) App.Push(editor);
        }
        catch (FileStoreException ex) { Report(ex); }
        finally { _busy = false; }
    }

    /// <summary>The viewer cannot read the file. If that is because the stick was pulled out, closes it and says so.</summary>
    public bool ClosedAsPulledOut(FileItem item, Screen viewer)
    {
        if (!_files.IsPulledOut(item.Path)) return false;
        App.Pop(viewer);
        App.Push(Dialog.Failure(S.UsbPulled, S.UsbPulledTitle));
        return true;
    }

    /// <summary>The viewer went on to another file: the cursor follows.</summary>
    public void SelectItem(FileItem item)
    {
        for (int i = 0; i < _items!.Count; i++)
            if (_items[i].Path == item.Path) _list.Selected = i;
        _list.EnsureVisible();
    }

    private void Do(FileAction action, List<FileItem> items)
    {
        switch (action)
        {
            case FileAction.Copy or FileAction.Move:
                _files.Paste = new PasteJob(items, action == FileAction.Move, Describe(items));
                _marks.Clear();
                FitList();
                App.Invalidate();
                break;
            case FileAction.Rename: Rename(items[0]); break;
            case FileAction.Delete: _ = DeleteAsync(items); break;
            case FileAction.Properties: ShowProperties(items[0]); break;
            case FileAction.Edit: _ = EditAsync(items[0]); break;
            case FileAction.Create: OpenCreateMenu(); break;
            case FileAction.MarkAll:
                foreach (FileItem i in _items!) _marks.Add(i.Path);
                _ = MeasureMarksAsync();
                App.Invalidate();
                break;
        }
    }

    /// <summary>«IMG_2041.jpg» in quotes for one thing, «3 файла» for several.</summary>
    private string Describe(List<FileItem> items) => items.Count == 1
        ? $"«{FileUi.FitName(Fonts.SmallBold, _files.NameOf(items[0].Path), 240)}»"
        : S.FilesObject(items.Count(i => i.IsFolder), items.Count(i => !i.IsFolder));

    private void OpenCreateMenu() =>
        App.Push(new FileMenu(S.FilesCreate, S.FilesCreateIn(Title), [FileAction.NewFolder, FileAction.NewText], null, a =>
        {
            if (a == FileAction.NewFolder) CreateFolder();
            else CreateText("");
        }));

    private void CreateText(string initial) =>
        App.Push(new KeyboardScreen(S.FilesNewFile, S.FilesNewFileName, initial, 100, name => _ = CreateTextAsync(name.Trim()), russianFirst: true));

    private async Task CreateTextAsync(string name)
    {
        _busy = true;
        string file = name.Length == 0 ? S.FilesNote + ".txt" : FileUi.KindOf(name) == FileKind.Text ? name : name + ".txt";
        string? path = null;
        try
        {
            path = await Task.Run(() => _files.Store.CreateFile(_path, file, anyName: name.Length == 0));
            App.Push(await FileEditScreen.OpenAsync(_files, path));
        }
        catch (FileStoreException ex)
        {
            if (path != null || _files.IsPulledOut(_path)) Report(ex);
            else App.Push(Dialog.Failure(S.Sentence(ex.Message), onClose: () => CreateText(name)));
        }
        _busy = false;
        await LoadAsync(path);
    }

    private void CreateFolder() =>
        App.Push(new KeyboardScreen(S.FilesNewFolder, S.FilesFolderName, "", 100,
            name => _ = RunAsync(() => _files.Store.CreateFolder(_path, name.Trim())), russianFirst: true));

    private void Rename(FileItem item)
    {
        // The extension is not in the field: without it the file would stop opening.
        string extension = item.IsFolder ? "" : Path.GetExtension(item.Name);
        if (extension.Length is < 2 or > 6 || extension.Length == item.Name.Length) extension = "";
        string stem = item.Name[..^extension.Length];
        App.Push(new KeyboardScreen(S.FilesRename, extension.Length > 0 ? S.FilesNewNameKeeps(extension) : S.FilesNewName, stem, 100, name =>
        {
            name = name.Trim();
            _ = RunAsync(() => _files.Store.Rename(item.Path, name.Length > 0 ? name + extension : ""));
        }, russianFirst: stem.Any(c => c is >= 'А' and <= 'ё')));
    }

    /// <param name="operation">Returns the path to put the cursor on.</param>
    private async Task RunAsync(Func<string> operation)
    {
        _busy = true;
        string? select = null;
        try { select = await Task.Run(operation); }
        catch (FileStoreException ex) { Report(ex); }
        _busy = false;
        await LoadAsync(select);
    }

    private async Task DeleteAsync(List<FileItem> items)
    {
        _busy = true;
        string text;
        List<string> folders = [.. items.Where(i => i is { IsFolder: true, IsLink: false }).Select(i => i.Path)];
        try
        {
            text = items.Count == 1 ? "" : Names(items) + ". ";
            if (folders.Count > 0)
            {
                FileTotals inside = await Task.Run(() => _files.Store.Measure(folders));
                if (inside.Files + inside.Folders > 0) text += S.FilesDeleteInside(S.FilesInside(inside.Folders, inside.Files), S.Size(inside.Bytes)) + " ";
            }
        }
        catch (FileStoreException ex)
        {
            Report(ex);
            return;
        }
        finally { _busy = false; }
        string what = items.Count == 1 ? $"«{FileUi.FitName(Fonts.Title, items[0].Name, 300)}»" : Describe(items);
        App.Push(Dialog.Confirm(S.FilesDeleteTitle(what), text + S.FilesDeleteForever, S.FilesDelete, () => _ = ConfirmedAsync(), danger: true));

        async Task ConfirmedAsync()
        {
            var wait = new BusyOverlay(S.FilesDeleting, delay: 0.3);
            _marks.Clear(); // or their size would be counted while they disappear
            App.Push(wait);
            FileStoreException? error = null;
            try { await Task.Run(() => _files.Store.Delete([.. items.Select(i => i.Path)])); }
            catch (FileStoreException ex) { error = ex; }
            App.Pop(wait); // reads the folder again
            if (error != null) Report(error);
            else App.Toast(S.FilesDeleted(Describe(items)));
        }

        static string Names(List<FileItem> items)
        {
            string names = string.Join(", ", items.Take(3).Select(i => FileUi.FitName(Fonts.Small, i.Name, 300)));
            return items.Count > 3 ? S.FilesAndMore(names, items.Count - 3) : names;
        }
    }

    // ── Carrying ──

    private void EndPaste(string? toast, Sfx sound = Sfx.Back)
    {
        _files.Paste = null;
        FitList();
        if (toast != null) App.Toast(toast, sound: sound);
    }

    private void PasteHere(PasteJob job)
    {
        if (job.Move && job.Items.All(i => Path.GetDirectoryName(i.Path) == _path))
        {
            App.Toast(S.FilesAlreadyHere, sound: Sfx.Back);
            return;
        }
        App.Push(new FileTransferScreen(_files.Store, job, _path, (paths, toast, error, linksLeft) =>
        {
            // After an error the strip stays: another folder may do, or some room can be made.
            if (error != null) { Report(error); return; }
            EndPaste(toast, paths.Count > 0 ? Sfx.Done : Sfx.Back);
            _ = LoadAsync(paths.Count > 0 ? paths[0] : null);
            if (linksLeft > 0) App.Push(Dialog.Message(S.FilesProgressTitle(job.Move), S.FilesLinksLeft(linksLeft)));
        }));
    }

    // ── Drawing ──

    public override void Draw()
    {
        PasteJob? job = _files.Paste;
        if (_items is not { } items)
        {
            FileUi.Header(_names, S.Loading);
            return;
        }
        if (_marks.Count > 0) Ui.Draw.TextMid(Fonts.SmallBold, S.FilesMarked(_marks.Count, _marksSize), 52, Theme.Content.Y + 13, Theme.Text);
        else if (!_writable) FileUi.Header(_names, S.FilesReadOnly, locked: true);
        else FileUi.Header(_names, items.Count > 0 ? S.FilesInside(_folders, items.Count - _folders) : "");

        if (items.Count == 0)
        {
            Icons.Folder(400, 214, 96, Theme.TextFaint);
            Ui.Draw.TextCentered(Fonts.Body, S.FilesEmpty, new Rectangle(36, 276, 728, 36), Theme.TextDim);
        }
        else DrawList(items, job != null);

        if (job != null)
            FileUi.DrawTray(job.Move, _writable ? S.FilesPasteTo(job.Move, job.What, Title) : S.FilesPasteElsewhere(job.Move, job.What));
    }

    private void DrawList(IReadOnlyList<FileItem> items, bool carrying)
    {
        DateTimeOffset now = App.Status.Current.Time;
        bool more = !carrying && _marks.Count == 0;
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            FileItem item = items[i];
            bool marked = _marks.Contains(item.Path), off = carrying && !item.IsFolder;
            Rectangle r = _list.RowRect(i);
            if (marked && i != _list.Selected) Ui.Draw.Panel(new Rectangle(r.X, r.Y + 1, r.Width, r.Height - 2), 10, Theme.Raised);
            // While only folders can be chosen and there are none, nothing is selected.
            RowInk ink = off || (marked && i != _list.Selected) ? default : Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, right = r.X + r.Width - 16, x = r.X + 64;
            if (marked)
            {
                Ui.Draw.Panel(new Rectangle(r.X + 17, cy - 14, 28, 28), 7, ink.Icon);
                Icons.Draw(Icon.Check, r.X + 31, cy, ink.Selected ? Theme.Accent : Theme.OnAccent);
            }
            else Icons.Draw(FileUi.IconOf(FileUi.KindOf(item)), r.X + 31, cy, off ? Theme.TextFaint : ink.Icon);

            float max = right - (more ? 44 : 0) - x;
            Ui.Draw.Text(Fonts.BodyBold, FileUi.FitName(Fonts.BodyBold, _files.NameOf(item.Path), max), x, r.Y + 5, off ? Theme.TextFaint : ink.Text);
            Ui.Draw.TextMid(Fonts.Small, FileUi.Details(item, now), x, r.Y + 45, off ? Theme.TextFaint : ink.Value, max);
            if (more) Icons.Draw(Icon.More, right - 12, cy, ink.Faint);
        }
        _list.EndClip();
    }
}
