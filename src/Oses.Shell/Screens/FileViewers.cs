using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Pictures of a folder, one at a time. ✕ or a tap hides everything but the picture, ←→ or a swipe goes on.</summary>
internal sealed class FileImageScreen : Screen
{
    private const float BarHeight = 48;
    /// <summary>A decoder takes much memory: two must not work at once.</summary>
    private static readonly SemaphoreSlim Decoder = new(1);

    private readonly FileFolderScreen _folder;
    private readonly IReadOnlyList<FileItem> _images;
    private int _index;
    private Texture2D _texture;
    private string? _error;
    private bool _loading, _full, _swiped;
    private int _revision;

    public FileImageScreen(FileFolderScreen folder, IReadOnlyList<FileItem> images, int index) => (_folder, _images, _index) = (folder, images, index);

    public override bool HasPanel => false;
    public override bool HasStatusBar => false;
    public override bool Animating => _loading;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            if (_full) return [];
            var hints = new List<Hint> { new(Glyph.Cross, S.ViewFull, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back), new(Glyph.Triangle, S.FilesActions, Act.Triangle) };
            if (_images.Count > 1) hints.Add(new(Glyph.DPad, S.ViewTurn, Act.Right));
            return hints;
        }
    }

    public override void OnOpen() => _ = LoadAsync();

    public override void OnClose()
    {
        _revision++;
        Unload();
    }

    private void Unload()
    {
        if (_texture.Id != 0) Raylib.UnloadTexture(_texture);
        _texture = default;
    }

    private async Task LoadAsync()
    {
        int id = ++_revision;
        string path = _images[_index].Path;
        _loading = true;
        _error = null;
        Image? image = null;
        string? error = null;
        await Decoder.WaitAsync();
        try
        {
            if (id == _revision) (image, error) = await Task.Run(() => Decode(path));
        }
        finally { Decoder.Release(); }
        if (id != _revision)
        {
            if (image is { } stale) Raylib.UnloadImage(stale);
            return;
        }
        _loading = false;
        _error = error;
        Unload();
        if (image is { } ready)
        {
            _texture = Raylib.LoadTextureFromImage(ready);
            Raylib.UnloadImage(ready);
            Raylib.SetTextureWrap(_texture, TextureWrap.Clamp);
        }
        App.Invalidate();
    }

    /// <summary>The picture turned as it should be and not larger than the screen.</summary>
    private static (Image?, string?) Decode(string path)
    {
        if (ImageHeader.Read(path) is not { } header) return (null, S.ViewFailed);
        if (header.DecodeBytes > AvailableMemory() * 0.7) return (null, S.ViewTooBig);
        Image image;
        try { image = Raylib.LoadImageFromMemory(header.Format, File.ReadAllBytes(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"picture {path}: {ex.Message}");
            return (null, S.ViewFailed);
        }
        if (image.Width == 0) return (null, S.ViewFailed);
        float k = MathF.Min((float)Theme.Width / header.Width, (float)Theme.Height / header.Height);
        if (k < 1) Raylib.ImageResize(ref image, Math.Max(1, (int)MathF.Round(image.Width * k)), Math.Max(1, (int)MathF.Round(image.Height * k)));
        int turn = header.Orientation;
        if (turn is 2 or 4 or 5 or 7) Raylib.ImageFlipHorizontal(ref image);
        if (turn is 3 or 4) Raylib.ImageFlipHorizontal(ref image);
        if (turn is 3 or 4) Raylib.ImageFlipVertical(ref image);
        if (turn is 6 or 7) Raylib.ImageRotateCW(ref image);
        if (turn is 5 or 8) Raylib.ImageRotateCCW(ref image);
        return (image, null);
    }

    private static long AvailableMemory()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/meminfo"))
                if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    return long.Parse(line[13..].Replace("kB", "").Trim()) * 1024;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        return 1L << 30;
    }

    private void Turn(int delta)
    {
        int next = Math.Clamp(_index + delta, 0, _images.Count - 1);
        if (next == _index) return;
        _index = next;
        Sounds.Play(Sfx.Move);
        _folder.SelectItem(_images[_index]);
        _ = LoadAsync();
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        if (!input.PointerDown) _swiped = false;
        else if (!_swiped && MathF.Abs(input.Swipe.X) > 60 && MathF.Abs(input.Swipe.X) > MathF.Abs(input.Swipe.Y))
        {
            _swiped = true;
            Turn(input.Swipe.X < 0 ? 1 : -1);
        }
        if (input.Has(Act.Back)) Close();
        else if (input.Has(Act.Triangle)) _folder.OpenMenu(_images[_index], this);
        else if (input.Has(Act.Left)) Turn(-1);
        else if (input.Has(Act.Right)) Turn(1);
        else if (input.Has(Act.Confirm) || input.Tap != null)
        {
            _full = !_full;
            Sounds.Play(Sfx.Move);
            App.Invalidate();
        }
    }

    public override void Draw()
    {
        int height = _full ? Theme.Height : Theme.BodyHeight;
        Raylib.DrawRectangle(0, 0, Theme.Width, Theme.Height, Theme.Ink);
        if (_loading) Ui.Draw.Spinner(Theme.Width / 2f, height / 2f, 18, App.Now, Theme.Accent);
        else if (_error != null) Ui.Draw.Paragraph(Fonts.Body, _error, 120, height / 2f - 13, Theme.Width - 240, Theme.TextDim, center: true);
        else if (_texture.Id != 0)
        {
            float k = MathF.Min((float)Theme.Width / _texture.Width, (float)height / _texture.Height);
            if (k >= 2) k = MathF.Floor(k); // a small one, maybe pixel art: whole square pixels
            Raylib.SetTextureFilter(_texture, k >= 2 ? TextureFilter.Point : TextureFilter.Bilinear);
            float w = MathF.Round(_texture.Width * k), h = MathF.Round(_texture.Height * k);
            Raylib.DrawTexturePro(_texture, new Rectangle(0, 0, _texture.Width, _texture.Height),
                new Rectangle(MathF.Round((Theme.Width - w) / 2), MathF.Round((height - h) / 2), w, h), default, 0, Color.White);
        }
        if (_full) return;
        Raylib.DrawRectangle(0, 0, Theme.Width, (int)BarHeight, Theme.Dim);
        float right = Ui.Draw.TextMidRight(Fonts.SmallBold, S.ViewNumber(_index + 1, _images.Count), Theme.Width - Theme.Margin, BarHeight / 2, Theme.OnDanger);
        Ui.Draw.TextMid(Fonts.SmallBold, FileUi.FitName(Fonts.SmallBold, _images[_index].Name, Theme.Width - 2 * Theme.Margin - right - 30), Theme.Margin, BarHeight / 2, Theme.OnDanger);
    }
}

