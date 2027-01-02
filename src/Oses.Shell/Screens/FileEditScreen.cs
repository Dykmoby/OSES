using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// Changes a text file. With the keyboard five lines are visible and the D-pad chooses a key; without it there are
/// twelve and the D-pad moves the cursor. ✕ brings the keyboard, ○ takes it away, Start saves. What is typed is kept
/// until it is saved or given up, even when the stick with the file is pulled out.
/// </summary>
internal sealed class FileEditScreen : Screen
{
    private const float LineHeight = 30, Left = 52, TextWidth = 682, Top = 58, KeyboardTop = 209;
    private const int RowsTyping = 5, RowsReading = 12;
    private const double UndoPause = 2;

    private readonly FileSession _files;
    private readonly TextDocument _text;
    private readonly TextLayout _layout;
    private readonly TextKeyboard _keys;
    private readonly string _openedPath;
    private string _path;
    /// <summary>Where the file is, when it is not the card. It stays here after it is pulled out.</summary>
    private FilePlace? _stick;
    /// <summary>What the file has now, to know it again on a stick that was pulled out and put back.</summary>
    private byte[] _onDisk;

    private TextPlace _cursor;
    /// <summary>Where the cursor wants to be while it goes up and down through shorter lines.</summary>
    private float? _goalX;
    private float _scroll;
    private bool _typing, _saved;
    private double _editedAt;
    private readonly Repeater _eraseTouch = new();
    private bool _touchErased;

    private FileEditScreen(FileSession files, string path, TextDocument text, TextLayout layout, byte[] onDisk, bool russian)
    {
        (_files, _path, _openedPath, _text, _layout, _onDisk) = (files, path, path, text, layout, onDisk);
        _stick = files.StickOf(path);
        _keys = new TextKeyboard(russian);
        _typing = text.IsEmpty;
    }

    /// <summary>Reads the file; a <see cref="FileStoreException"/> when it cannot be changed.</summary>
    public static Task<FileEditScreen> OpenAsync(FileSession files, string path)
    {
        Func<char, float> widths = FileUi.LetterWidths(Fonts.Small);
        return Task.Run(() =>
        {
            TextDocument text = TextDocument.Open(path);
            bool russian = text.IsEmpty || Enumerable.Range(0, text.LineCount).Any(i => text[i].Any(c => c is >= 'Ё' and <= 'ё'));
            return new FileEditScreen(files, path, text, new TextLayout(text, TextWidth, widths), text.ToBytes()!, russian);
        });
    }

    public override string Title => Path.GetFileName(_path);

