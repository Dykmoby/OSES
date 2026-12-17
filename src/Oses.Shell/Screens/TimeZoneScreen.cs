using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>Two levels: regions (Russia first, with Russian names), then the zones of a region with UTC offsets.</summary>
internal sealed class TimeZoneScreen : Screen
{
    private sealed record Zone(string Id, string Name);
    private sealed record Group(string Name, List<Zone> Zones);

    private const float HeaderH = 40;
    private readonly ListView _list = new(new Rectangle(Theme.Margin, Theme.ContentTop + HeaderH, Theme.Width - 2 * Theme.Margin,
        Theme.ContentBottom - Theme.ContentTop - HeaderH), 46);
    private string? _current;
    private List<Group> _groups = [];
    private Group? _open;
    private int _groupSelected;
    private bool _loading = true;
    private string? _error;
    private readonly Dictionary<string, string> _offsets = new();

    /// <summary>Russia has no DST since 2014: fixed offsets, used when TimeZoneInfo cannot resolve the id (Windows).</summary>
    private static readonly Dictionary<string, int> RussiaOffsets = new()
    {
        ["Europe/Kaliningrad"] = 2, ["Europe/Moscow"] = 3, ["Europe/Samara"] = 4, ["Europe/Volgograd"] = 3,
        ["Asia/Yekaterinburg"] = 5, ["Asia/Omsk"] = 6, ["Asia/Novosibirsk"] = 7, ["Asia/Barnaul"] = 7, ["Asia/Tomsk"] = 7,
        ["Asia/Novokuznetsk"] = 7, ["Asia/Krasnoyarsk"] = 7, ["Asia/Irkutsk"] = 8, ["Asia/Chita"] = 9, ["Asia/Yakutsk"] = 9,
        ["Asia/Vladivostok"] = 10, ["Asia/Sakhalin"] = 11, ["Asia/Magadan"] = 11, ["Asia/Kamchatka"] = 12,
    };

    public TimeZoneScreen(string? current) => _current = current;

    public override string Title => _open == null ? S.TzTitle : $"{S.TzTitle}: {_open.Name}";
    public override bool Animating => _loading;

