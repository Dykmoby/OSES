using System.Text.Json.Nodes;
using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

internal sealed class SettingsScreen : Screen
{
    private enum Item { Wifi, Bluetooth, TimeZone, DateTime, Volume, Palette, Screensaver, Gamepad, Saves, Updates, About, PowerOff }
    private static readonly Item[] Items = Enum.GetValues<Item>();

    private readonly MainScreen _main;
    private readonly ListView _list = new(Theme.ListArea(), Theme.RowHeight) { Count = Items.Length };

    private string? _zone;
    private bool? _ntpSynced;
    private string? _pad;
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
        _pad = (await App.Sys.ListBluetoothPadsAsync()).Pads?.FirstOrDefault(p => p.Connected)?.Name;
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
            case Item.Bluetooth: App.Push(new BluetoothScreen()); break;
            case Item.TimeZone: App.Push(new TimeZoneScreen(_zone)); break;
            case Item.DateTime:
                if (_ntpSynced == true) App.Push(Dialog.Message(S.DtTitle, S.DtSyncedText));
                else App.Push(new DateTimeScreen());
                break;
            case Item.Volume:
                if (_volume == null && _volumeLoaded) App.Push(Dialog.Message(S.VolumeHardwareTitle, S.VolumeHardwareText));
                break;
            case Item.Palette: App.Push(new PaletteScreen()); break;
            case Item.Screensaver: App.Push(new ScreensaverScreen()); break;
            case Item.Gamepad: App.Push(new GamepadScreen()); break;
            case Item.Saves: App.Push(BackupGamesScreen.Open()); break;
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
                if (!r.Ok) { App.Toast(r.Error!, sound: Sfx.Error); break; }
                _volume = _volume with { Percent = target };
                Sounds.Play(Sfx.Move); // at the new volume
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
        App.Push(Dialog.Failure(S.PowerOffFailed(r.Error!)));
    }

    public override void Draw()
    {
        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++) DrawRow(i);
        _list.EndClip();
    }

    private void DrawRow(int i)
    {
        var st = App.Status.Current;
        Item item = Items[i];
        (string label, Icon icon) = item switch
        {
            Item.Wifi => (S.Wifi, Icon.Wifi), Item.Bluetooth => (S.Bluetooth, Icon.Bluetooth), Item.TimeZone => (S.TimeZone, Icon.Zone), Item.DateTime => (S.DateTime, Icon.Clock),
            Item.Volume => (S.Volume, Icon.Volume), Item.Palette => (S.Palette, Icon.Palette), Item.Screensaver => (S.Screensaver, Icon.Saver),
            Item.Gamepad => (S.Gamepad, Icon.Pad), Item.Saves => (S.Saves, Icon.Saves),
            Item.Updates => (S.Updates, Icon.Update), Item.About => (S.About, Icon.About),
            _ => (S.PowerOff, Icon.Power),
        };
        Rectangle r = _list.RowRect(i);
        RowInk ink = Ui.Draw.Row(_list, i);
        float cy = r.Y + r.Height / 2;
        bool power = item == Item.PowerOff;
        Icons.Draw(icon, r.X + 31, cy, power ? ink.Status(Theme.Danger) : ink.Icon);
        float left = r.X + 64 + Ui.Draw.TextMid(Fonts.BodyBold, label, r.X + 64, cy, power ? ink.Status(Theme.Danger) : ink.Text) + 24;

        float right = r.X + r.Width - 16;
        if (item is not (Item.Volume or Item.PowerOff))
        {
            Icons.Draw(Icon.Chevron, right - 9, cy, ink.Faint);
            right -= 34;
        }

        string? value = item switch
        {
            Item.Wifi => st.Wifi.State == "connected" ? st.Wifi.Ssid : st.Wifi.State == "disconnected" ? S.WifiOff : S.WifiUnavailable,
            Item.Bluetooth => !App.Sys.IsBluetoothOn ? S.BtOff : _pad ?? S.BtOn,
            Item.TimeZone => S.TzShortName(_zone ?? st.TimeZone) ?? S.Loading,
            Item.DateTime => FormatDateShort(st.Time),
            Item.Volume => !_volumeLoaded ? S.Loading : _volume == null ? S.VolumeHardware : null,
            Item.Palette => S.PaletteName(Theme.Palette.Id),
            Item.Screensaver => S.SaverNameShort(_saver),
            Item.Gamepad => GamepadLayout.Remap.IsDefault ? S.GamepadAsPrinted : S.GamepadChangedShort,
            _ => null,
        };
        if (value != null)
            Ui.Draw.TextMidRight(Fonts.Body, value, right, cy, ink.Value, right - left);

        if (item == Item.Volume && _volume != null)
        {
            int pct = _volumeTarget >= 0 ? _volumeTarget : _volume.Percent;
            Ui.Draw.TextMidRight(Fonts.Body, $"{pct}%", right, cy, ink.Value);
            float barRight = right - Ui.Draw.Width(Fonts.Body, "100%") - 18;
            Ui.Draw.ProgressBar(new Rectangle(barRight - 260, cy - 6, 260, 12), pct / 100f, ink.Icon,
                ink.Selected ? Raylib.Fade(Theme.OnAccent, 0.25f) : Theme.Raised);
        }
    }

    internal static string FormatDateShort(DateTimeOffset t) => $"{t.Day} {S.MonthsShort[t.Month - 1]}, {t:HH:mm}";
}
