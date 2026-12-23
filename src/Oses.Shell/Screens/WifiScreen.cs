using Oses.Shell.Input;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>
/// Networks around: ✕ connects (asks for a password with the on-screen keyboard if needed), □ forgets a saved
/// network, △ rescans. A scan turns the picture off for a few seconds (<see cref="SystemCommands.BlankScreenAsync"/>).
/// </summary>
internal sealed class WifiScreen : Screen
{
    private const float HeaderH = 44;
    private readonly ListView _list = new(new Rectangle(Theme.Margin, Theme.ContentTop + HeaderH + 4, Theme.Width - 2 * Theme.Margin,
        Theme.ContentBottom - Theme.ContentTop - HeaderH - 4), 50);
    private IReadOnlyList<WifiNetwork> _networks = [];
    private bool _scanning;
    /// <summary>Number of the current scan; a scan stops when this moves on.</summary>
    private int _scan;
    /// <summary>The screen is about to go dark: the note about it is shown.</summary>
    private bool _note;
    /// <summary>Everything heard since the screen was opened, by SSID.</summary>
    private readonly Dictionary<string, WifiNetwork> _found = new(StringComparer.Ordinal);
    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(1.8);
    private string? _error;

    public override void OnOpen() => _ = ScanAsync();

    public override void OnClose() => StopScan();

    public override string Title => S.WifiTitle;
    public override bool Animating => _scanning;

    public override IReadOnlyList<Hint> Hints
    {
        get
        {
            var h = new List<Hint>();
            if (Selected is { InUse: false }) h.Add(new(Glyph.Cross, S.WifiConnect, Act.Confirm));
            if (Selected?.SavedUuid != null) h.Add(new(Glyph.Square, S.WifiForget, Act.Square));
            h.Add(new(Glyph.Triangle, S.WifiRescan, Act.Triangle));
            h.Add(new(Glyph.Circle, S.Back, Act.Back));
            return h;
        }
    }

    private WifiNetwork? Selected => _networks.Count > 0 ? _networks[Math.Clamp(_list.Selected, 0, _networks.Count - 1)] : null;

    /// <param name="air">Listen to the air (several seconds, dark screen); false: only what is known already.</param>
    private async Task ScanAsync(bool air = true)
    {
        int scan = ++_scan;
        _scanning = true;
        _error = null;
        App.Invalidate();
        // The known networks at once, then a few passes over the air: the list grows as they are heard.
        IAsyncDisposable? blank = null;
        try
        {
            for (int pass = 0; pass <= (air ? SystemCommands.WifiScanPasses : 0); pass++)
            {
                if (pass == 1)
                {
                    _note = true;
                    App.Invalidate();
                    await Task.Delay(NoteTime); // let the user read why the screen goes dark
                    _note = false;
                    if (scan != _scan) return;
                    App.SetScreenOff(true);
                    blank = await App.Sys.BlankScreenAsync();
                    if (blank == null) App.SetScreenOff(false);
                }
                var (networks, error) = await App.Sys.ScanWifiAsync(rescan: pass > 0);
                if (scan != _scan) return;
                if (networks == null)
                {
                    _error = S.WifiScanFailed(error ?? "");
                    break;
                }
                // A pass can miss a network an earlier one heard: keep it, but it is not the connected one any more.
                foreach (string ssid in _found.Keys.ToList()) _found[ssid] = _found[ssid] with { InUse = false };
                foreach (WifiNetwork n in networks) _found[n.Ssid] = n;
                Show([.. _found.Values]);
            }
        }
        finally
        {
            if (blank != null)
            {
                await blank.DisposeAsync();
                App.SetScreenOff(false);
            }
        }
        if (scan != _scan) return;
        _scanning = false;
        App.Invalidate();
    }

    private void StopScan()
    {
        _scan++;
        _scanning = false;
    }

    /// <summary>Replaces the list, keeping the selection on the same network.</summary>
    private void Show(List<WifiNetwork> networks)
    {
        string? keep = Selected?.Ssid;
        networks.Sort(WifiNetwork.Compare);
        // The first row is selected until the user moves: do not drag the selection down with a growing list.
        int index = keep == null || _list.Selected == 0 ? 0 : Math.Max(0, networks.FindIndex(n => n.Ssid == keep));
        _networks = networks;
        _list.Count = networks.Count;
        _list.Selected = index;
        _list.EnsureVisible();
        App.Invalidate();
    }

    public override void Update(InputFrame input)
    {
        if (App.ScreenOff && !input.Has(Act.Back)) return; // do not choose anything blindly
        int activated = _list.Update(input, out bool changed);
        if (changed) App.Invalidate();
        if (input.Has(Act.Back)) { Close(); return; }
        if (input.Has(Act.Triangle)) { if (!_scanning) _ = ScanAsync(); return; }
        if (input.Has(Act.Square) && Selected is { SavedUuid: not null } saved) { AskForget(saved); return; }
        if (activated >= 0 && activated < _networks.Count) Activate(_networks[activated]);
    }

