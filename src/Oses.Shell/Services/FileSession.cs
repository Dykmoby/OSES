using Oses.Update;

namespace Oses.Shell.Services;

/// <summary>What is being carried to another folder.</summary>
/// <param name="What">«3 файла».</param>
internal sealed record PasteJob(IReadOnlyList<FileItem> Items, bool Move, string What);

internal sealed record FilePlace(string Path, string Name, Ui.Icon Icon);

/// <summary>Shared by the screens of the file manager from its opening to its closing.</summary>
internal sealed class FileSession
{
    private readonly Dictionary<string, string> _packageNames = [];

    public FileStore Store { get; } = new();
    /// <summary>Set while the user is choosing where to put it.</summary>
    public PasteJob? Paste { get; set; }
    /// <summary>The first one is the user's own folder, the others are only for reading.</summary>
    public IReadOnlyList<FilePlace> Places { get; }

    public FileSession()
    {
        string data = Store.DataDir;
        Places =
        [
            new(Store.Root, S.MyFiles, Ui.Icon.Folder),
            new(Path.Combine(data, "games"), S.Games, Ui.Icon.Pad),
            new(Path.Combine(data, "saves"), S.Saves, Ui.Icon.Saves),
            new(Path.Combine(data, "system"), S.FilesSystem, Ui.Icon.Chip),
        ];
        foreach (InstalledPackage p in PackageCatalog.LoadGames()) _packageNames[p.Id] = p.Name;
    }

    /// <summary>Folders of the games and of their saves are shown under the names of the games.</summary>
    public string NameOf(string path)
    {
        if (Places.FirstOrDefault(p => p.Path == path) is { } place) return place.Name;
        string name = Path.GetFileName(path);
        return Path.GetDirectoryName(path) is { } parent && (parent == Places[1].Path || parent == Places[2].Path)
            && _packageNames.TryGetValue(name, out string? game) ? game : name;
    }

    /// <summary>The names from the place down to this folder.</summary>
    public IReadOnlyList<string> PathOf(string folder)
    {
        var parts = new List<string>();
        for (string? p = folder; p != null && p != Store.DataDir; p = Path.GetDirectoryName(p)) parts.Insert(0, NameOf(p));
        return parts;
    }
}
