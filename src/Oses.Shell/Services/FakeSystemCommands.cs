namespace Oses.Shell.Services;

/// <summary>
/// Stand-in for <see cref="SystemCommands"/> on the PC: plausible data and delays, no external processes.
/// Env: OSES_SHELL_FAKE_NTP=yes (time synced; default no, so the manual date editor is reachable),
/// OSES_SHELL_FAKE_VOLUME=none (no mixer, like the console's vc4-hdmi). Password "wrongpass" fails to connect.
/// </summary>
internal sealed partial class FakeSystemCommands : SystemCommands
{
    private readonly object _lock = new();
    private readonly List<(string Ssid, int Signal, bool Secured)> _air =
    [
        ("Дом-WiFi", 78, true),
        ("Сосед-5G", 64, true),
        ("Кафе «Ромашка» гостевая", 52, false),
        ("MGTS_GPON_3A41", 40, true),
        ("AndroidAP 5G", 33, true),
        ("Beeline_2.4G_very_long_network_name_x", 18, true),
        ("DIRECT-7B-HP LaserJet", 12, true),
    ];
    private readonly List<SavedWifi> _saved = [new("Дом-WiFi", "11111111-aaaa-bbbb-cccc-000000000001", "Дом-WiFi")];
    private string? _connected = "Дом-WiFi";
    private string _zone = "Asia/Novosibirsk";
    private int _volume = 80;
    private readonly bool _ntp = Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_NTP") == "yes";
    private readonly bool _noVolume = Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_VOLUME") == "none";
    private TimeSpan _clockShift;
    private int _found;

    public override bool IsFake => true;

    /// <summary>The network the fake is "connected" to, for the fake status bar.</summary>
    public string? ConnectedSsid { get { lock (_lock) return _connected; } }
    public int ConnectedSignal { get { lock (_lock) return _air.FirstOrDefault(a => a.Ssid == _connected).Signal; } }
    public string Zone { get { lock (_lock) return _zone; } }
    public TimeSpan ClockShift { get { lock (_lock) return _clockShift; } }

    public override async Task<(IReadOnlyList<WifiNetwork>? Networks, string? Error)> ScanWifiAsync(bool rescan, CancellationToken ct = default)
    {
        // Like the console: the cache knows only the connected network, each pass finds a few more.
        await Task.Delay(rescan ? 500 : 50, ct);
        lock (_lock)
        {
            _found = rescan ? _found + 2 : 1;
            List<WifiNetwork> list = _air.Take(_found)
                .Select(a => new WifiNetwork(a.Ssid, a.Signal, a.Secured, a.Ssid == _connected, _saved.FirstOrDefault(s => s.Ssid == a.Ssid)?.Uuid))
                .ToList();
            list.Sort(WifiNetwork.Compare);
            return (list, null);
        }
    }

    public override Task<IAsyncDisposable?> BlankScreenAsync() => Task.FromResult<IAsyncDisposable?>(null);

    public override Task<IReadOnlyList<SavedWifi>> GetSavedWifiAsync(CancellationToken ct = default)
    {
        lock (_lock) return Task.FromResult<IReadOnlyList<SavedWifi>>([.. _saved]);
    }

    public override async Task<CommandResult> ConnectWifiAsync(string ssid, string? password, string? device = null, CancellationToken ct = default)
    {
        await Task.Delay(1500, ct);
        lock (_lock)
        {
            var net = _air.FirstOrDefault(a => a.Ssid == ssid);
            if (net.Ssid == null) return new CommandResult(S.WifiNotFound);
            if (net.Secured && password == "wrongpass") return new CommandResult(S.WifiWrongPassword);
            _connected = ssid;
            if (_saved.All(s => s.Ssid != ssid))
                _saved.Add(new SavedWifi(ssid, Guid.NewGuid().ToString(), ssid));
            return CommandResult.Success;
        }
    }

    public override async Task<CommandResult> ConnectSavedWifiAsync(string uuid, CancellationToken ct = default)
    {
        await Task.Delay(1200, ct);
        lock (_lock)
        {
            SavedWifi? s = _saved.FirstOrDefault(x => x.Uuid == uuid);
            if (s == null) return new CommandResult(S.WifiNotFound);
            _connected = s.Ssid;
            return CommandResult.Success;
        }
    }

    public override async Task<CommandResult> ForgetWifiAsync(string uuid, CancellationToken ct = default)
    {
        await Task.Delay(400, ct);
        lock (_lock)
        {
            SavedWifi? s = _saved.FirstOrDefault(x => x.Uuid == uuid);
            if (s != null)
            {
                _saved.Remove(s);
                if (_connected == s.Ssid) _connected = null;
            }
            return CommandResult.Success;
        }
    }

    private bool _bluetooth;
    private double _searchedFrom = -1;
    private readonly List<BluetoothPad> _pads = [];
    private static double Seconds => Environment.TickCount64 / 1000.0;

    public override bool IsBluetoothOn => _bluetooth;

