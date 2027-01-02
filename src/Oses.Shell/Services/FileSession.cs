using Oses.Update;

namespace Oses.Shell.Services;

/// <summary>What is being carried to another folder.</summary>
/// <param name="What">«3 файла».</param>
internal sealed record PasteJob(IReadOnlyList<FileItem> Items, bool Move, string What);

/// <param name="Writable">Things can be put there.</param>
internal sealed record FilePlace(string Path, string Name, Ui.Icon Icon, bool Writable = false, UsbStick? Stick = null)
{
    /// <summary>A stick in a format that cannot be read has no folder to open.</summary>
    public bool Opens => Stick is not { State: UsbState.Unknown or UsbState.Bad };
}

/// <summary>Shared by the screens of the file manager from its opening to its closing.</summary>
internal sealed class FileSession
{
    private readonly Dictionary<string, string> _packageNames = [];
    private readonly SystemCommands _sys;
    private readonly FilePlace _mine;
    private readonly FilePlace[] _others;
    private readonly string _games, _saves;
    private string? _signature;

    public FileStore Store { get; } = new();
    /// <summary>Set while the user is choosing where to put it.</summary>
    public PasteJob? Paste { get; set; }
    /// <summary>The user's own folder, the sticks, and what is only for reading. Writable ones come first.</summary>
    public IReadOnlyList<FilePlace> Places { get; set; }

    public FileSession(SystemCommands sys)
    {
        _sys = sys;
        string data = Store.DataDir;
        (_games, _saves) = (Path.Combine(data, "games"), Path.Combine(data, "saves"));
        _mine = new(Store.Root, S.MyFiles, Ui.Icon.Folder, Writable: true);
        _others =
        [
            new(_games, S.Games, Ui.Icon.Pad),
            new(_saves, S.Saves, Ui.Icon.Saves),
            new(Path.Combine(data, "system"), S.FilesSystem, Ui.Icon.Chip),
        ];
        Places = [_mine, .. _others];
        foreach (InstalledPackage p in PackageCatalog.LoadGames()) _packageNames[p.Id] = p.Name;
    }

    /// <summary>Something was plugged in or pulled out since the last <see cref="ScanAsync"/>.</summary>
    public bool SticksChanged() => _sys.UsbSignature() != _signature;

    /// <summary>
    /// Looks at the sticks again. The caller puts the result into <see cref="Places"/>: the scan takes seconds, and
    /// the cursor moves meanwhile. Null when nothing has changed.
    /// </summary>
    public async Task<IReadOnlyList<FilePlace>?> ScanAsync()
    {
        string signature = await Task.Run(_sys.UsbSignature);
        if (signature.Length == 0 && _signature == null)
        {
            _signature = signature; // the usual case: no sticks at all
            return null;
        }
        if (await _sys.ScanUsbAsync() is not { } sticks) return null; // tried again in a second
        _signature = signature;
        List<FilePlace> before = [.. Places.Where(p => p.Stick != null)];
        List<FilePlace> now = [.. sticks.OrderBy(s => s.State).Select(s =>
            new FilePlace(s.Path, s.Label.Length > 0 ? s.Label : S.UsbStick, Ui.Icon.Usb, s.State == UsbState.Ready, s))];
        List<FilePlace> added = [.. now.Where(p => before.All(b => b.Path != p.Path))];
        Store.Drives = [.. now.Where(p => p.Writable).Select(p =>
            new FileDrive(p.Path, p.Stick!.FileSystem, on => _sys.SetUsbWritable(p.Stick.Id, on)))];
        if (added.Any(p => p.Writable))
            await Task.Run(() =>
            {
                // A shell that was killed in the middle of a copy has left the stick open, and maybe half a copy on it.
                Store.CleanDrives();
                foreach (FilePlace p in added.Where(p => p.Writable)) _sys.SetUsbWritable(p.Stick!.Id, false);
            });
        return [_mine, .. now, .. _others];
    }

    public Task<CommandResult> EjectAsync(FilePlace place) => _sys.EjectUsbAsync(place.Stick!.Id);

    /// <summary>The stick of this path, or null for the card.</summary>
    public FilePlace? StickOf(string path) =>
        Places.FirstOrDefault(p => p.Stick != null && (path == p.Path || path.StartsWith(p.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal)));

    /// <summary>One of these is on a stick that is not in any more: that is why it failed.</summary>
    public bool IsPulledOut(params IEnumerable<string> paths) =>
        paths.Select(StickOf).Any(p => p != null && !_sys.IsUsbPresent(p.Stick!.Id));

    /// <summary>The same plugging of the stick still lasts: put in again, it is another place.</summary>
    public bool IsIn(FilePlace stick) => Places.Any(p => p.Path == stick.Path) && _sys.IsUsbPresent(stick.Stick!.Id);

    /// <summary>Folders of the games and of their saves are shown under the names of the games.</summary>
    public string NameOf(string path)
    {
        if (Places.FirstOrDefault(p => p.Path == path) is { } place) return place.Name;
        string name = Path.GetFileName(path);
        return Path.GetDirectoryName(path) is { } parent && (parent == _games || parent == _saves)
            && _packageNames.TryGetValue(name, out string? game) ? game : name;
    }

    /// <summary>The names from the place down to this folder.</summary>
    public IReadOnlyList<string> PathOf(string folder)
    {
        var parts = new List<string>();
        string? end = StickOf(folder) is { } stick ? Path.GetDirectoryName(stick.Path) : Store.DataDir;
        for (string? p = folder; p != null && p != end; p = Path.GetDirectoryName(p)) parts.Insert(0, NameOf(p));
        return parts;
    }
}