    private void Activate(WifiNetwork n)
    {
        if (n.InUse) return; // already connected; □ forgets it
        if (n.SavedUuid != null)
        {
            _ = RunConnectAsync(n.Ssid, () => App.Sys.ConnectSavedWifiAsync(n.SavedUuid));
            return;
        }
        if (!n.Secured)
        {
            _ = RunConnectAsync(n.Ssid, () => App.Sys.ConnectWifiAsync(n.Ssid, null, n.Device));
            return;
        }
        App.Push(new KeyboardScreen(S.WifiTitle, S.WifiPasswordFor(n.Ssid), "", maxLength: 63, onDone: password =>
        {
            if (password.Length < 8)
            {
                App.Push(Dialog.Message(S.Error, S.WifiPasswordTooShort));
                return;
            }
            _ = RunConnectAsync(n.Ssid, () => App.Sys.ConnectWifiAsync(n.Ssid, password, n.Device));
        }));
    }

    private async Task RunConnectAsync(string ssid, Func<Task<CommandResult>> connect)
    {
        StopScan(); // the radio cannot listen and connect at once
        var busy = new BusyOverlay(S.WifiConnecting);
        App.Push(busy);
        CommandResult r = await connect();
        App.Pop(busy);
        App.Status.Refresh();
        if (r.Ok) App.Toast(S.WifiConnectedTo(ssid));
        else App.Push(Dialog.Message(S.Error, S.WifiConnectFailed(r.Error!)));
        await ScanAsync(air: false);
    }

    private void AskForget(WifiNetwork n) =>
        App.Push(Dialog.Confirm(S.WifiForgetTitle(n.Ssid), S.WifiForgetText, S.WifiForget, () => _ = ForgetAsync(n), danger: true));

    private async Task ForgetAsync(WifiNetwork n)
    {
        var busy = new BusyOverlay(S.PleaseWait);
        App.Push(busy);
        CommandResult r = await App.Sys.ForgetWifiAsync(n.SavedUuid!);
        App.Pop(busy);
        App.Status.Refresh();
        if (r.Ok) _found[n.Ssid] = n with { SavedUuid = null };
        else App.Push(Dialog.Message(S.Error, r.Error!));
        await ScanAsync(air: false);
    }

    public override void Draw()
    {
        var st = App.Status.Current;
        float hy = Theme.ContentTop + 6;
        string current = st.Wifi.State == "connected" && st.Wifi.Ssid != null ? $"{S.WifiCurrent} «{st.Wifi.Ssid}»" : S.WifiNotConnected;
        Ui.Draw.TextFit(Fonts.Body, current, Theme.Margin + 4, hy + 6, 560, Theme.TextDim);
        if (_scanning)
        {
            Ui.Draw.Spinner(Theme.Width - Theme.Margin - 14, hy + 17, 12, App.Now, Theme.Accent);
            Ui.Draw.TextRight(Fonts.Small, S.WifiScanning, Theme.Width - Theme.Margin - 36, hy + 8, Theme.TextDim);
        }

        if (_error != null)
        {
            Ui.Draw.Paragraph(Fonts.Body, _error, Theme.Margin + 40, 200, Theme.Width - 2 * Theme.Margin - 80, Theme.Danger, center: true);
            return;
        }
        if (_note)
            Ui.Draw.TextCentered(Fonts.Body, S.WifiBlankNote, new Rectangle(0, Theme.ContentBottom - 44, Theme.Width, 40), Theme.Warning);
        if (_networks.Count == 0)
        {
            if (!_scanning)
                Ui.Draw.TextCentered(Fonts.Body, S.WifiNoNetworks, new Rectangle(0, 200, Theme.Width, 40), Theme.TextDim);
            return;
        }

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            WifiNetwork n = _networks[i];
            Rectangle r = _list.RowRect(i);
            var row = new Rectangle(r.X, r.Y + 3, r.Width - 12, r.Height - 6);
            bool sel = i == _list.Selected;
            Ui.Draw.Panel(row, 10, sel ? Theme.AccentDim : Theme.Panel);
            if (sel) Ui.Draw.PanelOutline(row, 10, 2, Theme.Accent);

            float cy = row.Y + row.Height / 2;
            Ui.Draw.WifiIcon(row.X + 14, cy + 9, 24, Ui.Draw.SignalBars(n.Signal), Theme.Text, Theme.Separator);
            float right = row.X + row.Width - 16;

            string? tag = n.InUse ? S.WifiConnected : n.SavedUuid != null ? S.WifiSaved : !n.Secured ? S.WifiOpen : null;
            if (n.InUse)
            {
                Ui.Draw.CheckMark(right - 10, cy, 18, Theme.Success);
                right -= 30;
            }
            if (tag != null)
            {
                Ui.Draw.TextRight(Fonts.Small, tag, right, cy - Fonts.Small.Size / 2f - 1, n.InUse ? Theme.Success : Theme.TextDim);
                right -= Ui.Draw.Width(Fonts.Small, tag) + 14;
            }
            if (n.Secured)
            {
                Ui.Draw.Lock(right - 18, cy - 10, 18, Theme.TextDim);
                right -= 30;
            }
            Ui.Draw.TextFit(Fonts.Body, n.Ssid, row.X + 52, cy - Fonts.Body.Size / 2f - 1, right - row.X - 60, Theme.Text);
        }
        _list.EndClip();
    }
}
