using System.Text.Json.Nodes;

namespace Oses.Shell.Services;

/// <summary>The volume of the console for a screen that changes it. Kept in system.json when the screen closes.</summary>
internal sealed class VolumeControl(App app)
{
    private VolumeInfo? _info;
    private int _target = -1;
    private bool _applying;

    public bool Loaded { get; private set; }
    /// <summary>False when the sound output has no volume of its own.</summary>
    public bool Exists => _info != null;
    public int Percent => _target >= 0 ? _target : _info?.Percent ?? 0;

    public async Task LoadAsync()
    {
        _info = await app.Sys.GetVolumeAsync();
        Loaded = true;
        app.Invalidate();
    }

    /// <summary>Applies the latest requested volume; what is asked for while amixer runs is done at once after it.</summary>
    /// <param name="applied">Called at the new volume.</param>
    public async Task SetAsync(int percent, Action? applied = null)
    {
        if (_info == null) return;
        _target = Math.Clamp(percent, 0, 100);
        app.Invalidate();
        if (_applying) return;
        _applying = true;
        try
        {
            while (_target != _info.Percent)
            {
                int target = _target;
                CommandResult r = await app.Sys.SetVolumeAsync(_info.Control, target);
                if (!r.Ok) { app.Toast(r.Error!, sound: Ui.Sfx.Error); break; }
                _info = _info with { Percent = target };
                applied?.Invoke();
            }
        }
        finally { _applying = false; }
    }

    public void Save()
    {
        if (_info != null && _target >= 0) RunFiles.SetSystemConfigValue("volume", JsonValue.Create(_target));
    }
}
