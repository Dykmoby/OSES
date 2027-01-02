using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Ui;

internal enum FileKind { Folder, Image, Music, Text, Archive, Other }

/// <summary>What the screens of the file manager draw alike.</summary>
internal static class FileUi
{
    public const float HeaderHeight = 34, RowHeight = 60;
    /// <summary>The strip that says what is being carried; its right part cancels.</summary>
    public static readonly Rectangle Tray = new(36, 368, 728, 48);
    public static readonly Rectangle TrayCancel = new(564, 368, 200, 48);

    public static FileKind KindOf(FileItem f) => f.IsFolder ? FileKind.Folder : KindOf(f.Name);

    public static FileKind KindOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" => FileKind.Image,
        // The last four are music too, though there is no decoder for them: the player says so.
        ".mp3" or ".ogg" or ".oga" or ".flac" or ".wav" or ".m4a" or ".aac" or ".opus" or ".wma" => FileKind.Music,
        ".txt" or ".md" or ".log" or ".json" or ".ini" or ".cfg" or ".conf" or ".csv" or ".xml" or ".yml" or ".yaml" or ".sh" or ".srt" => FileKind.Text,
        ".zip" or ".gz" or ".tgz" or ".tar" or ".xz" or ".zst" or ".bz2" or ".7z" or ".rar" => FileKind.Archive,
        _ => FileKind.Other,
    };

    public static Icon IconOf(FileKind kind) => kind switch
    {
        FileKind.Folder => Icon.Folder, FileKind.Image => Icon.FileImage, FileKind.Text => Icon.FileText,
        FileKind.Archive => Icon.FileZip, FileKind.Music => Icon.FileMusic, _ => Icon.File,
    };

    /// <summary>«картинка JPG».</summary>
    public static string TypeOf(FileItem f)
    {
        if (f.IsLink) return S.TypeLink;
        string type = KindOf(f) switch
        {
            FileKind.Folder => S.FilesFolder, FileKind.Image => S.TypeImage, FileKind.Text => S.TypeText,
            FileKind.Archive => S.TypeArchive, FileKind.Music => S.TypeMusic, _ => S.TypeFile,
        };
        string extension = Path.GetExtension(f.Name);
        return f.IsFolder || extension.Length is < 2 or > 6 ? type : $"{type} {extension[1..].ToUpperInvariant()}";
    }

    /// <summary>«12 окт, 14:20» in the time zone of <paramref name="now"/>; the year only when it is another one.</summary>
    public static string Date(DateTimeOffset time, DateTimeOffset now, bool withTime = true, bool withYear = false)
    {
        DateTimeOffset t = time.ToOffset(now.Offset);
        return $"{t.Day} {S.MonthsShort[t.Month - 1]}{(withYear || t.Year != now.Year ? $" {t.Year}" : "")}{(withTime ? $", {t:HH:mm}" : "")}";
    }

    /// <summary>The line under a name: size and date.</summary>
    public static string Details(FileItem f, DateTimeOffset now) =>
        f.IsFolder ? $"{S.FilesFolder} · {Date(f.Modified, now, withTime: false)}" : $"{S.Size(f.Size)} · {Date(f.Modified, now)}";

    /// <summary>A long name is cut in the middle: the extension and five letters before it stay.</summary>
    public static string FitName(UiFont f, string s, float maxWidth)
    {
        if (Draw.Width(f, s) <= maxWidth) return s;
        int dot = s.LastIndexOf('.'), extension = dot > 0 && s.Length - dot <= 6 ? s.Length - dot : 0;
        string tail = "…" + s[Math.Max(0, s.Length - extension - 5)..];
        int lo = 0, hi = Math.Max(0, s.Length - tail.Length);
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Draw.Width(f, s[..mid].TrimEnd() + tail) <= maxWidth) lo = mid; else hi = mid - 1;
        }
        return s[..lo].TrimEnd() + tail;
    }

    /// <summary>The whole name in lines; a name may have no spaces to break it at.</summary>
    public static List<string> WrapName(UiFont f, string s, float maxWidth)
    {
        var lines = new List<string>();
        while (s.Length > 0)
        {
            int n = s.Length;
            while (n > 1 && Draw.Width(f, s[..n]) > maxWidth) n--;
            if (n < s.Length && s.LastIndexOf(' ', n) is > 0 and var space && space > n / 2) n = space;
            lines.Add(s[..n].Trim());
            s = s[n..].TrimStart();
        }
        return lines;
    }

    /// <summary>
    /// How wide the letters of a text are, as <see cref="TextFile.Shown(char)"/> shows them. It touches the font only
    /// here, so the result can be used on any thread. A tab is four spaces.
    /// </summary>
    public static Func<char, float> LetterWidths(UiFont f)
    {
        Dictionary<char, float> widths = Fonts.TextChars.ToDictionary(c => c, c => Draw.Width(f, c.ToString()));
        float unknown = widths['?'], tab = 4 * widths[' '];
        return c => c == '\t' ? tab : char.IsLowSurrogate(c) ? 0 : widths.GetValueOrDefault(TextFile.Shown(c), unknown);
    }

    /// <summary>The line above a list: the path, whose beginning is cut, and something about the folder on the right.</summary>
    public static void Header(IReadOnlyList<string> path, string right, bool locked = false)
    {
        const float chevron = 24, left = 52;
        float cy = Theme.Content.Y + 13, edge = Theme.Content.X + Theme.Content.Width - 16;
        if (locked)
        {
            Icons.Draw(Icon.Lock, edge - 10, cy - 1, Theme.TextDim);
            edge -= 28;
        }
        edge -= Draw.TextMidRight(Fonts.Small, right, edge, cy, locked ? Theme.TextDim : Theme.TextFaint) + 24;

        int from = 0;
        float Total() => path.Skip(from).Sum(p => Draw.Width(Fonts.Small, p) + chevron) - chevron + (from > 0 ? Draw.Width(Fonts.Small, "…") + chevron : 0);
        while (from < path.Count - 1 && Total() > edge - left) from++;

        float x = left;
        if (from > 0) Part("…", last: false);
        for (int i = from; i < path.Count; i++) Part(path[i], i == path.Count - 1);

        void Part(string text, bool last)
        {
            x += Draw.TextMid(Fonts.Small, text, x, cy, last ? Theme.Text : Theme.TextDim, edge - x);
            if (last) return;
            Icons.Draw(Icon.Chevron, x + chevron / 2, cy, Theme.TextFaint);
            x += chevron;
        }
    }

    public static void DrawTray(bool move, string label)
    {
        Draw.Panel(Tray, 10, Theme.Accent);
        Draw.Panel(new Rectangle(Tray.X + 2, Tray.Y + 2, Tray.Width - 4, Tray.Height - 4), 8, Theme.Ink);
        float cy = Tray.Y + Tray.Height / 2, right = Tray.X + Tray.Width - 14;
        Icons.Draw(move ? Icon.Move : Icon.Copy, Tray.X + 31, cy, Theme.Accent);
        Glyph select = Input.GamepadLayout.Shown(Glyph.Select);
        right -= Draw.TextMidRight(Fonts.SmallBold, S.FilesAbort, right, cy, Theme.Text) + 9 + Draw.GlyphWidth(select);
        Draw.ButtonGlyph(select, right, cy);
        right -= 16;
        Raylib.DrawRectangle((int)right, (int)Tray.Y + 10, 1, (int)Tray.Height - 20, Theme.Palette.ScrollThumb);
        Draw.TextMid(Fonts.SmallBold, label, Tray.X + 64, cy, Theme.Text, right - 16 - Tray.X - 64);
    }
}
