using System.Diagnostics;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Services;

/// <summary>
/// Plays one file at a time. A thread of its own reads and decodes half a second ahead of what is heard and another one
/// is always ready, so neither a slow card nor a busy picture is heard. Everything public is for the UI thread and
/// never waits for the file.
/// </summary>
internal sealed class MusicPlayer : IDisposable
{
    private const double ChunkSeconds = 0.5;
    /// <summary>While the place is being looked for, the file waits for the last word.</summary>
    private const double SettleSeconds = 0.25;

    private readonly Action _ended, _failed, _changed;
    private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    private readonly AutoResetEvent _wake = new(false);

    // ── Under the lock, as is every call about the stream ──
    private readonly Lock _lock = new();
    private string? _path;
    /// <summary>Changes with every file: news of the one before must not be taken for news of this one.</summary>
    private int _id;
    private bool _closing, _paused, _loaded, _finished;
    private AudioStream _stream;
    private bool _hasStream;
    private double _seekTo = -1;
    private long _seekDue;
    private double _duration;
    /// <summary>The piece that is heard now, in seconds of the file, and when it began to be heard.</summary>
    private double _from, _to;
    private long _since;

    // ── Of the thread ──
    private MusicSource? _source;
    private short[] _chunk = [];
    private int _chunkFrames, _chunkSize, _written;
    private bool _chunkReady, _atEnd;
    private long _at;
    private (double From, double To) _last;
    private int _openId;

    /// <param name="ended">The file has been played to the end.</param>
    /// <param name="failed">It cannot be played.</param>
    /// <param name="changed">It has been opened, its length is known.</param>
    public MusicPlayer(Action ended, Action failed, Action changed)
    {
        (_ended, _failed, _changed) = (ended, failed, changed);
        new Thread(Run) { IsBackground = true, Name = "music" }.Start();
    }

    public bool Paused { get { lock (_lock) return _paused; } }
    /// <summary>Opened; false also while the next one is being opened.</summary>
    public bool Loaded { get { lock (_lock) return _loaded; } }
    public double Position { get { lock (_lock) return PositionLocked(); } }
    /// <summary>0 when unknown. For a long MP3 that does not tell its length it is an estimate.</summary>
    public double Duration { get { lock (_lock) return _duration > 0 ? Math.Max(_duration, PositionLocked()) : 0; } }

    private double PositionLocked() =>
        _seekTo >= 0 ? _seekTo : _paused || !_loaded ? _from : Math.Min(_from + Stopwatch.GetElapsedTime(_since).TotalSeconds, _to);

    public void Play(string path)
    {
        lock (_lock)
        {
            _path = path;
            _id++;
            _paused = _loaded = false;
            _seekTo = -1;
            _from = _to = _duration = 0;
            UnloadStream();
        }
        _wake.Set();
    }

    public void SetPaused(bool on)
    {
        lock (_lock)
        {
            if (on == _paused) return;
            _from = PositionLocked();
            _since = Stopwatch.GetTimestamp();
            _paused = on;
            if (_hasStream && on) Raylib.PauseAudioStream(_stream);
            else if (_hasStream && _seekTo < 0) Raylib.ResumeAudioStream(_stream);
        }
        _wake.Set();
    }

