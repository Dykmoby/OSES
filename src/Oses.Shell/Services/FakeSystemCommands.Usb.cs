namespace Oses.Shell.Services;

/// <summary>
/// Sticks on the PC are the folders inside OSES_SHELL_FAKE_USB, named «id,state,file system,label»
/// (<c>7p1,rw,exfat,FLESHKA</c>). Moving a folder away pulls the stick out.
/// </summary>
internal sealed partial class FakeSystemCommands
{
    private readonly string? _usb = Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_USB") is { Length: > 0 } dir ? Path.GetFullPath(dir) : null;
    private readonly HashSet<string> _ejected = [];

    private IEnumerable<string[]> Sticks() => !Directory.Exists(_usb) ? []
        : Directory.GetDirectories(_usb).Order(StringComparer.Ordinal).Select(d => Path.GetFileName(d).Split(',')).Where(f => f.Length == 4);

    public override string UsbSignature() => string.Join(' ', Sticks().Select(f => f[0]));
    public override bool IsUsbPresent(string id) => Sticks().Any(f => f[0] == id);

    public override async Task<IReadOnlyList<UsbStick>?> ScanUsbAsync()
    {
        await Task.Delay(200);
        return [.. Sticks().Where(f => !_ejected.Contains(f[0])).Select(f =>
            ParseUsb($"{f[0]}\t{f[1]}\t{f[2]}\t{Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(f[3]))}")[0]
                with { Path = Path.Combine(_usb!, string.Join(',', f)) })];
    }

    public override bool SetUsbWritable(string id, bool on) => IsUsbPresent(id);

    public override async Task<CommandResult> EjectUsbAsync(string id)
    {
        await Task.Delay(400);
        _ejected.Add(id);
        return CommandResult.Success;
    }
}
