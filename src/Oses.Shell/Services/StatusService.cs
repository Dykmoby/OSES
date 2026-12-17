using Oses.Sdk;

namespace Oses.Shell.Services;

/// <summary>
/// Polls the status daemon once a second on a background thread (GetStatus has a 200 ms timeout, which must not
/// stall the UI) and bumps <see cref="Revision"/> when something the status bar shows has changed.
/// In fake mode the Wi-Fi comes from <see cref="FakeSystemCommands"/> and the battery from OSES_SHELL_FAKE_BATTERY.
/// </summary>
internal sealed class StatusService : IDisposable
{
    private readonly OsesStatusClient? _client;
    private readonly FakeSystemCommands? _fake;
    private readonly int? _fakeBattery;
    private readonly Thread _thread;
    private volatile bool _stop;
    private volatile OsesStatus _current;
    private int _revision;

    public StatusService(SystemCommands sys)
    {
        _fake = sys as FakeSystemCommands;
        if (_fake == null)
            _client = new OsesStatusClient(Path.Combine(OsesPaths.RunDir, "status.sock"));
        if (int.TryParse(Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_BATTERY"), out int b))
            _fakeBattery = b;
        _current = Poll();
        _thread = new Thread(Loop) { IsBackground = true, Name = "status", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public OsesStatus Current => _current;
    public int Revision => Volatile.Read(ref _revision);

    /// <summary>Wi-Fi connected according to the daemon (or the fake).</summary>
    public bool Online => _current.Wifi.State == "connected";

    /// <summary>Ask for a fresh value soon (after a Wi-Fi change).</summary>
    public void Refresh() => _refresh = true;
    private volatile bool _refresh;

    private void Loop()
    {
        while (!_stop)
        {
            for (int i = 0; i < 10 && !_stop && !_refresh; i++)
                Thread.Sleep(100);
            _refresh = false;
            if (_stop) break;
            OsesStatus next = Poll();
            OsesStatus prev = _current;
            _current = next;
            if (Visible(prev) != Visible(next))
                Interlocked.Increment(ref _revision);
        }
    }

    private OsesStatus Poll()
    {
        if (_fake == null)
            return _client!.GetStatus();

        string? ssid = _fake.ConnectedSsid;
        var wifi = ssid == null
            ? new OsesWifi("disconnected", null, null)
            : new OsesWifi("connected", ssid, _fake.ConnectedSignal);
        DateTimeOffset now = DateTimeOffset.Now + _fake.ClockShift;
        return new OsesStatus(now, _fake.Zone, wifi, _fakeBattery is int p ? new OsesBattery(p, null) : null);
    }

    /// <summary>What the status bar shows: a change here needs a redraw.</summary>
    private static (long, string?, string, string?, int, int?, bool?) Visible(OsesStatus s) =>
        (s.Time.ToUnixTimeSeconds() / 60 + s.Time.Offset.Ticks, s.TimeZone, s.Wifi.State, s.Wifi.Ssid,
         Ui.Draw.SignalBars(s.Wifi.Signal), s.Battery?.Percent, s.Battery?.Charging);

    public void Dispose()
    {
        _stop = true;
        _client?.Dispose();
    }
}
