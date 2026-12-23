using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using Oses.Sdk;
using Oses.Shell.Input;
using Oses.Shell.Ui;
using Oses.Update;
using Raylib_cs;

namespace Oses.Shell.Screens;

internal sealed class AboutScreen : Screen
{
    private readonly List<(string Key, string Value)> _rows = [];

    public override string Title => S.AboutTitle;
    public override IReadOnlyList<Hint> Hints => [new(Glyph.Circle, S.Back, Act.Back)];

    public override void OnOpen()
    {
        InstalledPackage? sys = PackageCatalog.LoadSystem();
        string sysVersion = sys?.CurrentVersion is { } v ? v + (sys.Pending ? S.AboutPending : "") : S.AboutNotInstalled;
        _rows.Add((S.AboutSystem, sysVersion));
        _rows.Add((S.AboutShell, ShellVersion()));
        _rows.Add((S.AboutIp, IpAddresses() ?? S.AboutNoIp));
        _rows.Add((S.AboutFree, FreeSpace()));
        _rows.Add((S.AboutUptime, S.Uptime(Uptime())));
        _rows.Add((S.AboutTimeZone, App.Status.Current.TimeZone ?? S.Unknown));
    }

    public override void Update(InputFrame input)
    {
        if (input.Has(Act.Back) || input.Has(Act.Confirm)) Close();
    }

    public override void Draw()
    {
        Rectangle area = Theme.Content;
        const float rowH = Theme.RowHeight;
        for (int i = 0; i < _rows.Count; i++)
        {
            float cy = area.Y + 9 + i * rowH + rowH / 2;
            float keyW = Ui.Draw.TextMid(Fonts.Body, _rows[i].Key, area.X + 16, cy, Theme.TextDim);
            Ui.Draw.TextMidRight(Fonts.Body, _rows[i].Value, area.X + area.Width - 16, cy, Theme.Text, area.Width - 32 - keyW - 24);
            if (i < _rows.Count - 1)
                Raylib.DrawRectangle((int)area.X, (int)(cy + rowH / 2) - 1, (int)area.Width, 1, Theme.Separator);
        }
    }

    private static string ShellVersion()
    {
        string? v = typeof(AboutScreen).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (v == null) return S.Unknown;
        int plus = v.IndexOf('+');
        return plus > 0 && v.Length > plus + 8 ? v[..(plus + 8)] : v; // version + short commit hash
    }

    private static string? IpAddresses()
    {
        try
        {
            var ips = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .Distinct()
                .Take(2)
                .ToList();
            return ips.Count > 0 ? string.Join(", ", ips) : null;
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static string FreeSpace()
    {
        try
        {
            string dir = OsesPaths.DataDir;
            var drive = new DriveInfo(Directory.Exists(dir) ? Path.GetFullPath(dir) : "/");
            return $"{S.Size(drive.AvailableFreeSpace)} / {S.Size(drive.TotalSize)}";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return S.Unknown;
        }
    }

    private static TimeSpan Uptime()
    {
        try
        {
            if (File.Exists("/proc/uptime"))
            {
                string first = File.ReadAllText("/proc/uptime").Split(' ')[0];
                return TimeSpan.FromSeconds(double.Parse(first, CultureInfo.InvariantCulture));
            }
        }
        catch (Exception ex) when (ex is IOException or FormatException) { }
        return TimeSpan.FromMilliseconds(Environment.TickCount64);
    }
}
