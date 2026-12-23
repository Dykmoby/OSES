using System.Text.Json.Nodes;
using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

internal sealed class SettingsScreen : Screen
{
    private enum Item { Wifi, TimeZone, DateTime, Volume, Screensaver, Gamepad, Updates, About, PowerOff }
    private static readonly Item[] Items = Enum.GetValues<Item>();

    private readonly MainScreen _main;
    private readonly ListView _list = new(new Rectangle(Theme.Margin, Theme.ContentTop + 8, Theme.Width - 2 * Theme.Margin, 8 * 46), 46) { Count = Items.Length };

    private string? _zone;
    private bool? _ntpSynced;
    private VolumeInfo? _volume;
    private bool _volumeLoaded;
    private int _volumeTarget = -1;
    private bool _volumeApplying;
    private string _saver = ScreensaverConfig.Load();

    public SettingsScreen(MainScreen main) => _main = main;

    public override void OnOpen() => _ = LoadAsync();

    public override string Title => S.Settings;

    public override IReadOnlyList<Hint> Hints =>
        Items[_list.Selected] == Item.Volume && _volume != null
            ? [new(Glyph.DPad, S.HintLouder, Act.Right), new(Glyph.Circle, S.Back, Act.Back)]
            : [new(Glyph.Cross, S.Select, Act.Confirm), new(Glyph.Circle, S.Back, Act.Back)];

    private async Task LoadAsync()
    {
        _zone = await App.Sys.GetTimeZoneAsync();
        _ntpSynced = await App.Sys.IsNtpSynchronizedAsync();
        _volume = await App.Sys.GetVolumeAsync();
        _volumeLoaded = true;
        App.Invalidate();
    }

    public override void OnResume()
    {
        _saver = ScreensaverConfig.Load();
        _ = LoadAsync();
    }