    public override IReadOnlyList<Hint> Hints => [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back)];

    public override void OnOpen() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        _current ??= await App.Sys.GetTimeZoneAsync();
        var (zones, error) = await App.Sys.ListTimeZonesAsync();
        _loading = false;
        if (zones == null) { _error = error; App.Invalidate(); return; }

        var set = new HashSet<string>(zones, StringComparer.Ordinal);
        var groups = new List<Group>
        {
            new(S.TzRussia, S.TzRussiaZones.Where(z => set.Contains(z.Id)).Select(z => new Zone(z.Id, z.Name)).ToList()),
        };
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string prefix, string name) in S.TzRegions)
        {
            List<Zone> list = zones.Where(z => z.StartsWith(prefix + "/", StringComparison.Ordinal))
                .Select(z => new Zone(z, z[(prefix.Length + 1)..].Replace('_', ' ').Replace("/", " / ")))
                .OrderBy(z => z.Name, StringComparer.Ordinal).ToList();
            foreach (Zone z in list) used.Add(z.Id);
            if (list.Count > 0) groups.Add(new Group(name, list));
        }
        List<Zone> other = zones.Where(z => !used.Contains(z)).Select(z => new Zone(z, z.Replace('_', ' '))).ToList();
        if (other.Count > 0) groups.Add(new Group(S.TzOther, other));
        _groups = groups;
        _list.Count = _groups.Count;
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back))
        {
            if (_open != null)
            {
                _open = null;
                _list.Count = _groups.Count;
                _list.Selected = _groupSelected;
                _list.Scroll = 0;
                _list.EnsureVisible();
                App.Invalidate();
            }
            else Close();
            return;
        }
        if (activated < 0) return;

        if (_open == null)
        {
            _groupSelected = activated;
            _open = _groups[activated];
            _list.Count = _open.Zones.Count;
            int cur = _open.Zones.FindIndex(z => z.Id == _current);
            _list.Selected = Math.Max(0, cur);
            _list.Scroll = 0;
            _list.EnsureVisible();
            App.Invalidate();
        }
        else
        {
            _ = SetAsync(_open.Zones[activated]);
        }
    }

    private async Task SetAsync(Zone z)
    {
        var busy = new BusyOverlay(S.PleaseWait);
        App.Push(busy);
        CommandResult r = await App.Sys.SetTimeZoneAsync(z.Id);
        App.Pop(busy);
        if (!r.Ok)
        {
            App.Push(Dialog.Message(S.Error, S.TzSetFailed(r.Error!)));
            return;
        }
        _current = z.Id;
        App.Status.Refresh();
        App.Toast(S.TzSet(z.Name));
        Close();
    }

    private string Offset(string id)
    {
        if (_offsets.TryGetValue(id, out string? s)) return s;
        TimeSpan? off = null;
        try { off = TimeZoneInfo.FindSystemTimeZoneById(id).GetUtcOffset(DateTime.UtcNow); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        if (off == null && RussiaOffsets.TryGetValue(id, out int h)) off = TimeSpan.FromHours(h);
        s = off is { } o
            ? o == TimeSpan.Zero ? "UTC" : $"UTC{(o < TimeSpan.Zero ? "−" : "+")}{Math.Abs(o.Hours)}{(o.Minutes != 0 ? $":{Math.Abs(o.Minutes):00}" : "")}"
            : "";
        _offsets[id] = s;
        return s;
    }

    public override void Draw()
    {
        float hy = Theme.ContentTop + 4;
        string cur = _current == null ? "" : $"{S.TzCurrent}: {DisplayName(_current)}";
        Ui.Draw.TextFit(Fonts.Body, cur, Theme.Margin + 4, hy + 4, 700, Theme.TextDim);

        if (_loading)
        {
            Ui.Draw.Spinner(Theme.Width / 2f, 240, 18, App.Now, Theme.Accent);
            return;
        }
        if (_error != null)
        {
            Ui.Draw.Paragraph(Fonts.Body, _error, Theme.Margin + 40, 200, Theme.Width - 2 * Theme.Margin - 80, Theme.Danger, center: true);
            return;
        }

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Rectangle r = _list.RowRect(i);
            var row = new Rectangle(r.X, r.Y + 2, r.Width - 12, r.Height - 4);
            bool sel = i == _list.Selected;
            Ui.Draw.Panel(row, 8, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(row, 8, 2, Theme.Accent);
            float ty = row.Y + (row.Height - Fonts.Body.Size) / 2 - 1;

            if (_open == null)
            {
                Group g = _groups[i];
                Ui.Draw.Text(Fonts.Body, g.Name, row.X + 16, ty, Theme.Text);
                Ui.Draw.Chevron(row.X + row.Width - 20, row.Y + row.Height / 2, 14, Theme.TextDim);
                Ui.Draw.TextRight(Fonts.Small, g.Zones.Count.ToString(), row.X + row.Width - 40, ty + 2, Theme.TextFaint);
                if (g.Zones.Any(z => z.Id == _current))
                    Ui.Draw.CheckMark(row.X + row.Width - 90, row.Y + row.Height / 2, 16, Theme.Success);
            }
            else
            {
                Zone z = _open.Zones[i];
                bool isCurrent = z.Id == _current;
                float right = row.X + row.Width - 16;
                string off = Offset(z.Id);
                Ui.Draw.TextRight(Fonts.Body, off, right, ty, Theme.TextDim);
                right -= 110;
                if (isCurrent) Ui.Draw.CheckMark(right, row.Y + row.Height / 2, 16, Theme.Success);
                Ui.Draw.TextFit(Fonts.Body, z.Name, row.X + 16, ty, right - row.X - 40, Theme.Text);
            }
        }
        _list.EndClip();
    }

    private static string DisplayName(string id)
    {
        foreach ((string zid, string name) in S.TzRussiaZones)
            if (zid == id) return $"{name} ({id})";
        return id.Replace('_', ' ');
    }
}
