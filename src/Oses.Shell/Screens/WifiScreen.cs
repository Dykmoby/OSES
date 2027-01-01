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
    private const float HeaderH = 34;
    private readonly ListView _list = new(Theme.ListArea(HeaderH), Theme.RowHeight);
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
        if (input.Has(Act.Triangle))
        {
            if (_scanning) return;
            Sounds.Play(Sfx.Confirm);
            _ = ScanAsync();
            return;
        }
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
                App.Push(Dialog.Failure(S.WifiPasswordTooShort));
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
        else App.Push(Dialog.Failure(S.WifiConnectFailed(r.Error!)));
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
        else App.Push(Dialog.Failure(r.Error!));
        await ScanAsync(air: false);
    }

    public override void Draw()
    {
        var st = App.Status.Current;
        Rectangle area = Theme.Content;
        float hy = area.Y + 13, headRight = area.X + area.Width - 16;
        if (_scanning)
        {
            Ui.Draw.Spinner(headRight - 11, hy, 11, App.Now, Theme.Accent);
            headRight -= 32;
            headRight -= Ui.Draw.TextMidRight(Fonts.Small, S.WifiScanning, headRight, hy, Theme.TextDim) + 20;
        }
        string current = st.Wifi.State == "connected" && st.Wifi.Ssid != null ? $"{S.WifiCurrent} «{st.Wifi.Ssid}»" : S.WifiNotConnected;
        Ui.Draw.TextMid(Fonts.Small, current, area.X + 16, hy, Theme.TextDim, headRight - area.X - 16);

        if (_error != null)
        {
            Ui.Draw.Paragraph(Fonts.Small, _error, area.X + 40, 200, area.Width - 80, Theme.Danger, center: true);
            return;
        }
        if (_networks.Count == 0 && !_scanning)
            Ui.Draw.TextCentered(Fonts.Body, S.WifiNoNetworks, new Rectangle(area.X, 200, area.Width, 40), Theme.TextDim);

        _list.BeginClip();
        (int first, int last) = _list.VisibleRange();
        for (int i = first; i <= last; i++)
        {
            WifiNetwork n = _networks[i];
            Rectangle r = _list.RowRect(i);
            RowInk ink = Ui.Draw.Row(_list, i);
            float cy = r.Y + r.Height / 2, x = r.X + 64, right = r.X + r.Width - 16;
            Ui.Draw.WifiIcon(r.X + 31, cy, Ui.Draw.SignalBars(n.Signal), ink.Icon);

            // Lock and check mark have their own columns, so they line up from row to row.
            if (n.InUse) Icons.Draw(Icon.Check, right - 12, cy, ink.Status(Theme.Success));
            else if (n.Secured) Icons.Draw(Icon.Lock, right - 12, cy, ink.Faint);
            right -= 34;
            string? tag = n.InUse ? S.WifiConnected : n.SavedUuid != null ? S.WifiSaved : !n.Secured ? S.WifiOpen : null;
            if (tag != null)
                right -= Ui.Draw.TextMidRight(Fonts.Small, tag, right, cy, n.InUse ? ink.Status(Theme.Success) : ink.Value) + 16;
            Ui.Draw.TextMid(Fonts.BodyBold, n.Ssid, x, cy, ink.Text, right - x);
        }
        _list.EndClip();

        if (_note)
        {
            var r = new Rectangle(area.X + 14, Theme.Panel.Y + Theme.Panel.Height - 68, area.Width - 28, 54);
            Ui.Draw.DialogPanel(r);
            Ui.Draw.TextCentered(Fonts.Small, S.WifiBlankNote, new Rectangle(r.X + 14, r.Y, r.Width - 28, r.Height), Theme.Text);
        }
    }
}