    public override void Update(InputFrame input)
    {
        if (Items[_list.Selected] == Item.Volume && _volume != null)
        {
            int delta = 0;
            foreach (Act a in input.Actions)
                if (a == Act.Left) delta -= 5; else if (a == Act.Right) delta += 5;
            if (delta != 0) SetVolume(Math.Clamp((_volumeTarget >= 0 ? _volumeTarget : _volume.Percent) + delta, 0, 100));
        }

        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back) || input.Has(Act.Menu)) { Close(); return; }
        if (activated < 0) return;

        switch (Items[activated])
        {
            case Item.Wifi: App.Push(new WifiScreen()); break;
            case Item.TimeZone: App.Push(new TimeZoneScreen(_zone)); break;
            case Item.DateTime:
                if (_ntpSynced == true) App.Push(Dialog.Message(S.DtTitle, S.DtSyncedText));
                else App.Push(new DateTimeScreen());
                break;
            case Item.Volume:
                if (_volume == null && _volumeLoaded) App.Push(Dialog.Message(S.VolumeHardwareTitle, S.VolumeHardwareText));
                break;
            case Item.Screensaver: App.Push(new ScreensaverScreen()); break;
            case Item.Gamepad: App.Push(new GamepadScreen()); break;
            case Item.Updates: App.Push(new UpdatesScreen(_main)); break;
            case Item.About: App.Push(new AboutScreen()); break;
            case Item.PowerOff:
                App.Push(Dialog.Confirm(S.PowerOffTitle, S.PowerOffText, S.PowerOffConfirm, () => _ = PowerOffAsync(), danger: true));
                break;
        }
    }

    private void SetVolume(int percent)
    {
        _volumeTarget = percent;
        App.Invalidate();
        if (!_volumeApplying) _ = ApplyVolumeAsync();
    }

    /// <summary>Applies the latest requested volume; repeated presses while amixer runs are coalesced.</summary>
    private async Task ApplyVolumeAsync()
    {
        _volumeApplying = true;
        try
        {
            while (_volume != null && _volumeTarget >= 0 && _volumeTarget != _volume.Percent)
            {
                int target = _volumeTarget;
                CommandResult r = await App.Sys.SetVolumeAsync(_volume.Control, target);
                if (!r.Ok) { App.Toast(r.Error!); break; }
                _volume = _volume with { Percent = target };
            }
        }
        finally
        {
            _volumeApplying = false;
        }
    }

    public override void OnClose()
    {
        if (_volume != null && _volumeTarget >= 0)
            RunFiles.SetSystemConfigValue("volume", JsonValue.Create(_volumeTarget));
    }

    private async Task PowerOffAsync()
    {
        var busy = new BusyOverlay(S.PoweringOff);
        App.Push(busy);
        CommandResult r = await App.Sys.PowerOffAsync();
        if (r.Ok)
        {
            App.Exit(App.ExitPoweredOff);
            return;
        }
        App.Pop(busy);
        App.Push(Dialog.Message(S.Error, S.PowerOffFailed(r.Error!)));
    }

    public override void Draw()
    {
        var st = App.Status.Current;
        _list.BeginClip();
        for (int i = 0; i < Items.Length; i++)
        {
            Rectangle r = _list.RowRect(i);
            bool sel = i == _list.Selected;
            var row = new Rectangle(r.X, r.Y + 3, r.Width, r.Height - 6);
            Ui.Draw.Panel(row, 10, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(row, 10, 2, Theme.Accent);

            Item item = Items[i];
            string label = item switch
            {
                Item.Wifi => S.Wifi, Item.TimeZone => S.TimeZone, Item.DateTime => S.DateTime, Item.Volume => S.Volume,
                Item.Screensaver => S.Screensaver, Item.Gamepad => S.Gamepad,
                Item.Updates => S.Updates, Item.About => S.About, _ => S.PowerOff,
            };
            Color labelColor = item == Item.PowerOff ? Theme.Danger : Theme.Text;
            float ty = row.Y + (row.Height - Fonts.Body.Size) / 2 - 1;
            Ui.Draw.Text(Fonts.Body, label, row.X + 18, ty, labelColor);

            float right = row.X + row.Width - 18;
            if (item is Item.Wifi or Item.TimeZone or Item.DateTime or Item.Screensaver or Item.Gamepad or Item.Updates or Item.About)
            {
                Ui.Draw.Chevron(right - 4, row.Y + row.Height / 2, 14, Theme.TextDim);
                right -= 24;
            }

            string? value = item switch
            {
                Item.Wifi => st.Wifi.State == "connected" ? st.Wifi.Ssid : st.Wifi.State == "disconnected" ? S.WifiOff : S.WifiUnavailable,
                Item.TimeZone => _zone ?? st.TimeZone ?? S.Loading,
                Item.DateTime => FormatDate(st.Time) + (_ntpSynced == true ? $" · {S.DateTimeSynced}" : ""),
                Item.Volume => !_volumeLoaded ? S.Loading : _volume == null ? S.VolumeHardware : null,
                Item.Screensaver => S.SaverNameShort(_saver),
                Item.Gamepad => GamepadLayout.Remap.IsDefault ? S.GamepadAsPrinted : S.GamepadChangedShort,
                _ => null,
            };
            if (value != null)
                Ui.Draw.TextRight(Fonts.Body, Ui.Draw.Ellipsize(Fonts.Body, value, 380), right, ty, Theme.TextDim);

            if (item == Item.Volume && _volume != null)
            {
                int pct = _volumeTarget >= 0 ? _volumeTarget : _volume.Percent;
                string p = $"{pct}%";
                Ui.Draw.TextRight(Fonts.Body, p, right, ty, Theme.Text);
                float barRight = right - Ui.Draw.Width(Fonts.Body, "100%") - 16;
                Ui.Draw.ProgressBar(new Rectangle(barRight - 260, row.Y + row.Height / 2 - 5, 260, 10), pct / 100f, Theme.Accent);
            }
        }
        _list.EndClip();
    }

    internal static string FormatDate(DateTimeOffset t) =>
        $"{t.Day} {S.MonthsGenitive[t.Month - 1]} {t.Year}, {t:HH:mm}";
}
