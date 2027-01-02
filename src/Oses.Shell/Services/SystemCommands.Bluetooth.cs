using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Oses.Shell.Services;

/// <param name="Path">D-Bus object path of the device in BlueZ.</param>
/// <param name="Battery">Charge in percent, when the driver of a connected gamepad tells it.</param>
internal sealed record BluetoothPad(string Path, string Address, string Name, bool Paired, bool Connected, int? Battery)
{
    /// <summary>Connected ones, then paired ones, then by name.</summary>
    public static int Compare(BluetoothPad a, BluetoothPad b) =>
        a.Connected != b.Connected ? (a.Connected ? -1 : 1)
        : a.Paired != b.Paired ? (a.Paired ? -1 : 1)
        : string.CompareOrdinal(a.Name + a.Address, b.Name + b.Address);
}

/// <summary>
/// Bluetooth gamepads, through BlueZ on D-Bus. The switch is <c>system/oses-bluetooth</c> (root): off means the chip
/// has no power and <c>bluetoothd</c> does not run. Pairing needs neither root nor an agent: without an agent BlueZ
/// pairs as a device with no display and no keys, and that is how gamepads pair.
/// </summary>
internal partial class SystemCommands
{
    private const string Bluez = "org.bluez";
    private const string Adapter = "/org/bluez/hci0";

    public virtual bool IsBluetoothOn => Directory.Exists("/sys/class/bluetooth/hci0");

    public virtual async Task<CommandResult> SetBluetoothAsync(bool on, CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", "/usr/local/sbin/oses-bluetooth", on ? "on" : "off"], TimeSpan.FromSeconds(30), ct);
        if (r.Code == 0) return CommandResult.Success;
        Log.Warn($"oses-bluetooth {(on ? "on" : "off")}: {(r.Out + r.Err).Trim()}");
        return new CommandResult(r.Code == 1 && !r.Err.Contains("sudo") ? S.BtChipSilent : ErrorText(r));
    }

    /// <summary>Gamepads BlueZ knows: paired ones and, during a search, those that answered.</summary>
    public virtual async Task<(IReadOnlyList<BluetoothPad>? Pads, string? Error)> ListBluetoothPadsAsync(CancellationToken ct = default)
    {
        if (!IsBluetoothOn) return ([], null);
        ProcessResult r = await RunAsync("busctl",
            ["call", Bluez, "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects"], TimeSpan.FromSeconds(8), ct);
        if (r.Code != 0) return (null, ErrorText(r));
        return (ParsePads(r.Out), null);
    }

    /// <summary>
    /// Reads busctl's plain output: <c>… "/org/bluez/hci0/dev_…" 5 "org.bluez.Device1" 14 "Address" s "24:A6:…" "Paired" b false …</c>.
    /// Not <c>--json</c>: busctl refuses to write the whole answer when any device around advertises manufacturer
    /// data, because its keys are numbers ("Failed to create new json object", seen 2027-01-02).
    /// </summary>
    internal static List<BluetoothPad> ParsePads(string answer)
    {
        var found = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        List<string> t = [.. TokenRegex().Matches(answer).Select(m => m.Value)];
        string path = "", iface = "";
        for (int i = 1; i < t.Count; i++)
        {
            if (t[i][0] != '"') continue;
            string key = Unquote(t[i]);
            if (key.StartsWith('/') && t[i - 1] != "o") (path, iface) = (key, "");
            else if (i + 1 < t.Count && key.StartsWith("org.", StringComparison.Ordinal) && char.IsAsciiDigit(t[i + 1][0])) iface = key;
            else if (iface == "org.bluez.Device1" && i + 2 < t.Count && t[i + 1] is "s" or "b")
            {
                if (!found.TryGetValue(path, out var d)) found[path] = d = new(StringComparer.Ordinal);
                d.TryAdd(key, Unquote(t[i + 2]));
                i += 2;
            }
        }
        var pads = new List<BluetoothPad>();
        foreach ((string device, var d) in found)
        {
            if (d.GetValueOrDefault("Icon") != "input-gaming" || !d.TryGetValue("Address", out string? address)) continue;
            bool connected = d.GetValueOrDefault("Connected") == "true";
            pads.Add(new BluetoothPad(device, address, d.GetValueOrDefault("Alias") ?? address, d.GetValueOrDefault("Paired") == "true",
                connected, connected ? PadBattery(address) : null));
        }
        pads.Sort(BluetoothPad.Compare);
        return pads;
    }

