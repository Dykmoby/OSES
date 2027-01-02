using System.Runtime.InteropServices;
using Raylib_cs;

namespace Oses.Shell.Services;

/// <summary>Sound samples of a music file, read from the file as they are needed. Used by one thread at a time.</summary>
internal abstract class MusicSource : IDisposable
{
    public int Rate { get; protected init; }
    public int Channels { get; protected init; }
    /// <summary>0 when the file does not tell.</summary>
    public long Frames { get; protected init; }

    /// <summary>Fewer frames than asked for: the end, or the file cannot be read any more.</summary>
    public abstract int Read(short[] buffer, int frames);
    public abstract void Seek(long frame);
    public abstract void Dispose();

    /// <summary>Null if it is not music we can play. May take a second or two: some files must be read whole to learn the length.</summary>
    public static MusicSource? Open(string path)
    {
        try { return NativeMusic.TryOpen(path); }
        catch (EntryPointNotFoundException) { return WholeMusic.TryOpen(path); }
    }
}

/// <summary>Decoders in the console's raylib (OsesMusic* in scripts/raylib-build-local.sh).</summary>
internal sealed partial class NativeMusic : MusicSource
{
    private nint _handle;

    public static MusicSource? TryOpen(string path)
    {
        nint handle = OsesMusicOpen(path, out int rate, out int channels, out long frames);
        return handle == 0 ? null : new NativeMusic { _handle = handle, Rate = rate, Channels = channels, Frames = frames };
    }

    public override int Read(short[] buffer, int frames) => OsesMusicRead(_handle, buffer, frames);
    public override void Seek(long frame) => OsesMusicSeek(_handle, frame);

    public override void Dispose()
    {
        OsesMusicClose(_handle);
        _handle = 0;
    }

    [LibraryImport("raylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OsesMusicOpen(string path, out int rate, out int channels, out long frames);
    [LibraryImport("raylib")]
    private static partial int OsesMusicRead(nint music, [Out] short[] buffer, int frames);
    [LibraryImport("raylib")]
    private static partial void OsesMusicSeek(nint music, long frame);
    [LibraryImport("raylib")]
    private static partial void OsesMusicClose(nint music);
}

/// <summary>For the PC, whose raylib is not ours: the whole file in memory.</summary>
internal sealed class WholeMusic : MusicSource
{
    private Wave _wave;
    private long _at;

    public static MusicSource? TryOpen(string path)
    {
        try
        {
            Wave wave = Raylib.LoadWaveFromMemory(Path.GetExtension(path).ToLowerInvariant(), File.ReadAllBytes(path));
            if (wave.FrameCount == 0) return null;
            Raylib.WaveFormat(ref wave, (int)wave.SampleRate, 16, (int)wave.Channels);
            return new WholeMusic { _wave = wave, Rate = (int)wave.SampleRate, Channels = (int)wave.Channels, Frames = wave.FrameCount };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public override unsafe int Read(short[] buffer, int frames)
    {
        int n = (int)Math.Min(frames, Frames - _at);
        new ReadOnlySpan<short>((short*)_wave.Data + _at * Channels, n * Channels).CopyTo(buffer);
        _at += n;
        return n;
    }

    public override void Seek(long frame) => _at = Math.Clamp(frame, 0, Frames);
    public override void Dispose() => Raylib.UnloadWave(_wave);
}