/// <summary>The beginning of a text file (<see cref="TextFile.MaxBytes"/>). ✕ opens the editor where the file can be changed.</summary>
internal sealed class FileTextScreen : Screen
{
    private const float LineHeight = 30, TextWidth = 682, TopPadding = 12;
    private static readonly Rectangle Area = Theme.ListArea(FileUi.HeaderHeight);

    private readonly FileFolderScreen _folder;
    private readonly IReadOnlyList<string> _path;
    private FileItem _item;
    private List<string>? _lines;
    /// <summary>Says after the text that the file goes on.</summary>
    private List<string> _cut = [];
    private float _scroll;

    public FileTextScreen(FileFolderScreen folder, FileItem item, IReadOnlyList<string> path) => (_folder, _item, _path) = (folder, item, path);

    public override string Title => _item.Name;

    private bool CanEdit => _lines != null && _cut.Count == 0 && _folder.CanEdit(_item);

    public override IReadOnlyList<Hint> Hints => CanEdit ?
    [
        new(Glyph.Cross, S.FilesEdit, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back),
        new(Glyph.Triangle, S.FilesActions, Act.Triangle), new(Glyph.R1, S.ViewPage, Act.R1),
    ] :
    [
        new(Glyph.DPad, S.ViewScroll, Act.Down), new(Glyph.R1, S.ViewPage, Act.R1),
        new(Glyph.Circle, S.Back, Act.Back), new(Glyph.Triangle, S.FilesActions, Act.Triangle),
    ];

    private float ContentHeight => TopPadding + ((_lines?.Count ?? 0) + _cut.Count) * LineHeight + 10;

