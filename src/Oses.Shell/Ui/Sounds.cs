using System.Reflection;
using Oses.Shell.Services;
using Raylib_cs;

namespace Oses.Shell.Ui;

/// <summary>Sounds from tools/Sounds/build.py. When one tick asks for several, the last of them in this order is heard.</summary>
internal enum Sfx
{
    None,
    /// <summary>The selection moved.</summary>
    Move,
    /// <summary>The cartridges moved by one.</summary>
    Slide,
    /// <summary>A key of the on-screen keyboard.</summary>
    Key,
    /// <summary>A screen closed, something was cancelled.</summary>
    Back,
    /// <summary>A screen opened, something was chosen.</summary>
    Confirm,
    /// <summary>A command finished well.</summary>
    Done,
    Error,
    /// <summary>The whole launch animation, see <see cref="LaunchAnimation"/>.</summary>
    Insert,
}

/// <summary>
/// The shell's sounds, embedded as WAV. <see cref="Play"/> only notes the request, <see cref="Flush"/> plays at most one
/// per tick: closing a dialog, starting its command and showing the result is one sound, not three.
/// Without a sound device (or while a broken one fails to open) everything here silently does nothing.
/// </summary>
internal static class Sounds
{
    private static readonly Dictionary<Sfx, Sound> Loaded = [];
    private static Sfx _pending;
    private static bool _open;

    public static bool IsOpen => _open;

    /// <summary>
    /// Opens the sound device. Takes a while, so it is called after the first frame. It stays open until the shell exits,
    /// though mixing silence costs about 3% of a core: when the HDMI stream starts anew, the screen is mute for some seconds.
    /// The stream also goes on while the screensaver holds the shell stopped; what is missed then is skipped by our patch
    /// of miniaudio (scripts/raylib-build-local.sh).
    /// </summary>
    public static void Load()
    {
        Raylib.InitAudioDevice();
        _open = Raylib.IsAudioDeviceReady();
        if (!_open)
        {
            Log.Warn("no sound device, the shell stays silent");
            return;
        }
        foreach (Sfx sfx in Enum.GetValues<Sfx>())
        {
            if (sfx == Sfx.None) continue;
            string name = sfx.ToString().ToLowerInvariant() + ".wav";
            using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new InvalidOperationException(name + " is not embedded");
            var wav = new byte[s.Length];
            s.ReadExactly(wav);
            Wave wave = Raylib.LoadWaveFromMemory(".wav", wav);
            Loaded[sfx] = Raylib.LoadSoundFromWave(wave);
            Raylib.UnloadWave(wave);
        }
    }

    public static void Play(Sfx sfx)
    {
        if (sfx > _pending) _pending = sfx;
    }

    /// <summary>Called every tick.</summary>
    public static void Flush()
    {
        Sfx sfx = _pending;
        _pending = Sfx.None;
        if (sfx == Sfx.None || !_open) return;
        Log.Info($"sound {sfx}");
        Raylib.PlaySound(Loaded[sfx]);
    }

    /// <summary>Closes the device: the HDMI output takes one program at a time, the game opens it next.</summary>
    public static void Unload()
    {
        if (!_open) return;
        _open = false;
        foreach (Sound s in Loaded.Values) Raylib.UnloadSound(s);
        Raylib.CloseAudioDevice();
    }
}
