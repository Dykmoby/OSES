using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// The Bluetooth switch and the gamepads: ✕ connects a found one or switches a connected one off, □ forgets,
/// △ searches. The search also starts by itself when nothing is connected.
/// </summary>
internal sealed class BluetoothScreen : Screen
{
    private const float HeaderH = 34;
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(60);
    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight) { Count = 1 };
    private IReadOnlyList<BluetoothPad> _pads = [];
    private bool _on;
    private bool _busy;
    private bool _closed;
    private IDisposable? _search;
    private double _searchUntil;
    private string? _error;

    public override void OnOpen()
    {
        _on = App.Sys.IsBluetoothOn;
        _ = WatchAsync();
    }

    public override void OnClose()
    {
        _closed = true;
        StopSearch();
    }

    public override string Title => S.Bluetooth;
    public override bool Animating => _search != null;
    public override bool HoldsScreensaver => _search != null; // the user's hands are on the new gamepad

    private BluetoothPad? Selected => _list.Selected > 0 && _list.Selected <= _pads.Count ? _pads[_list.Selected - 1] : null;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            BluetoothPad? pad = Selected;
            var h = new List<Hint>
            {
                new(Glyph.Cross, pad == null ? (_on ? S.BtTurnOff : S.BtTurnOn) : pad.Connected ? S.BtDisconnect : S.BtConnect, Act.Confirm),
            };
            if (pad is { Paired: true }) h.Add(new(Glyph.Square, S.WifiForget, Act.Square));
            if (_on && _search == null) h.Add(new(Glyph.Triangle, S.BtSearch, Act.Triangle));
            h.Add(new(Glyph.Circle, S.Back, Act.Back));
            return h;
        }
    }

    /// <summary>Asks BlueZ once a second while the screen is open.</summary>
    private async Task WatchAsync()
    {
        bool first = true;
        while (!_closed)
        {
            if (!_busy)
            {
                await ReloadAsync();
                if (first && !_closed && !_pads.Any(p => p.Connected)) StartSearch();
                first = false;
                if (_search != null && App.Now > _searchUntil) StopSearch();
            }
            await Task.Delay(1000);
        }
    }

    private async Task ReloadAsync()
    {
        bool on = App.Sys.IsBluetoothOn;
        var (pads, error) = await App.Sys.ListBluetoothPadsAsync();
        if (_closed) return;
        if (on == _on && error == _error && pads != null && pads.SequenceEqual(_pads)) return;
        string? keep = Selected?.Address;
        _on = on;
        _error = error;
        _pads = pads ?? [];
        _list.Count = _pads.Count + 1;
        int index = keep == null ? -1 : _pads.ToList().FindIndex(p => p.Address == keep);
        _list.Selected = index >= 0 ? index + 1 : Math.Min(_list.Selected, _pads.Count);
        _list.EnsureVisible();
        App.Invalidate();
    }

    private void StartSearch()
    {
        if (!_on || _search != null) return;
        _search = App.Sys.SearchBluetooth();
        _searchUntil = App.Now + SearchTime.TotalSeconds;
        App.Invalidate();
    }

    private void StopSearch()
    {
        _search?.Dispose();
        _search = null;
        if (!_closed) App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (_busy) return;
        if (input.Has(Act.Triangle) && _on && _search == null)
        {
            Sounds.Play(Sfx.Confirm);
            StartSearch();
            return;
        }
        if (input.Has(Act.Square) && Selected is { Paired: true } saved)
        {
            App.Push(Dialog.Confirm(S.WifiForgetTitle(saved.Name), S.BtForgetText, S.WifiForget,
                () => _ = RunAsync(S.PleaseWait, () => App.Sys.ForgetBluetoothAsync(saved), null), danger: true));
            return;
        }
        if (activated == 0) _ = SwitchAsync(!_on);
        else if (activated > 0 && activated <= _pads.Count) Activate(_pads[activated - 1]);
    }

    private void Activate(BluetoothPad pad)
    {
        if (pad.Connected) _ = RunAsync(S.PleaseWait, () => App.Sys.DisconnectBluetoothAsync(pad), null);
        else if (pad.Paired) App.Push(Dialog.Message(pad.Name, S.BtPressPs)); // only the gamepad can start it
        else _ = RunAsync(S.WifiConnecting, () => App.Sys.PairBluetoothAsync(pad), S.BtConnectedTo(pad.Name));
    }

    private async Task SwitchAsync(bool on)
    {
        await RunAsync(on ? S.BtTurningOn : S.BtTurningOff, () => App.Sys.SetBluetoothAsync(on), null);
        if (on && !_closed && !_pads.Any(p => p.Connected)) StartSearch();
    }

    private async Task RunAsync(string what, Func<Task<CommandResult>> command, string? done)
    {
        _busy = true;
        StopSearch(); // the radio cannot search and connect at once
        var busy = new BusyOverlay(what);
        App.Push(busy);
        CommandResult r = await command();
        await ReloadAsync();
        App.Pop(busy);
        _busy = false;
        if (!r.Ok) App.Push(Dialog.Failure(r.Error!));
        else if (done != null) App.Toast(done);
    }

    public override void Draw()
    {
        Rectangle area = Theme.Content;
        float hy = area.Y + 13, headRight = area.X + area.Width - 16;
        if (_search != null)
        {
            Ui.Draw.Spinner(headRight - 11, hy, 11, App.Now, Theme.Accent);
            headRight -= 32;
            headRight -= Ui.Draw.TextMidRight(Fonts.Small, S.BtSearching, headRight, hy, Theme.TextDim) + 20;
        }
        Ui.Draw.TextMid(Fonts.Small, S.BtIntro, area.X + 16, hy, Theme.TextDim, headRight - area.X - 16);

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++) DrawRow(i);
        _list.EndClip();

        string? note = _error ?? (!_on ? S.BtOffNote : _pads.Any(p => p.Connected) ? null : _pads.Any(p => !p.Paired) ? S.BtChoose : _search != null ? S.BtPairNote : _pads.Count == 0 ? S.BtNone : null);
        float top = _list.Area.Y + _list.Count * _list.RowHeight + 20;
        if (note != null && top < 330)
            Ui.Draw.Paragraph(Fonts.Small, note, area.X + 40, top, area.Width - 80, _error != null ? Theme.Danger : Theme.TextDim, center: true);
    }

    private void DrawRow(int i)
    {
        Rectangle r = _list.RowRect(i);
        RowInk ink = Ui.Draw.Row(_list, i);
        float cy = r.Y + r.Height / 2, x = r.X + 64, right = r.X + r.Width - 16;
        BluetoothPad? pad = i == 0 ? null : _pads[i - 1];
        Icons.Draw(pad == null ? Icon.Bluetooth : Icon.Pad, r.X + 31, cy, ink.Icon);
        bool good = pad?.Connected ?? _on;
        string? tag = pad == null ? (_on ? S.BtOn : S.BtOff)
            : pad.Connected ? (pad.Battery is { } b ? S.BtConnectedBattery(b) : S.WifiConnected)
            : pad.Paired ? S.BtSaved : S.BtFound;
        right -= Ui.Draw.TextMidRight(Fonts.Small, tag, right, cy, good ? ink.Status(Theme.Success) : ink.Value) + 16;
        Ui.Draw.TextMid(Fonts.BodyBold, pad?.Name ?? S.Bluetooth, x, cy, ink.Text, right - x);
    }
}
