using System.Globalization;
using System.Text;

namespace Oses.Shell.Services;

internal enum UsbState { Ready, ReadOnly, Unknown, Bad }

/// <param name="Id">«number of the plugging»p«partition»: another stick never gets the same one.</param>
/// <param name="FileSystem">vfat, exfat, ntfs; for <see cref="UsbState.Unknown"/> what was found, maybe nothing.</param>
internal sealed record UsbStick(string Id, UsbState State, string FileSystem, string Label, string Path);

/// <summary>
/// USB sticks, through <c>system/oses-usb</c> (root). They are mounted read-only and are writable only while
/// something is being changed, so a stick that is pulled out without ejecting stays whole.
/// </summary>
internal partial class SystemCommands
{
    private const string UsbTool = "/usr/local/sbin/oses-usb", UsbMounts = "/run/oses-usb", BlockDevices = "/sys/class/block";

    /// <summary>Changes when a stick is plugged in or pulled out. Costs a few reads of sysfs, unlike a scan.</summary>
    public virtual string UsbSignature()
    {
        var s = new StringBuilder();
        try
        {
            foreach (string device in Directory.GetFileSystemEntries(BlockDevices, "sd*").Order(StringComparer.Ordinal))
                s.Append(Path.GetFileName(device)).Append(':').Append(ReadLine(device, "diskseq")).Append(':').Append(ReadLine(device, "size")).Append(' ');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return s.ToString();
    }

    public virtual bool IsUsbPresent(string id)
    {
        string seq = id[..id.IndexOf('p')];
        try { return Directory.GetFileSystemEntries(BlockDevices, "sd*").Any(d => ReadLine(d, "diskseq") == seq); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string ReadLine(string device, string file)
    {
        try { return File.ReadAllText(Path.Combine(device, file)).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Mounts the new ones and lets go of those pulled out. Null when it failed.</summary>
    public virtual async Task<IReadOnlyList<UsbStick>?> ScanUsbAsync()
    {
        ProcessResult r = await RunUsbAsync("scan");
        return r.Code == 0 ? ParseUsb(r.Out) : null;
    }

    internal static List<UsbStick> ParseUsb(string output)
    {
        var sticks = new List<UsbStick>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = line.Split('\t');
            if (f.Length < 4) continue;
            UsbState state = f[1] switch { "rw" => UsbState.Ready, "ro" => UsbState.ReadOnly, "bad" => UsbState.Bad, _ => UsbState.Unknown };
            sticks.Add(new UsbStick(f[0], state, f[2], DecodeLabel(f[3]), $"{UsbMounts}/{f[0]}"));
        }
        return sticks;
    }

    /// <summary>UTF-8, or else the code page 866 in which a Russian Windows writes the labels of FAT.</summary>
    internal static string DecodeLabel(string hex)
    {
        byte[] bytes;
        try { bytes = Convert.FromHexString(hex); }
        catch (FormatException) { return ""; }
        string label;
        try { label = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            label = string.Concat(bytes.Select(b => b switch
            {
                < 0x80 => (char)b,
                <= 0xAF => (char)('А' + b - 0x80),
                >= 0xE0 and <= 0xEF => (char)('р' + b - 0xE0),
                0xF0 => 'Ё',
                0xF1 => 'ё',
                _ => '_',
            }));
        }
        return string.Concat(label.Where(c => !char.IsControl(c))).Trim();
    }

    /// <summary>Blocks: called in the middle of a file operation, on its thread.</summary>
    public virtual bool SetUsbWritable(string id, bool on) => RunUsbAsync(on ? "rw" : "ro", id).GetAwaiter().GetResult().Code == 0;

    public virtual async Task<CommandResult> EjectUsbAsync(string id)
    {
        ProcessResult r = await RunUsbAsync("eject", id);
        return r.Code == 0 ? CommandResult.Success : new CommandResult(r.Code == 4 ? S.UsbBusy : ErrorText(r));
    }

    /// <summary>A minute: a slow stick may have a lot to write out.</summary>
    private static async Task<ProcessResult> RunUsbAsync(params string[] args)
    {
        ProcessResult r = await RunAsync("sudo", ["-n", UsbTool, .. args], TimeSpan.FromMinutes(1), CancellationToken.None).ConfigureAwait(false);
        if (r.Code != 0) Log.Warn(string.Create(CultureInfo.InvariantCulture, $"oses-usb {string.Join(' ', args)}: {r.Code} {(r.Out + r.Err).Trim()}"));
        return r;
    }
}