    /// <summary>busctl escapes like C: <c>\"</c>, and every byte that is not ASCII as <c>\320</c>.</summary>
    private static string Unquote(string token)
    {
        if (token.Length < 2 || token[0] != '"') return token;
        var bytes = new List<byte>(token.Length);
        for (int i = 1; i < token.Length - 1; i++)
        {
            char c = token[i];
            if (c == '\\' && i + 3 < token.Length && token[i + 1] is >= '0' and <= '3')
            {
                bytes.Add((byte)((token[i + 1] - '0') * 64 + (token[i + 2] - '0') * 8 + (token[i + 3] - '0')));
                i += 3;
                continue;
            }
            if (c == '\\') c = token[++i];
            bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }

    [GeneratedRegex("""
        "(?:[^"\\]|\\.)*"|[^\s"]+
        """)]
    private static partial Regex TokenRegex();

    /// <summary>The gamepad drivers name the battery after the address: <c>ps-controller-battery-24:a6:fa:…</c>.</summary>
    private static int? PadBattery(string address)
    {
        try
        {
            foreach (string dir in Directory.GetFileSystemEntries("/sys/class/power_supply"))
                if (dir.EndsWith(address, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(File.ReadAllText(System.IO.Path.Combine(dir, "capacity")), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int percent))
                    return percent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Listens for devices around until disposed: BlueZ searches while the program that asked for it runs.</summary>
    public virtual IDisposable? SearchBluetooth()
    {
        var psi = new ProcessStartInfo("bluetoothctl") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in (string[])["--timeout", "90", "scan", "on"]) psi.ArgumentList.Add(a);
        try { return new Search(Process.Start(psi) ?? throw new InvalidOperationException("not started")); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"bluetoothctl: {ex.Message}");
            return null;
        }
    }

    private sealed class Search : IDisposable
    {
        private readonly Process _process;

        public Search(Process process)
        {
            _process = process;
            process.StandardInput.Close();
            process.BeginOutputReadLine(); // nobody needs it, but a full pipe would stop the program
            process.BeginErrorReadLine();
        }

        public void Dispose()
        {
            try { _process.Kill(); } catch (InvalidOperationException) { }
            _process.Dispose();
        }
    }

    /// <summary>Pairs with a gamepad that was found and connects it. Afterwards it connects by itself when switched on.</summary>
    public virtual async Task<CommandResult> PairBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        // Trusted: BlueZ has no one to ask whether the gamepad may connect.
        await SetBluezAsync(pad.Path, "org.bluez.Device1", "Trusted", true, ct);
        await SetBluezAsync(Adapter, "org.bluez.Adapter1", "Pairable", true, ct);
        ProcessResult r = await CallBluezAsync(pad.Path, "org.bluez.Device1", "Pair", [], 30, ct);
        // One call pages the gamepad for 5 s, and the radio can miss it: the screen's signal is noise at 2.4 GHz.
        for (int i = 0; i < 3 && r.Err.Contains("Page Timeout", StringComparison.OrdinalIgnoreCase); i++)
            r = await CallBluezAsync(pad.Path, "org.bluez.Device1", "Pair", [], 30, ct);
        await SetBluezAsync(Adapter, "org.bluez.Adapter1", "Pairable", false, ct);
        if (r.Code != 0 && !r.Err.Contains("Already Exists", StringComparison.OrdinalIgnoreCase))
        {
            await ForgetBluetoothAsync(pad, ct); // next time from a clean start
            return new CommandResult(BluetoothErrorText(r));
        }
        r = await CallBluezAsync(pad.Path, "org.bluez.Device1", "Connect", [], 20, ct);
        for (int i = 0; r.Code != 0 && i < 5; i++) // the gamepad may be connecting from its side
        {
            await Task.Delay(1000, ct);
            var (pads, _) = await ListBluetoothPadsAsync(ct);
            if (pads?.Any(p => p.Path == pad.Path && p.Connected) == true) return CommandResult.Success;
        }
        return r.Code == 0 ? CommandResult.Success : new CommandResult(BluetoothErrorText(r));
    }

    /// <summary>The gamepad switches itself off.</summary>
    public virtual async Task<CommandResult> DisconnectBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        ProcessResult r = await CallBluezAsync(pad.Path, "org.bluez.Device1", "Disconnect", [], 10, ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(BluetoothErrorText(r));
    }

    public virtual async Task<CommandResult> ForgetBluetoothAsync(BluetoothPad pad, CancellationToken ct = default)
    {
        ProcessResult r = await CallBluezAsync(Adapter, "org.bluez.Adapter1", "RemoveDevice", ["o", pad.Path], 10, ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(BluetoothErrorText(r));
    }

    private static Task<ProcessResult> CallBluezAsync(string path, string iface, string method, string[] args, int seconds, CancellationToken ct) =>
        RunAsync("busctl", [$"--timeout={seconds}", "call", Bluez, path, iface, method, .. args], TimeSpan.FromSeconds(seconds + 3), ct);

    private static Task<ProcessResult> SetBluezAsync(string path, string iface, string name, bool value, CancellationToken ct) =>
        RunAsync("busctl", ["set-property", Bluez, path, iface, name, "b", value ? "true" : "false"], TimeSpan.FromSeconds(8), ct);

    private static string BluetoothErrorText(ProcessResult r)
    {
        Log.Warn($"bluez: {r.Err.Trim()}");
        if (r.Code is TimeoutCode or NotFoundCode) return ErrorText(r);
        string err = r.Err;
        if (err.Contains("Authentication", StringComparison.OrdinalIgnoreCase)) return S.BtRefused;
        return S.BtNoAnswer; // page timeout, host is down, the object is gone: the gamepad is off or far away
    }
}