    /// <param name="settle">More may follow: the button is held, the finger is still on the bar.</param>
    public void Seek(double seconds, bool settle)
    {
        lock (_lock)
        {
            if (!_loaded) return;
            if (_duration > 0) seconds = Math.Min(seconds, _duration - 1);
            _seekTo = Math.Max(0, seconds);
            _seekDue = Stopwatch.GetTimestamp() + (settle ? (long)(SettleSeconds * Stopwatch.Frequency) : 0);
            Raylib.PauseAudioStream(_stream);
        }
        _wake.Set();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _closing = true;
            _loaded = false;
            UnloadStream(); // here: the thread may be busy with the file when the sound device closes
        }
        _wake.Set();
    }

    private void UnloadStream()
    {
        if (!_hasStream) return;
        _hasStream = false;
        Raylib.StopAudioStream(_stream);
        Raylib.UnloadAudioStream(_stream);
    }

    // ── The thread ──

    private void Run()
    {
        while (true)
        {
            string? path;
            double seek = -1;
            bool rests;
            lock (_lock)
            {
                if (_closing) break;
                if (_path != null) _openId = _id;
                (path, _path) = (_path, null);
                if (path == null && _seekTo >= 0 && Stopwatch.GetTimestamp() >= _seekDue) seek = _seekTo;
                rests = !_hasStream || _finished || _paused;
                if (_seekTo >= 0) rests = false;
            }
            if (path != null) Open(path);
            else if (seek >= 0) SeekTo(seek);
            else if (_source != null)
            {
                Feed();
                _wake.WaitOne(rests ? Timeout.Infinite : 40);
            }
            else _wake.WaitOne();
        }
        _source?.Dispose();
    }

    private void Open(string path)
    {
        _source?.Dispose();
        _source = null;
        long started = Stopwatch.GetTimestamp();
        MusicSource? source = Sounds.IsOpen ? MusicSource.Open(path) : null;
        lock (_lock)
        {
            if (_closing || _path != null)
            {
                source?.Dispose();
                return;
            }
            if (source != null)
            {
                _source = source;
                _chunkSize = (int)(source.Rate * ChunkSeconds);
                _chunk = new short[_chunkSize * source.Channels];
                _duration = (double)source.Frames / source.Rate;
                Raylib.SetAudioStreamBufferSizeDefault(_chunkSize);
                _stream = Raylib.LoadAudioStream((uint)source.Rate, 16, (uint)source.Channels);
                _hasStream = _loaded = true;
                Begin(0);
            }
        }
        if (source == null)
        {
            Log.Warn($"music: cannot play {path}");
            Report(_failed);
            return;
        }
        Log.Info($"music: {path}, {source.Rate} Hz, {source.Channels} ch, {_duration:0} s, opened in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        Report(_changed);
    }

    private void SeekTo(double seconds)
    {
        long frame = (long)(seconds * _source!.Rate);
        _source.Seek(frame);
        lock (_lock)
        {
            if (_closing || _path != null || _seekTo != seconds) return; // somewhere else already
            _seekTo = -1;
            Begin(frame);
        }
    }

    /// <summary>Under the lock: what was in the stream is forgotten, it waits for the samples from this place.</summary>
    private void Begin(long frame)
    {
        _at = frame;
        _written = 0;
        _chunkReady = _atEnd = _finished = false;
        _from = _to = (double)frame / _source!.Rate;
        Raylib.PlayAudioStream(_stream);
        if (_paused) Raylib.PauseAudioStream(_stream);
    }

    /// <summary>Fills the free halves of the stream's buffer; after the end of the file with silence, until the end is heard.</summary>
    private void Feed()
    {
        while (true)
        {
            if (!_chunkReady)
            {
                _chunkFrames = _atEnd ? 0 : _source!.Read(_chunk, _chunkSize);
                if (_chunkFrames < _chunkSize) _atEnd = true;
                _chunkReady = true;
            }
            lock (_lock)
            {
                if (_closing || _path != null || _seekTo >= 0 || _finished || !_hasStream) return;
                if (_atEnd && _written > 0 && !_paused && _chunkFrames == 0 && PositionLocked() >= (double)_at / _source!.Rate)
                {
                    _finished = true;
                    break;
                }
                if (!Raylib.IsAudioStreamProcessed(_stream)) return;
                unsafe
                {
                    fixed (short* data = _chunk) Raylib.UpdateAudioStream(_stream, data, _chunkFrames);
                }
                _chunkReady = false;
                (double From, double To) now = ((double)_at / _source!.Rate, (double)(_at + _chunkFrames) / _source.Rate);
                _at += _chunkFrames;
                // A half is free when the other one begins to be heard: that is the piece before this one.
                if (_written != 1)
                {
                    (_from, _to) = _written == 0 ? now : _last;
                    _since = Stopwatch.GetTimestamp();
                }
                _written++;
                _last = now;
            }
        }
        Report(_ended);
    }

    private void Report(Action what)
    {
        int id = _openId;
        _ui.Post(_ =>
        {
            lock (_lock)
                if (_closing || _id != id) return;
            what();
        }, null);
    }
}