    public override async Task<CommandResult> SetBluetoothAsync(bool on, CancellationToken ct = default)
    {
        await Task.Delay(on ? 1500 : 400, ct);
        _bluetooth = on;
        for (int i = 0; i < _pads.Count; i++) _pads[i] = _pads[i] with { Connected = false, Battery = null };
        return CommandResult.Success;
    }

    /// <summary>A DualSense is found two seconds into a search.</summary>
    public override Task<(IReadOnlyList<BluetoothPad>? Pads, string? Error)> ListBluetoothPadsAsync(CancellationToken ct = default)
    {
        if (_bluetooth && _pads.Count == 0 && _searchedFrom >= 0 && Seconds - _searchedFrom > 2)
            _pads.Add(new BluetoothPad("/fake/1", "24:A6:FA:00:00:01", "DualSense Wireless Controller", false, false, null));
        IReadOnlyList<BluetoothPad> list = _bluetooth ? [.. _pads] : [];
        return Task.FromResult<(IReadOnlyList<BluetoothPad>?, string?)>((list, null));
    }

    public override IDisposable? SearchBluetooth()
    {
        _searchedFrom = Seconds;
        return new FakeSearch(this);
    }

    private sealed class FakeSearch(FakeSystemCommands owner) : IDisposable
    {
        public void Dispose() => owner._searchedFrom = -1;
    }

    public override async Task<CommandResult> PairBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        await Task.Delay(1500, ct);
        _pads[0] = _pads[0] with { Paired = true, Connected = true, Battery = 85 };
        return CommandResult.Success;
    }

    public override async Task<CommandResult> DisconnectBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        await Task.Delay(400, ct);
        _pads[0] = _pads[0] with { Connected = false, Battery = null };
        return CommandResult.Success;
    }

    public override async Task<CommandResult> ForgetBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        await Task.Delay(300, ct);
        _pads.Clear();
        return CommandResult.Success;
    }

    private static readonly string[] FakeZones =
    [
        "Africa/Cairo", "Africa/Johannesburg", "Africa/Lagos", "Africa/Nairobi",
        "America/Argentina/Buenos_Aires", "America/Chicago", "America/Denver", "America/Los_Angeles", "America/Mexico_City",
        "America/New_York", "America/Sao_Paulo", "America/Toronto",
        "Antarctica/McMurdo", "Arctic/Longyearbyen",
        "Asia/Almaty", "Asia/Bangkok", "Asia/Barnaul", "Asia/Chita", "Asia/Dubai", "Asia/Irkutsk", "Asia/Kamchatka",
        "Asia/Krasnoyarsk", "Asia/Magadan", "Asia/Novokuznetsk", "Asia/Novosibirsk", "Asia/Omsk", "Asia/Sakhalin",
        "Asia/Seoul", "Asia/Shanghai", "Asia/Tashkent", "Asia/Tokyo", "Asia/Tomsk", "Asia/Vladivostok", "Asia/Yakutsk",
        "Asia/Yekaterinburg", "Asia/Yerevan",
        "Atlantic/Reykjavik", "Australia/Sydney", "Australia/Perth",
        "Europe/Amsterdam", "Europe/Berlin", "Europe/Helsinki", "Europe/Istanbul", "Europe/Kaliningrad", "Europe/Kyiv",
        "Europe/London", "Europe/Minsk", "Europe/Moscow", "Europe/Paris", "Europe/Riga", "Europe/Samara", "Europe/Volgograd",
        "Indian/Maldives", "Pacific/Auckland", "Pacific/Honolulu", "UTC",
    ];

    public override async Task<(IReadOnlyList<string>? Zones, string? Error)> ListTimeZonesAsync(CancellationToken ct = default)
    {
        await Task.Delay(150, ct);
        return (FakeZones, null);
    }

    public override Task<string?> GetTimeZoneAsync(CancellationToken ct = default) => Task.FromResult<string?>(Zone);

    public override async Task<CommandResult> SetTimeZoneAsync(string zone, CancellationToken ct = default)
    {
        await Task.Delay(300, ct);
        lock (_lock) _zone = zone;
        return CommandResult.Success;
    }

    public override Task<bool?> IsNtpSynchronizedAsync(CancellationToken ct = default) => Task.FromResult<bool?>(_ntp);

    public override async Task<CommandResult> SetTimeAsync(DateTime local, CancellationToken ct = default)
    {
        await Task.Delay(300, ct);
        lock (_lock) _clockShift = local - DateTime.Now;
        return CommandResult.Success;
    }

    public override Task<VolumeInfo?> GetVolumeAsync(CancellationToken ct = default)
    {
        lock (_lock) return Task.FromResult(_noVolume ? null : new VolumeInfo("Master", _volume));
    }

    public override Task<CommandResult> SetVolumeAsync(string control, int percent, CancellationToken ct = default)
    {
        lock (_lock) _volume = Math.Clamp(percent, 0, 100);
        return Task.FromResult(CommandResult.Success);
    }

    public override async Task<CommandResult> PowerOffAsync(CancellationToken ct = default)
    {
        await Task.Delay(300, ct);
        return CommandResult.Success;
    }
}
