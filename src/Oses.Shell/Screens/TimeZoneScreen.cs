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

    private const float HeaderH = 34;
    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight);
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

    public override string Title => _open == null ? S.TzTitle : _open.Name;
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
                Sounds.Play(Sfx.Back);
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
            Sounds.Play(Sfx.Confirm);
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
            App.Push(Dialog.Failure(S.TzSetFailed(r.Error!)));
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
        Rectangle area = Theme.Content;
        if (_current != null)
            Ui.Draw.TextMid(Fonts.Small, $"{S.TzCurrent}: {DisplayName(_current)}", area.X + 16, area.Y + 13, Theme.TextDim, area.Width - 32);

        if (_loading)
        {
            Ui.Draw.Spinner(Theme.Width / 2f, 240, 18, App.Now, Theme.Accent);
            return;
        }
        if (_error != null)
        {
            Ui.Draw.Paragraph(Fonts.Small, _error, area.X + 40, 200, area.Width - 80, Theme.Danger, center: true);
            return;
        }

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, x = r.X + 16, right = r.X + r.Width - 16;
            string name;
            bool current;
            if (_open == null)
            {
                Group g = _groups[i];
                name = g.Name;
                current = g.Zones.Any(z => z.Id == _current);
                Icons.Draw(Icon.Chevron, right - 9, cy, ink.Faint);
                right -= 34;
                Ui.Draw.TextMidRight(Fonts.Body, g.Zones.Count.ToString(), right, cy, ink.Value);
                right -= 62;
            }
            else
            {
                Zone z = _open.Zones[i];
                name = z.Name;
                current = z.Id == _current;
                Ui.Draw.TextMidRight(Fonts.Body, Offset(z.Id), right, cy, ink.Value);
                right -= 124;
            }
            if (current) Icons.Draw(Icon.Check, right - 12, cy, ink.Icon);
            Ui.Draw.TextMid(Fonts.BodyBold, name, x, cy, ink.Text, right - 34 - x);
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