    public override void OnOpen() => _ = LoadAsync();

    public override void OnResume()
    {
        var now = new FileInfo(_item.Path); // maybe the editor has changed it
        if (!now.Exists || now.Length != _item.Size || now.LastWriteTime != _item.Modified) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        // Measured here: the fonts belong to this thread. A whole book measured word by word would take seconds.
        Dictionary<char, float> widths = Fonts.TextChars.ToDictionary(c => c, c => Ui.Draw.Width(Fonts.Small, c.ToString()));
        try
        {
            (_lines, bool cut, _item) = await Task.Run(() =>
            {
                TextFile file = TextFile.Read(_item.Path);
                var info = new FileInfo(_item.Path);
                return (Wrap(file.Text, widths), file.IsCut, _item with { Size = info.Length, Modified = info.LastWriteTime });
            });
            _cut = cut ? Ui.Draw.Wrap(Fonts.Small, S.ViewCut, TextWidth) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"text {_item.Path}: {ex.Message}");
            Close();
            App.Push(Dialog.Failure(ex.Message));
            return;
        }
        App.Invalidate();
    }

    private static List<string> Wrap(string text, Dictionary<char, float> widths)
    {
        var lines = new List<string>();
        float unknown = widths['?'];
        foreach (string paragraph in text.TrimEnd().Split('\n'))
        {
            int start = 0, space = -1;
            float width = 0, atSpace = 0;
            for (int i = 0; i < paragraph.Length; i++)
            {
                float w = widths.GetValueOrDefault(paragraph[i], unknown);
                if (width + w > TextWidth && i > start)
                {
                    bool atWord = space > start;
                    int end = atWord ? space : i;
                    lines.Add(paragraph[start..end]);
                    start = atWord ? space + 1 : i;
                    width = atWord ? width - atSpace : 0;
                    space = -1;
                }
                width += w;
                if (paragraph[i] == ' ') (space, atSpace) = (i, width);
            }
            lines.Add(paragraph[start..]);
        }
        return lines is [""] ? [] : lines;
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle)) { _folder.OpenMenu(_item, this); return; }
        if (input.Has(Act.Confirm) && CanEdit) { _ = _folder.EditAsync(_item); return; }
        float before = _scroll, page = MathF.Floor(Area.Height / LineHeight - 1) * LineHeight;
        foreach (Act a in input.Actions)
            _scroll += a switch { Act.Up => -2 * LineHeight, Act.Down => 2 * LineHeight, Act.L1 => -page, Act.R1 => page, _ => 0 };
        _scroll = Math.Clamp(_scroll - input.DragY, 0, MathF.Max(0, ContentHeight - Area.Height));
        if (_scroll != before) App.Invalidate();
    }

    public override void Draw()
    {
        FileUi.Header(_path, FileUi.Details(_item, App.Status.Current.Time));
        Raylib.DrawRectangle((int)Area.X, (int)Area.Y, (int)Area.Width, 1, Theme.Separator);
        if (_lines is not { } lines) return;
        if (lines.Count == 0)
        {
            Ui.Draw.TextCentered(Fonts.Body, S.ViewEmpty, new Rectangle(36, 226, 728, 36), Theme.TextDim);
            return;
        }
        Raylib.BeginScissorMode((int)Area.X, (int)Area.Y + 1, (int)Area.Width, (int)Area.Height - 1);
        float top = Area.Y + TopPadding - _scroll;
        int first = Math.Max(0, (int)((_scroll - TopPadding) / LineHeight));
        int last = Math.Min(lines.Count - 1, (int)((_scroll + Area.Height) / LineHeight));
        for (int i = first; i <= last; i++) Ui.Draw.Text(Fonts.Small, lines[i], 52, top + i * LineHeight, Theme.Text);
        for (int i = 0; i < _cut.Count; i++) Ui.Draw.Text(Fonts.Small, _cut[i], 52, top + (lines.Count + i) * LineHeight, Theme.TextDim);
        Raylib.EndScissorMode();
        Ui.Draw.ScrollBar(new Rectangle(Area.X + Area.Width + 8, Area.Y + 2, 6, Area.Height - 14), ContentHeight, Area.Height, _scroll);
    }
}
