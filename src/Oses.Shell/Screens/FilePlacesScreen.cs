using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>The file manager opens with this: where to look, and how much room is left.</summary>
internal sealed class FilePlacesScreen : Screen
{
    private readonly FileSession _files = new();
    private readonly ListView _list = new(new Rectangle(36, 62, 714, 234), Theme.RowHeight);
    private CardSpace? _space;
    private long? _mine;
    private CancellationTokenSource? _measuring;

    public override string Title => S.Files;

    public override IReadOnlyList<Hint> Hints =>
        [new(Glyph.Cross, S.Open, Act.Confirm), new(Glyph.Circle, _files.Paste != null ? S.Back : S.Close, Act.Back)];

    public override void OnOpen()
    {
        _list.Count = _files.Places.Count;
        try { _files.Store.EnsureRoot(); }
        catch (FileStoreException ex)
        {
            Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}");
            App.Push(Dialog.Failure(S.Sentence(ex.Message)));
        }
        _ = MeasureAsync();
    }

    public override void OnResume() => _ = MeasureAsync();
    public override void OnClose() => _measuring?.Cancel();

    private async Task MeasureAsync()
    {
        _measuring?.Cancel();
        var cts = _measuring = new CancellationTokenSource();
        try
        {
            _space = _files.Store.Space();
            App.Invalidate();
            FileTotals mine = await Task.Run(() => _files.Store.Measure([_files.Store.Root], cts.Token));
            if (!cts.IsCancellationRequested) _mine = mine.Bytes;
        }
        catch (OperationCanceledException) { }
        catch (FileStoreException ex) { Log.Warn($"files: {ex.Message} {ex.InnerException?.Message}"); }
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        _list.Choices = _files.Paste != null ? 1 : null;
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (_files.Paste is { } job && (input.Has(Act.Select) || input.Has(Act.Back) ||
            (input.Tap is { } tap && Raylib.CheckCollisionPointRec(tap, FileUi.TrayCancel))))
        {
            _files.Paste = null;
            App.Toast(S.FilesPasteCancelled(job.Move), sound: Sfx.Back);
            return;
        }
        if (input.Has(Act.Back)) Close();
        else if (activated >= 0) App.Push(new FileFolderScreen(_files, _files.Places[activated].Path));
    }

    public override void Draw()
    {
        for (int i = 0; i < _files.Places.Count; i++)
        {
            FilePlace place = _files.Places[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, right = r.X + r.Width - 16;
            bool off = _files.Paste != null && i > 0;
            Icons.Draw(place.Icon, r.X + 31, cy, off ? Theme.TextFaint : ink.Icon);
            Ui.Draw.TextMid(Fonts.BodyBold, place.Name, r.X + 64, cy, off ? Theme.TextFaint : ink.Text);
            if (!off) Icons.Draw(Icon.Chevron, right - 9, cy, ink.Faint);
            right -= 34;
            if (i == 0)
            {
                Ui.Draw.TextMidRight(Fonts.Body, _mine is { } mine ? S.Size(mine) : "…", right, cy, ink.Value);
                continue;
            }
            Color dim = off ? Theme.TextFaint : ink.Value;
            Icons.Draw(Icon.Lock, right - 11, cy, dim);
            Ui.Draw.TextMidRight(Fonts.Small, S.FilesReadOnly, right - 32, cy, dim);
        }
        if (_space is { Total: > 0 } space) DrawSpace(space);
        if (_files.Paste is { } job) FileUi.DrawTray(job.Move, S.FilesPasteWhere(job.Move, job.What));
    }

    private void DrawSpace(CardSpace space)
    {
        const float left = 52, width = 682, y = 338, h = 14;
        Ui.Draw.TextMid(Fonts.BodyBold, S.FilesFree(S.Size(space.Free)), left, 314, Theme.Text);
        Ui.Draw.TextMidRight(Fonts.Body, S.FilesOf(S.Size(space.Total)), left + width, 314, Theme.TextDim);

        long used = Math.Max(0, space.Total - space.Free), mine = Math.Min(used, _mine ?? 0);
        // What is there at all stays visible, however little it is.
        float Pixels(long bytes) => bytes == 0 ? 0 : MathF.Max(4, MathF.Round(width * bytes / space.Total));
        float mineW = Pixels(mine), usedW = MathF.Max(mineW, Pixels(used));
        var bar = new Rectangle(left, y, width, h);
        Ui.Draw.Panel(bar, h / 2, Theme.Raised);
        Part(0, mineW, Theme.Accent);
        Part(mineW + (mineW > 0 ? 2 : 0), usedW, Theme.TextFaint);

        if (_files.Paste != null) return;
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
