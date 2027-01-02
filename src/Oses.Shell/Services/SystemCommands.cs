using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Oses.Shell.Services;

/// <param name="Device">Wi-Fi interface that sees the network (strongest signal); connecting activates it there.</param>
internal sealed record WifiNetwork(string Ssid, int Signal, bool Secured, bool InUse, string? SavedUuid, string? Device = null)
{
    /// <summary>Order in the list: the connected one, then saved ones, then by signal.</summary>
    public static int Compare(WifiNetwork a, WifiNetwork b) =>
        a.InUse != b.InUse ? (a.InUse ? -1 : 1)
        : (a.SavedUuid != null) != (b.SavedUuid != null) ? (a.SavedUuid != null ? -1 : 1)
        : b.Signal.CompareTo(a.Signal);
}
internal sealed record SavedWifi(string Name, string Uuid, string Ssid);
internal sealed record VolumeInfo(string Control, int Percent);

/// <summary>Result of a command: <see cref="Error"/> is a short Russian text for the user, null on success.</summary>
internal readonly record struct CommandResult(string? Error)
{
    public bool Ok => Error == null;
    public static readonly CommandResult Success = new(null);
}

/// <summary>
/// Every external command the shell runs (nmcli, timedatectl, amixer, systemctl). Privileged ones go through
/// <c>sudo -n</c> and must be listed in <c>system/sudoers.d/oses</c>. All methods are async, have timeouts and never
/// throw for command failures. <see cref="FakeSystemCommands"/> replaces this class on the PC.
/// </summary>
internal partial class SystemCommands
{
    public static SystemCommands Create(bool fake) => fake ? new FakeSystemCommands() : new SystemCommands();

    public virtual bool IsFake => false;

    // ── Wi-Fi (NetworkManager) ──

    /// <summary>How many scans of about a second find the networks around: a single one hears weak ones only by luck.</summary>
    public const int WifiScanPasses = 8;