    public override Badge? Badge =>
        _text.IsChanged ? new(S.EditUnsaved, Theme.Accent) : _saved ? new(S.EditSaved, Theme.Success, Icon.Check) : new("", default);

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var save = new Hint(Glyph.Start, S.EditSave, Act.Menu);
            if (_typing)
                return [save, new(Glyph.Circle, S.EditToText, Act.Back), new(Glyph.Select, S.HintLang, Act.Select),
                    new(Glyph.L1, _keys.ShowsSymbols ? S.EditMoreSymbols : S.HintShift, Act.L1)];
            var hints = new List<Hint> { save, new(Glyph.Circle, S.Back, Act.Back), new(Glyph.Cross, S.EditType, Act.Confirm), new(Glyph.R1, S.ViewPage, Act.R1) };
            if (_text.CanUndo) hints.Add(new(Glyph.Select, S.EditUndo, Act.Select));
            return hints;
        }
    }

    private float ViewHeight => (_typing ? RowsTyping : RowsReading) * LineHeight;
    private float MaxScroll => MathF.Max(0, _layout.RowCount * LineHeight - ViewHeight);

    // ── Input ──

    public override void Update(InputFrame input)
    {
        // The physical keyboard of a PC works with and without the one on the screen; here Enter is a line break.
        if (input.Typed.Length > 0) Insert(input.Typed);
        if (input.EnterKey || (input.LineBreak && _typing)) Insert("\n");
        if (input.EraseRepeat) Erase();
        foreach (Act a in input.Caret) Walk(a);

        foreach (Act a in input.Actions)
        {
            if (App.Top != this) return; // a dialog has opened
            switch (a)
            {
                case Act.Confirm when input.EnterKey: break;
                case Act.Square: Erase(); break;
                case Act.Menu: _ = SaveAsync(); return;
                default:
                    if (_typing) UpdateTyping(a);
                    else UpdateReading(a);
                    break;
            }
        }
        if (App.Top == this) UpdateTouch(input);
    }

    private void UpdateTyping(Act a)
    {
        switch (a)
        {
            case Act.Up or Act.Down or Act.Left or Act.Right:
                _keys.Move(a);
                Sounds.Play(Sfx.Move);
                break;
            case Act.Confirm: PressKey(); break;
            case Act.Triangle: Insert(" "); break;
            case Act.Back: ShowKeyboard(false); break;
            case Act.L1: _keys.Shift(); Sounds.Play(Sfx.Key); break;
            case Act.R1: _keys.SwitchSymbols(); Sounds.Play(Sfx.Key); break;
            case Act.Select: _keys.SwitchLanguage(); Sounds.Play(Sfx.Key); break;
        }
    }

    private void UpdateReading(Act a)
    {
        switch (a)
        {
            case Act.Up or Act.Down or Act.Left or Act.Right: Walk(a); break;
            case Act.Confirm: ShowKeyboard(true); break;
            case Act.Back: Leave(); break;
            case Act.L1: Page(-1); break;
            case Act.R1: Page(+1); break;
            case Act.Select: Undo(); break;
        }
    }

    private void UpdateTouch(InputFrame input)
    {
        bool onText = input.PointerStart.Y < (_typing ? KeyboardTop : Theme.BodyHeight) && input.PointerStart.Y >= Theme.Panel.Y;
        if (input.DragY != 0 && (onText || !input.PointerDown)) _scroll = Math.Clamp(_scroll - input.DragY, 0, MaxScroll);

        bool erasing = input.PointerDown && _typing && _keys.IsErase(input.PointerStart) && input.Swipe.Length() < 30;
        (_, bool repeat) = _eraseTouch.Update(erasing, App.Now);
        if (repeat)
        {
            _touchErased = true;
            Erase();
            App.Invalidate();
        }
        if (input.PointerDown) return;
        bool held = _touchErased;
        _touchErased = false;
        if (held || input.Tap is not { } tap) return;

        if (!onText)
        {
            if (_typing && _keys.Choose(tap)) PressKey();
            return;
        }
        int row = (int)MathF.Floor((tap.Y - Top + _scroll) / LineHeight);
        MoveTo(row >= _layout.RowCount ? _text.End : _layout.Nearest(row, tap.X - Left));
        if (!_typing) ShowKeyboard(true);
        else Sounds.Play(Sfx.Move);
    }

    private void PressKey()
    {
        (TextKey kind, string letter) = _keys.Press();
        switch (kind)
        {
            case TextKey.Char: Insert(letter); break;
            case TextKey.Space: Insert(" "); break;
            case TextKey.Enter: Insert("\n"); break;
            case TextKey.Erase: Erase(); break;
            default: Sounds.Play(Sfx.Key); break;
        }
    }

    private void ShowKeyboard(bool on)
    {
        _typing = on;
        Follow();
        Sounds.Play(on ? Sfx.Confirm : Sfx.Back);
    }

    // ── The cursor ──

    private void Walk(Act direction)
    {
        TextPlace before = _cursor;
        float? goal = null;
        if (direction is Act.Left or Act.Right) MoveTo(direction == Act.Left ? _text.Before(_cursor) : _text.After(_cursor));
        else
        {
            (int row, float x) = _layout.Find(_cursor);
            goal = _goalX ?? x;
            row += direction == Act.Up ? -1 : 1;
            if (row < 0) MoveTo(default);
            else if (row >= _layout.RowCount) MoveTo(_text.End);
            else MoveTo(_layout.Nearest(row, goal.Value));
        }
        _goalX = goal;
        if (_cursor != before) Sounds.Play(Sfx.Move);
    }

    private void Page(int direction)
    {
        const int rows = RowsReading - 1; // one stays to go on reading from
        TextPlace before = _cursor;
        (int row, float x) = _layout.Find(_cursor);
        float goal = _goalX ?? x;
        _scroll += direction * rows * LineHeight;
        MoveTo(_layout.Nearest(row + direction * rows, goal));
        _goalX = goal;
        if (_cursor != before) Sounds.Play(Sfx.Move);
    }

    private void MoveTo(TextPlace place)
    {
        _cursor = place;
        _goalX = null;
        _text.Seal();
        Follow();
    }

    /// <summary>Brings the cursor into view, with a line above and below it.</summary>
    private void Follow()
    {
        int row = _layout.Find(_cursor).Row;
        _scroll = MathF.Min(_scroll, (row - 1) * LineHeight);
        _scroll = MathF.Max(_scroll, (row + 2) * LineHeight - ViewHeight);
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    // ── Edits ──

    private void Insert(string text)
    {
        SealAfterPause();
        if (_text.Insert(_cursor, text) is { } end)
        {
            Changed(_cursor.Line, end);
            return;
        }
        bool full = _text.CanHold(text);
        App.Push(Dialog.Failure(full ? S.EditFull : S.EditNoLetter, full ? S.EditFullTitle : S.EditNoLetterTitle));
    }

    private void Erase()
    {
        SealAfterPause();
        TextPlace to = _text.Backspace(_cursor);
        if (to != _cursor) Changed(to.Line, to);
    }

    private void Undo()
    {
        if (_text.Undo() is var (from, to)) Changed(from.Line, to);
    }

    private void Changed(int firstLine, TextPlace cursor)
    {
        _layout.Update(firstLine, cursor.Line);
        _cursor = cursor;
        _goalX = null;
        _saved = false;
        Follow();
        Sounds.Play(Sfx.Key);
    }

    private void SealAfterPause()
    {
        if (App.Now - _editedAt > UndoPause) _text.Seal();
        _editedAt = App.Now;
    }

    // ── Saving ──

    /// <returns>False when it did not work; the user knows it already.</returns>
    private async Task<bool> SaveAsync()
    {
        if (_text.IsChanged)
        {
            byte[] data = _text.ToBytes()!; // every letter was checked when it was typed
            if (await WriteAsync(() => Overwrite(data)) is { } error)
            {
                Fail(error, data);
                return false;
            }
            _onDisk = data;
            _text.MarkSaved();
        }
        _saved = true;
        Sounds.Play(Sfx.Done);
        App.Invalidate();
        return true;
    }

    private async Task<FileStoreException?> WriteAsync(Action write)
    {
        var wait = new BusyOverlay(S.EditSaving, delay: 0.3);
        App.Push(wait);
        try
        {
            await Task.Run(write);
            return null;
        }
        catch (FileStoreException ex)
        {
            Log.Warn($"editor: {ex.Message} {ex.InnerException?.Message}");
            return ex;
        }
        finally { App.Pop(wait); }
    }

    private void Overwrite(byte[] data)
    {
        if (_stick != null && !_files.IsIn(_stick)) FindStickAgain(data);
        _files.Store.Overwrite(_path, data);
    }

    /// <summary>A stick gets another folder every time it is put in. It is the same one if this file on it is the same.</summary>
    private void FindStickAgain(byte[] data)
    {
        string inside = Path.GetRelativePath(_stick!.Path, _path);
        foreach (FilePlace place in _files.Places.Where(p => p is { Stick: not null, Writable: true }))
        {
            string path = Path.Combine(place.Path, inside);
            try
            {
                if (new FileInfo(path) is not { Exists: true, Length: <= TextFile.MaxBytes }) continue;
                byte[] there = File.ReadAllBytes(path);
                // Pulled out in the middle of saving it may have the new text already.
                if (!there.AsSpan().SequenceEqual(_onDisk) && !there.AsSpan().SequenceEqual(data)) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            (_stick, _path) = (place, path);
            return;
        }
    }

    private void Fail(FileStoreException error, byte[] data)
    {
        bool card = _stick == null;
        string text = !card && !_files.IsIn(_stick!) ? S.EditPulled
            : error.IsNoSpace ? card ? S.EditNoSpaceCard : S.EditNoSpaceUsb
            : S.Sentence(error.Message);
        string[] buttons = card ? [S.EditReturn] : [S.EditReturn, S.EditToMyFiles];
        App.Push(new Dialog(S.EditFailedTitle, text, buttons, i => { if (i == 1) _ = SaveToMyFilesAsync(data); }, initial: buttons.Length - 1)
            { IsFailure = true, BackLabel = S.EditReturn });
    }

    private async Task SaveToMyFilesAsync(byte[] data)
    {
        string path = "";
        FileStoreException? error = await WriteAsync(() => path = _files.Store.CreateFile(_files.Store.Root, Path.GetFileName(_path), data, anyName: true));
        if (error != null)
        {
            App.Push(Dialog.Failure(error.IsNoSpace ? S.EditNoSpaceCard : S.Sentence(error.Message), S.EditFailedTitle));
            return;
        }
        (_path, _stick, _onDisk) = (path, null, data);
        _text.MarkSaved();
        _saved = true;
        Sounds.Play(Sfx.Done);
        App.Invalidate();
    }

    private void Leave()
    {
        if (!_text.IsChanged) { GoBack(); return; }
        string text = S.EditAsk(FileUi.FitName(Fonts.Small, Title, 300));
        App.Push(new Dialog(S.EditAskTitle, text, [S.EditReturn, S.EditDiscard, S.EditSave], i =>
        {
            if (i == 1) GoBack();
            else if (i == 2) _ = SaveAndLeaveAsync();
        }, initial: 2) { DangerButton = 1, BackLabel = S.EditReturn });
    }

    private async Task SaveAndLeaveAsync()
    {
        if (await SaveAsync()) GoBack();
    }

    /// <summary>To the screen it was opened from, if the file is still there.</summary>
    private void GoBack()
    {
        bool gone = _stick != null && !_files.IsIn(_stick);
        if ((_path == _openedPath && !gone) || App.Find<FilePlacesScreen>() is not { } places) Close();
        else if (gone) places.CloseAbove();
        else places.GoTo(Path.GetDirectoryName(_path)!, _path);
    }

    // ── Drawing ──

    public override void Draw()
    {
        (int cursorRow, float cursorX) = _layout.Find(_cursor);
        float view = ViewHeight, cursorY = Top + cursorRow * LineHeight - _scroll;
        Raylib.BeginScissorMode(36, (int)Top, 714, (int)view);
        Ui.Draw.Panel(new Rectangle(40, cursorY, 706, LineHeight), 6, Theme.Separator);
        int first = (int)(_scroll / LineHeight), last = Math.Min(_layout.RowCount - 1, (int)((_scroll + view) / LineHeight));
        for (int i = first; i <= last; i++)
        {
            (int line, int start, int end) = _layout.Row(i);
            string shown = TextFile.Shown(_text[line][start..end]).Replace("\t", "    ");
            Ui.Draw.Text(Fonts.Small, shown, Left, Top + i * LineHeight - _scroll + 4, Theme.Text);
        }
        if (_text.IsEmpty) Ui.Draw.Text(Fonts.Small, S.EditEmpty, Left + 12, Top + 4, Theme.TextDim);
        Raylib.DrawRectangle((int)(Left + cursorX), (int)cursorY + 2, 3, 26, Theme.Accent);
        Raylib.EndScissorMode();
        Ui.Draw.ScrollBar(new Rectangle(758, Top + 4, 6, view - 8), _layout.RowCount * LineHeight, view, _scroll);
        if (!_typing) return;
        Raylib.DrawRectangle(36, (int)KeyboardTop, 728, 1, Theme.Separator);
        _keys.Draw();
    }
}