    /// <summary>
    /// The networks NetworkManager knows now; with <paramref name="rescan"/>, after listening to the air first.
    /// NetworkManager's own scan needs a login session (polkit): nmcli then silently returns the old list, i.e. only
    /// the connected network. wpa_supplicant's control socket is open to the group netdev, and NetworkManager sees
    /// what wpa_supplicant finds. (<c>iw scan</c> was tried too: it sometimes never exits.)
    /// </summary>
    public virtual async Task<(IReadOnlyList<WifiNetwork>? Networks, string? Error)> ScanWifiAsync(bool rescan, CancellationToken ct = default)
    {
        if (rescan && !await ScanAirAsync(ct))
            await RunAsync("sudo", ["-n", "nmcli", "device", "wifi", "rescan"], TimeSpan.FromSeconds(10), ct);
        string[] listArgs = ["-t", "-f", "SSID,SIGNAL,SECURITY,IN-USE,DEVICE", "dev", "wifi", "list", "--rescan", "no"];
        ProcessResult r = await RunAsync("nmcli", listArgs, TimeSpan.FromSeconds(25), ct);
        if (r.Code != 0)
            r = await RunAsync("sudo", ["-n", "nmcli", .. listArgs], TimeSpan.FromSeconds(25), ct);
        if (r.Code != 0)
            return (null, ErrorText(r));

        IReadOnlyList<SavedWifi> saved = await GetSavedWifiAsync(ct);
        var bySsid = new Dictionary<string, WifiNetwork>(StringComparer.Ordinal);
        foreach (string line in r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            List<string> f = SplitTerse(line);
            if (f.Count < 4 || f[0].Length == 0) continue; // hidden networks have no SSID
            int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int signal);
            bool secured = f[2].Length > 0 && f[2] != "--";
            bool inUse = f[3].Trim() == "*";
            string? uuid = saved.FirstOrDefault(s => s.Ssid == f[0])?.Uuid;
            string? device = f.Count > 4 && f[4].Length > 0 ? f[4] : null;
            var n = new WifiNetwork(f[0], signal, secured, inUse, uuid, device);
            if (bySsid.TryGetValue(n.Ssid, out WifiNetwork? old))
                n = n with
                {
                    Signal = Math.Max(old.Signal, n.Signal),
                    InUse = old.InUse || n.InUse,
                    Device = old.Signal >= n.Signal ? old.Device ?? n.Device : n.Device ?? old.Device,
                };
            bySsid[n.Ssid] = n;
        }
        List<WifiNetwork> list = [.. bySsid.Values];
        list.Sort(WifiNetwork.Compare);
        return (list, null);
    }

    /// <summary>One active scan on every Wi-Fi interface. False if none could be started.</summary>
    private static async Task<bool> ScanAirAsync(CancellationToken ct)
    {
        string[] devices;
        try { devices = [.. Directory.GetFileSystemEntries("/run/wpa_supplicant", "wlan*").Select(d => Path.GetFileName(d)!)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        bool any = false;
        foreach (string device in devices)
        {
            ProcessResult r = await RunAsync("/usr/sbin/wpa_cli", ["-i", device, "scan", "TYPE=ONLY"], TimeSpan.FromSeconds(5), ct);
            if (r.Code == 0 && r.Out.Trim() is "OK" or "FAIL-BUSY") any = true;
            else Log.Warn($"wpa_cli scan {device}: {(r.Out + r.Err).Trim()}");
        }
        if (any) await Task.Delay(1000, ct); // 13 channels take 0.92 s
        return any;
    }

    /// <summary>
    /// Turns the video output off until the result is disposed; the caller must not draw meanwhile. Null if that is
    /// not possible. The HDMI signal of the panel lies right under the 2.4 GHz band: with the picture on, the console
    /// heard no neighbour networks in 26 scans, with the output off six of them in 13 (measured 2026-12-23).
    /// </summary>
    public virtual async Task<IAsyncDisposable?> BlankScreenAsync()
    {
        string tool = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "bin", "oses-idle"));
        var psi = new ProcessStartInfo(tool) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("--blank");
        psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            var blank = new Blank(Process.Start(psi) ?? throw new InvalidOperationException("not started"));
            if (await blank.IsOffAsync()) return blank;
            await blank.DisposeAsync();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"{tool}: {ex.Message}");
        }
        return null;
    }

    /// <summary>A running <c>oses-idle --blank</c>: it turns the output on again when its stdin closes.</summary>
    private sealed class Blank(Process process) : IAsyncDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

        public async Task<bool> IsOffAsync()
        {
            try { return await process.StandardOutput.ReadLineAsync().WaitAsync(Limit) == "off"; }
            catch (TimeoutException) { return false; }
        }

        public async ValueTask DisposeAsync()
        {
            using (process)
            {
                process.StandardInput.Close();
                try { await process.WaitForExitAsync().WaitAsync(Limit); }
                catch (TimeoutException) { process.Kill(); }
            }
        }
    }

    public virtual async Task<IReadOnlyList<SavedWifi>> GetSavedWifiAsync(CancellationToken ct = default)
    {
        var result = new List<SavedWifi>();
        ProcessResult r = await RunAsync("nmcli", ["-t", "-f", "NAME,UUID,TYPE", "connection", "show"], TimeSpan.FromSeconds(10), ct);
        if (r.Code != 0) return result;
        foreach (string line in r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            List<string> f = SplitTerse(line);
            if (f.Count < 3 || f[2] != "802-11-wireless") continue;
            ProcessResult s = await RunAsync("nmcli", ["-t", "-g", "802-11-wireless.ssid", "connection", "show", "uuid", f[1]], TimeSpan.FromSeconds(10), ct);
            string ssid = s.Code == 0 ? UnescapeGetValue(s.Out.TrimEnd('\n')) : f[0];
            result.Add(new SavedWifi(f[0], f[1], ssid));
        }
        return result;
    }

    /// <summary>
    /// Connects to a network that has no saved profile. An open network goes through <c>nmcli device wifi connect</c>.
    /// For a secured one the password must never appear on a command line (any user sees it in <c>ps</c> and
    /// <c>/proc/*/cmdline</c>), so: add a WPA-PSK profile without the key and without autoconnect, bring it up with
    /// <c>passwd-file</c> (a 0600 file in the run dir, deleted right after; nmcli hands the key to NetworkManager as a
    /// secret agent and NM stores it in the profile, it is system-owned), then switch autoconnect on. If it fails,
    /// the new profile is deleted, like <c>nmcli device wifi connect</c> does. <paramref name="device"/> (from the scan)
    /// is where it is activated; without it NetworkManager picks a device itself. The profile is not bound to it.
    /// </summary>
    public virtual async Task<CommandResult> ConnectWifiAsync(string ssid, string? password, string? device = null, CancellationToken ct = default)
    {
        string[] ifname = string.IsNullOrEmpty(device) ? [] : ["ifname", device];
        if (string.IsNullOrEmpty(password))
        {
            ProcessResult open = await RunAsync("sudo", ["-n", "nmcli", "-w", "30", "device", "wifi", "connect", ssid, .. ifname], TimeSpan.FromSeconds(40), ct);
            return open.Code == 0 ? CommandResult.Success : new CommandResult(WifiErrorText(open));
        }

        ProcessResult add = await RunAsync("sudo",
            ["-n", "nmcli", "connection", "add", "type", "wifi", "con-name", ssid, "ssid", ssid,
             "wifi-sec.key-mgmt", "wpa-psk", "connection.autoconnect", "no"],
            TimeSpan.FromSeconds(15), ct);
        Match m = UuidRegex().Match(add.Out);
        if (add.Code != 0 || !m.Success) return new CommandResult(ErrorText(add));
        string uuid = m.Value;

        string secrets = Path.Combine(Oses.Sdk.OsesPaths.RunDir, $"wifi-{Guid.NewGuid():N}.secrets");
        ProcessResult up;
        try
        {
            Directory.CreateDirectory(Oses.Sdk.OsesPaths.RunDir);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var w = new StreamWriter(secrets, new UTF8Encoding(false), options))
                w.Write("802-11-wireless-security.psk:" + password + "\n");
            up = await RunAsync("sudo", ["-n", "nmcli", "-w", "30", "connection", "up", "uuid", uuid, .. ifname, "passwd-file", secrets],
                TimeSpan.FromSeconds(40), ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            up = new ProcessResult(1, "", ex.Message);
        }
        finally
        {
            try { File.Delete(secrets); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (up.Code != 0)
        {
            await RunAsync("sudo", ["-n", "nmcli", "connection", "delete", "uuid", uuid], TimeSpan.FromSeconds(15), CancellationToken.None);
            return new CommandResult(WifiErrorText(up));
        }
        await RunAsync("sudo", ["-n", "nmcli", "connection", "modify", "uuid", uuid, "connection.autoconnect", "yes"],
            TimeSpan.FromSeconds(15), CancellationToken.None);
        return CommandResult.Success;
    }

    public virtual async Task<CommandResult> ConnectSavedWifiAsync(string uuid, CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", "nmcli", "-w", "30", "connection", "up", "uuid", uuid], TimeSpan.FromSeconds(40), ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(WifiErrorText(r));
    }

    public virtual async Task<CommandResult> ForgetWifiAsync(string uuid, CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", "nmcli", "connection", "delete", "uuid", uuid], TimeSpan.FromSeconds(15), ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(ErrorText(r));
    }

    // ── Time ──

    public virtual async Task<(IReadOnlyList<string>? Zones, string? Error)> ListTimeZonesAsync(CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("timedatectl", ["list-timezones"], TimeSpan.FromSeconds(10), ct);
        if (r.Code != 0) return (null, ErrorText(r));
        return (r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), null);
    }

    public virtual async Task<string?> GetTimeZoneAsync(CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("timedatectl", ["show", "-p", "Timezone", "--value"], TimeSpan.FromSeconds(5), ct);
        return r.Code == 0 && r.Out.Trim().Length > 0 ? r.Out.Trim() : null;
    }

    public virtual async Task<CommandResult> SetTimeZoneAsync(string zone, CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", "/usr/local/sbin/oses-persist", "timezone", zone], TimeSpan.FromSeconds(10), ct);
        if (r.Code != 0) return new CommandResult(ErrorText(r));
        TimeZoneInfo.ClearCachedData();
        return CommandResult.Success;
    }

    /// <summary>NTPSynchronized; null when timedatectl cannot tell.</summary>
    public virtual async Task<bool?> IsNtpSynchronizedAsync(CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("timedatectl", ["show", "-p", "NTPSynchronized", "--value"], TimeSpan.FromSeconds(5), ct);
        return r.Code != 0 ? null : r.Out.Trim() == "yes";
    }

    /// <summary>
    /// Sets local wall-clock time (timedated also writes the DS3231). timedatectl refuses set-time while NTP is
    /// enabled, so NTP is switched off for the call and back on afterwards.
    /// </summary>
    public virtual async Task<CommandResult> SetTimeAsync(DateTime local, CancellationToken ct = default)
    {
        await RunAsync("sudo", ["-n", "timedatectl", "set-ntp", "false"], TimeSpan.FromSeconds(10), ct);
        ProcessResult r = await RunAsync("sudo",
            ["-n", "timedatectl", "set-time", local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)],
            TimeSpan.FromSeconds(10), ct);
        await RunAsync("sudo", ["-n", "timedatectl", "set-ntp", "true"], TimeSpan.FromSeconds(10), CancellationToken.None);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(ErrorText(r));
    }

    // ── Volume (ALSA) ──

    private static readonly string[] PreferredControls = ["Master", "PCM", "Speaker", "HDMI", "Digital", "Headphone"];

    /// <summary>
    /// The playback volume of the default ALSA device, or null when it has no mixer control.
    /// vc4-hdmi has none (checked on the console 2026-12-17: <c>amixer scontrols</c> is empty, no PipeWire);
    /// a softvol control added to /etc/asound.conf would be picked up here without changes.
    /// </summary>
    public virtual async Task<VolumeInfo?> GetVolumeAsync(CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("amixer", ["scontrols"], TimeSpan.FromSeconds(5), ct);
        if (r.Code != 0) return null;
        var controls = ControlRegex().Matches(r.Out).Select(m => m.Groups[1].Value).ToList();
        if (controls.Count == 0) return null;
        string control = PreferredControls.FirstOrDefault(controls.Contains) ?? controls[0];
        ProcessResult g = await RunAsync("amixer", ["-M", "sget", control], TimeSpan.FromSeconds(5), ct);
        Match m = PercentRegex().Match(g.Out);
        return g.Code == 0 && m.Success ? new VolumeInfo(control, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
    }

    public virtual async Task<CommandResult> SetVolumeAsync(string control, int percent, CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("amixer", ["-M", "-q", "sset", control, $"{Math.Clamp(percent, 0, 100)}%"], TimeSpan.FromSeconds(5), ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(ErrorText(r));
    }

    // ── Power ──

    public virtual async Task<CommandResult> PowerOffAsync(CancellationToken ct = default)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", "systemctl", "poweroff"], TimeSpan.FromSeconds(15), ct);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(ErrorText(r));
    }

    // ── Process runner ──

    protected readonly record struct ProcessResult(int Code, string Out, string Err);

    private const int TimeoutCode = -2;
    private const int NotFoundCode = -3;

    protected static async Task<ProcessResult> RunAsync(string file, string[] args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C.UTF-8";

        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ProcessResult(NotFoundCode, "", ex.Message);
        }

        using (p)
        {
            p.StandardInput.Close();
            Task<string> stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return new ProcessResult(TimeoutCode, "", "timeout");
            }
            return new ProcessResult(p.ExitCode, await stdout, await stderr);
        }
    }

    /// <summary>Short Russian error for the user from a failed command.</summary>
    protected static string ErrorText(ProcessResult r)
    {
        if (r.Code == TimeoutCode) return S.CmdTimeout;
        if (r.Code == NotFoundCode) return S.CmdNotFound;
        string err = r.Err.Trim();
        if (err.Contains("a password is required", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("not allowed", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("not authorized", StringComparison.OrdinalIgnoreCase))
            return S.CmdNoPermission;
        string first = err.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? $"код {r.Code}";
        if (first.StartsWith("Error: ", StringComparison.Ordinal)) first = first[7..];
        return first.Length > 120 ? first[..120] + "…" : first;
    }

    private static string WifiErrorText(ProcessResult r)
    {
        string err = r.Err;
        if (err.Contains("Secrets were required", StringComparison.Ordinal) ||
            err.Contains("802-11-wireless-security", StringComparison.Ordinal) ||
            err.Contains("psk", StringComparison.OrdinalIgnoreCase))
            return S.WifiWrongPassword;
        if (err.Contains("No network with SSID", StringComparison.Ordinal))
            return S.WifiNotFound;
        // A wrong WPA key: NetworkManager retries the stored key until nmcli -w gives up (checked 2026-12-17).
        if (err.Contains("Timeout expired", StringComparison.Ordinal))
            return S.WifiWrongPassword;
        return ErrorText(r);
    }

    /// <summary>Splits an <c>nmcli -t</c> line: fields are separated by ':', and ':' / '\' inside are escaped with '\'.</summary>
    internal static List<string> SplitTerse(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length) { sb.Append(line[++i]); continue; }
            if (c == ':') { fields.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }

    private static string UnescapeGetValue(string s) => s.Replace("\\:", ":").Replace("\\\\", "\\");

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"Simple mixer control '([^']+)',\d+")]
    private static partial Regex ControlRegex();

    [GeneratedRegex(@"\[(\d{1,3})%\]")]
    private static partial Regex PercentRegex();
}
