using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Oses.Sdk;
using Oses.Shell.Input;
using Oses.Shell.Screens;
using Oses.Shell.Services;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell;

/// <summary>
/// Main loop, screen stack and the shared bars. The loop redraws only when something changed: input, a status
/// change, a finished background task or an animation. Otherwise it sleeps and only polls input (~50 Hz), so the
/// shell costs next to nothing while idle on battery.
/// </summary>
internal sealed class App : IDisposable
{
    /// <summary>Exit codes understood by the supervisor (docs/stage2-spec.md).</summary>
    public const int ExitNormal = 0, ExitRestartSystem = 10, ExitPoweredOff = 11;

    private const int IdleSleepMs = 20;
    private const double AnimationFrameInterval = 1.0 / 30;

    private readonly ShellOptions _options;
    private readonly List<Screen> _stack = [];
    private readonly InputReader _input = new();
    private readonly List<(Rectangle Rect, Act Action)> _hintRects = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ScriptRunner? _script;

    private bool _dirty = true;
    private int? _exitCode;
    private int _exitAfterFrames = -1;
    private double _lastDraw = -1;
    private int _statusRevision = -1;
    private string? _toast;
    private double _toastUntil;
    private bool _firstFrameLogged;
    private string? _pendingShot;
    private double _shotCheckedAt = double.NegativeInfinity;
    private readonly MainThreadContext _sync = new();
    private volatile bool _terminate;

    /// <summary>Exit code when the supervisor stops the shell with SIGTERM (128 + 15).</summary>
    public const int ExitTerminated = 143;

    public readonly SystemCommands Sys;
    public readonly StatusService Status;
    public readonly UpdateState Updates;
    public readonly BackupService Backups = new();
    public readonly bool FakeUpdates;

    public App(ShellOptions options)
    {
        _options = options;
        Sys = SystemCommands.Create(options.FakeSystem);
        Status = new StatusService(Sys);
        FakeUpdates = options.FakeUpdates;
        Updates = new UpdateState(options.FakeUpdates ? new FakeUpdateBackend() : new RealUpdateBackend());
        if (options.Script != null) _script = new ScriptRunner(options.Script);
    }

    public double Now => _clock.Elapsed.TotalSeconds;
    public Screen Top => _stack[^1];

    public void Invalidate() => _dirty = true;

    public void Push(Screen s)
    {
        s.App = this;
        _stack.Add(s);
        Sounds.Play(s.OpenSound);
        s.OnOpen();
        _dirty = true;
    }

    public void Pop(Screen s)
    {
        int i = _stack.IndexOf(s);
        if (i < 0) return;
        _stack.RemoveAt(i);
        Sounds.Play(s.CloseSound);
        s.OnClose();
        if (_stack.Count > 0 && i == _stack.Count) _stack[^1].OnResume();
        _dirty = true;
    }

    public T? Find<T>() where T : Screen => _stack.OfType<T>().LastOrDefault();

    /// <summary>The screens over this one, from the nearest up.</summary>
    public IReadOnlyList<Screen> Above(Screen s) => _stack[(_stack.IndexOf(s) + 1)..];

    public void Replace(Screen old, Screen next)
    {
        Pop(old);
        Push(next);
    }

    /// <summary>Finish the loop after one more frame (so a "Запуск…" or "Выключение…" picture stays on screen).</summary>
    public void Exit(int code)
    {
        _exitCode = code;
        _exitAfterFrames = 2;
        _dirty = true;
    }

    public void Toast(string text, double seconds = 3, Sfx sound = Sfx.Done)
    {
        Sounds.Play(sound);
        _toast = text;
        _toastUntil = Now + seconds;
        _dirty = true;
    }

    public int Run()
    {
        // Warnings only with --verbose: raylib DRM prints the same harmless ones on every start (card probing,
        // GetCurrentMonitor/SetWindowPosition not implemented), which would fill the journal.
        Raylib.SetTraceLogLevel(_options.Verbose ? TraceLogLevel.Info : TraceLogLevel.Error);
        // The case, the cartridges and the panels are plain shapes: 4x MSAA smooths their edges (VideoCore IV can).
        Raylib.SetConfigFlags(GamepadLayout.IsDrm ? ConfigFlags.Msaa4xHint : ConfigFlags.Msaa4xHint | ConfigFlags.VSyncHint);
        Raylib.InitWindow(Theme.Width, Theme.Height, "OSES");
        Raylib.SetExitKey(KeyboardKey.Null);
        Raylib.SetTargetFPS(60);
        if (GamepadLayout.IsDrm) Raylib.HideCursor();
        Log.Info($"window ready at {Now * 1000:0} ms (since App created)");

        Theme.Use(PaletteConfig.Load());
        Icons.Load();
        Fonts.Load();
        Log.Info($"fonts loaded at {Now * 1000:0} ms");
        // SDL mappings matter only for raylib desktop (GLFW); on DRM SetGamepadMappings is a stub.
        if (!GamepadLayout.IsDrm && OsesPaths.GamepadMappingsPath is { } mappings)
        {
            try { Raylib.SetGamepadMappings(File.ReadAllText(mappings)); }
            catch (IOException ex) { Log.Warn($"gamepad mappings: {ex.Message}"); }
        }

        GamepadConfig.Load();

        SynchronizationContext.SetSynchronizationContext(_sync);
        // SIGTERM (service stop): leave the loop so CloseWindow releases DRM and restores the console cleanly.
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; _terminate = true; });
        Push(new MainScreen());

        int tick = 0;
        while (true)
        {
            if (_terminate) { _exitCode = ExitTerminated; break; }
            if (GamepadLayout.IsDrm && InputDevicesChangedAndSettled(Now) && CanRestartForInput)
            {
                // A wireless gamepad came or went, or the USB hub was reset. raylib DRM looks for input devices only in
                // InitWindow; the console's build can look again (scripts/raylib-build-local.sh). With another build:
                // exit 0 without "launch", the supervisor restarts the shell at once.
                _inputChangedAt = -1;
                if (GamepadLayout.RescanDevices()) Log.Info("input devices changed, opened them again");
                else
                {
                    Log.Warn("input devices changed, restarting the shell");
                    _exitCode = ExitNormal;
                    break;
                }
            }
            if (!GamepadLayout.IsDrm && Raylib.WindowShouldClose()) { _exitCode ??= ExitNormal; break; }
            double now = Now;
            tick++;

            if (now - _shotCheckedAt >= 0.5)
            {
                _shotCheckedAt = now;
                if (RunFiles.TakeScreenshotRequest() is { } shot) _pendingShot = shot;
            }
            if (_sync.Pump()) _dirty = true;
            InputFrame input = _input.Read(now, ignore: _script is { Finished: false }); // somebody may be playing on this PC
            _script?.Apply(this, input, now);
            HandleHintTaps(input);
            UpdateRest(input, now);
            if (input.Any) _dirty = true;

            Screen top = Top;
            top.Update(input);
            UpdateSaverInhibit();
            if (_firstFrameLogged) Sounds.Flush(); // what the start asks for waits until the sounds are loaded

            if (Status.Revision != _statusRevision) { _statusRevision = Status.Revision; _dirty = true; }
            if (_toast != null && now >= _toastUntil) { _toast = null; _dirty = true; }

            bool animate = _stack.Any(s => s.Animating) && now - _lastDraw >= AnimationFrameInterval;
            bool frameLimit = _options.Frames is int n && tick >= n;
            bool scriptDone = _script is { Finished: true } && _options.Frames == null;
            bool finalShot = (frameLimit || scriptDone) && _options.Screenshot != null;

            // While the video output is off (Wi-Fi scan) a new frame would turn it on again.
            if (!ScreenOff && (_dirty || animate || finalShot || _pendingShot != null))
            {
                _dirty = false;
                _lastDraw = now;
                Raylib.BeginDrawing();
                DrawFrame();
                if (_pendingShot != null) { Capture(_pendingShot); _pendingShot = null; }
                if (finalShot) Capture(_options.Screenshot!);
                Raylib.EndDrawing(); // also polls input
                if (!_firstFrameLogged)
                {
                    _firstFrameLogged = true;
                    double ms = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                    Console.Error.WriteLine($"oses-shell: first frame {ms:0} ms after process start");
                    Sounds.Load();
                    Log.Info($"sounds loaded at {Now * 1000:0} ms");
                }
            }
            else
            {
                // Idle: sleep instead of raylib's WaitTime (which busy-waits part of the interval).
                Thread.Sleep(_input.DirectionHeld ? 10 : IdleSleepMs);
                Raylib.PollInputEvents();
            }

            if (frameLimit || scriptDone) { _exitCode ??= ExitNormal; break; }
            if (_exitCode != null && --_exitAfterFrames <= 0) break;
        }

        return _exitCode ?? ExitNormal;
    }

    public void RequestScreenshot(string path) => _pendingShot = path;

    // ── Input device watch (raylib DRM does not do it) ──

    private string? _inputDevices;
    private double _inputCheckedAt = double.NegativeInfinity;
    private double _inputChangedAt = -1;

    private bool CanRestartForInput =>
        _exitCode == null && !Busy && !_stack.Any(s => s is KeyboardScreen or FileEditScreen or UpdateProgressScreen);

    /// <summary>True once /dev/input/event* differs from the set at start and has not changed for a second.</summary>
    private bool InputDevicesChangedAndSettled(double now)
    {
        if (now - _inputCheckedAt >= 1)
        {
            _inputCheckedAt = now;
            string current;
            try
            {
                string[] names = Directory.GetFiles("/dev/input", "event*");
                Array.Sort(names, StringComparer.Ordinal);
                current = string.Join(",", names);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }

            if (_inputDevices == null) _inputDevices = current;
            else if (current != _inputDevices)
            {
                _inputDevices = current;
                _inputChangedAt = now;
            }
        }
        return _inputChangedAt >= 0 && now - _inputChangedAt >= 1;
    }

    private bool _saverInhibited;
    private double _inhibitUntil;

    /// <summary>
    /// No screensaver while the user waits for a command or an update: it stops this process. Nor in the second after,
    /// while the result is heard: the sound output would repeat the last 30 ms of it for as long as the saver runs.
    /// </summary>
    private void UpdateSaverInhibit()
    {
        if (_stack.Any(s => s.HoldsScreensaver)) _inhibitUntil = Now + 1;
        bool inhibit = Now < _inhibitUntil;
        if (inhibit == _saverInhibited) return;
        _saverInhibited = inhibit;
        ScreensaverConfig.SetInhibit(inhibit);
    }

    // ── A dark picture instead of the screensaver, see Screen.DrawsRest ──

    /// <summary>As SAVER_SEC in native/idle/idle.c.</summary>
    private const double RestAfter = 60, RestPlaceSeconds = 15;
    private double _activeAt, _restDrawnAt;
    private Screen? _rest;
    /// <summary>The button or the finger that ended the rest is still down.</summary>
    private bool _waking;

    private void UpdateRest(InputFrame input, double now)
    {
        Screen? keeper = _stack.Find(s => s.DrawsRest);
        if (keeper == null && !_waking)
        {
            _activeAt = now;
            SetRest(null);
            return;
        }
        bool down = input.PointerDown || _input.DirectionHeld || GamepadLayout.AnyButtonDown();
        if (down || input.Any)
        {
            _activeAt = now;
            _waking |= _rest != null;
            SetRest(null);
        }
        else if (keeper != null && now - _activeAt >= RestAfter) SetRest(keeper);
        if (_waking)
        {
            input.Clear();
            input.PointerDown = false;
            input.Swipe = default;
            _waking = down;
        }
        if (_rest != null && now - _restDrawnAt >= 1)
        {
            _restDrawnAt = now;
            _dirty = true;
        }
    }

    private void SetRest(Screen? s)
    {
        if (s == _rest) return;
        _rest = s;
        _dirty = true;
    }

    /// <summary>The video output is off, nothing is drawn (see <see cref="SystemCommands.BlankScreenAsync"/>).</summary>
    public bool ScreenOff { get; private set; }

    public void SetScreenOff(bool off)
    {
        ScreenOff = off;
        _dirty = true;
    }

    public bool Busy => _stack.Any(s => s.Animating);

    private static void Capture(string path)
    {
        Rlgl.DrawRenderBatchActive();
        Image img = Raylib.LoadImageFromScreen();
        try
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Written next to the target and renamed, so whoever waits for the file never reads half a PNG.
            string tmp = path + ".tmp.png";
            if (Raylib.ExportImage(img, tmp)) File.Move(tmp, path, overwrite: true);
            else Log.Warn($"screenshot: cannot write {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"screenshot: {ex.Message}");
        }
        finally
        {
            Raylib.UnloadImage(img);
        }
    }

    // ── Drawing ──

    private void DrawFrame()
    {
        if (_rest != null)
        {
            Raylib.ClearBackground(Color.Black);
            _rest.DrawRest((int)(Now / RestPlaceSeconds));
            return;
        }
        int baseIndex = _stack.FindLastIndex(s => !s.IsOverlay);
        if (baseIndex < 0) baseIndex = 0;
        Screen baseScreen = _stack[baseIndex];

        Raylib.ClearBackground(Theme.Ink);
        Raylib.DrawRectangleGradientV(0, 0, Theme.Width, Theme.BodyHeight, Theme.Palette.BodyTop, Theme.Palette.BodyBottom);
        (float drop, float darkness) = baseScreen.Leaving;
        if (drop > 0)
        {
            Raylib.DrawRectangle(0, Theme.BodyHeight, Theme.Width, Theme.HintBarHeight, Theme.Palette.BodyBottom);
            Rlgl.PushMatrix();
            Rlgl.Translatef(0, MathF.Round(drop), 0);
        }
        if (baseScreen.HasPanel) Draw.InsetPanel(Theme.Panel, 16);
        baseScreen.Draw();
        if (baseScreen.HasStatusBar) DrawStatusBar(baseScreen.Title, baseScreen.Badge);
        _hintRects.Clear();
        if (baseScreen.HasStatusBar || baseScreen.Hints.Count > 0) DrawHintBar(baseScreen.Hints);

        for (int i = baseIndex + 1; i < _stack.Count; i++)
        {
            if (_stack[i].Hidden) continue;
            Raylib.DrawRectangle(0, 0, Theme.Width, Theme.Height, Theme.Dim);
            _stack[i].Draw();
            if (_stack[i].Hints.Count > 0)
            {
                _hintRects.Clear();
                DrawHintBar(_stack[i].Hints);
            }
        }

        if (_toast != null) DrawToast(_toast);
        if (drop > 0) Rlgl.PopMatrix();
        if (darkness > 0) Raylib.DrawRectangle(0, 0, Theme.Width, Theme.Height, Raylib.Fade(Color.Black, darkness));
    }

    /// <summary>On the console's body: the title (or the OSES lettering without one), Wi-Fi, battery and time.</summary>
    private void DrawStatusBar(string title, Badge? badge)
    {
        OsesStatus st = Status.Current;
        const float cy = Theme.StatusY;
        float right = Theme.Width - Theme.Margin;

        Draw.TextMidRight(Fonts.Clock, st.Time.ToString("HH:mm"), right, cy, Theme.OnBody);
        right -= Draw.Width(Fonts.Clock, "00:00") + 20;

        if (st.Battery is { } bat)
        {
            right -= Draw.TextMidRight(Fonts.SmallBold, $"{bat.Percent}%", right, cy, Theme.OnBody) + 7 + 30;
            Draw.BatteryIcon(right, cy, bat.Percent, bat.Charging == true, Theme.OnBody);
            right -= 18;
        }

        (string? wifiText, int bars) = st.Wifi.State switch
        {
            "connected" => (st.Wifi.Ssid, Draw.SignalBars(st.Wifi.Signal)),
            "disconnected" => (S.WifiOff, 0),
            _ => (null, -1),
        };
        if (wifiText != null) right -= Draw.TextMidRight(Fonts.SmallBold, wifiText, right, cy, Theme.OnBody, 190) + 7;
        Draw.WifiIcon(right - 12, cy, bars, Theme.OnBody);
        right -= 24 + 20;

        if (badge is { } b)
        {
            float icon = b.Icon != null ? 24 : 0, w = b.Text.Length > 0 ? Draw.Width(Fonts.Small, b.Text) + 28 + icon : 0;
            float x = Theme.Margin + 14 + Draw.TextMid(Fonts.Title, FileUi.FitName(Fonts.Title, title, right - Theme.Margin - (w > 0 ? w + 14 : 0)), Theme.Margin, cy, Theme.OnBody);
            if (w == 0) return;
            Draw.Panel(new Rectangle(x, 11, w, 30), 15, Theme.Ink);
            if (b.Icon is { } picture) Icons.Draw(picture, x + 24, cy, b.Color);
            Draw.TextMid(Fonts.Small, b.Text, x + 14 + icon, cy, b.Color);
            return;
        }
        if (title.Length > 0)
        {
            Draw.TextMid(Fonts.Title, title, Theme.Margin, cy, Theme.OnBody, right - Theme.Margin);
            return;
        }
        Icons.Logo(Theme.Margin, 16, Theme.Palette.BodyHighlight);
        Icons.Logo(Theme.Margin, 14, Theme.Palette.Engraving);
    }

    private void DrawHintBar(IReadOnlyList<Hint> hints)
    {
        const int y = Theme.BodyHeight;
        const float cy = y + Theme.HintBarHeight / 2f;
        const float labelGap = 9;
        UiFont f = Fonts.Small;
        Raylib.DrawRectangle(0, y, Theme.Width, Theme.HintBarHeight, Theme.Ink);

        // Right to left, like console UIs: the first hint ends up at the right edge. Many hints stand closer.
        float widths = hints.Sum(h => Draw.GlyphWidth(GamepadLayout.Shown(h.Glyph)) + labelGap + Draw.Width(f, h.Label));
        float gap = hints.Count < 2 ? 0 : Math.Clamp((Theme.Width - 2 * Theme.Margin - widths) / (hints.Count - 1), 8, 30);
        float x = Theme.Width - Theme.Margin;
        foreach (Hint h in hints)
        {
            float end = x;
            Glyph glyph = GamepadLayout.Shown(h.Glyph);
            x -= Draw.TextMidRight(f, h.Label, x, cy, Theme.Text) + labelGap + Draw.GlyphWidth(glyph);
            Draw.ButtonGlyph(glyph, x, cy);
            _hintRects.Add((new Rectangle(x - gap / 2, y, end - x + gap, Theme.HintBarHeight), h.Action));
            x -= gap;
        }
    }

    private void HandleHintTaps(InputFrame input)
    {
        if (input.Tap is not { } tap || tap.Y < Theme.BodyHeight) return;
        if (!Top.HasStatusBar && _hintRects.Count == 0) return; // the screen is drawn there
        foreach ((Rectangle r, Act a) in _hintRects)
        {
            if (Raylib.CheckCollisionPointRec(tap, r))
            {
                input.Tap = null;
                input.Actions.Add(a);
                return;
            }
        }
        input.Tap = null; // taps on the empty part of the bar do nothing
    }

    private static void DrawToast(string text)
    {
        UiFont f = Fonts.SmallBold;
        float w = MathF.Min(Draw.Width(f, text) + 48, Theme.Width - 60);
        var r = new Rectangle((Theme.Width - w) / 2, Theme.BodyHeight - 66, w, 48);
        Draw.Panel(new Rectangle(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6), 15, Theme.Ink);
        Draw.Panel(r, 12, Theme.Text);
        Draw.TextCentered(f, text, new Rectangle(r.X + 20, r.Y, r.Width - 40, r.Height), Theme.Ink);
    }

    public void Dispose()
    {
        foreach (Screen s in _stack) s.OnClose();
        Status.Dispose();
        Sounds.Unload();
        Fonts.Unload();
        Icons.Unload();
        if (Raylib.IsWindowReady()) Raylib.CloseWindow();
    }
}

/// <summary>
/// Runs <c>await</c> continuations on the UI thread: they are queued and executed at the start of each tick,
/// so screens use async/await without locks.
/// </summary>
internal sealed class MainThreadContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback, object?)> _queue = new();
    private readonly object _lock = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_lock) _queue.Enqueue((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    /// <summary>Runs what is queued now; returns true if anything ran.</summary>
    public bool Pump()
    {
        bool any = false;
        for (int i = 0; i < 64; i++)
        {
            (SendOrPostCallback, object?) item;
            lock (_lock)
            {
                if (_queue.Count == 0) break;
                item = _queue.Dequeue();
            }
            item.Item1(item.Item2);
            any = true;
        }
        return any;
    }
}

/// <summary>Plays the <c>--script</c> tokens, one per tick (see <see cref="ShellOptions"/>).</summary>
internal sealed class ScriptRunner
{
    private readonly string[] _tokens;
    private int _next;
    private double _waitUntil = -1;
    private bool _waitIdle;

    public ScriptRunner(string script) =>
        _tokens = script.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool Finished => _next >= _tokens.Length && _waitUntil < 0 && !_waitIdle;

    public void Apply(App app, InputFrame input, double now)
    {
        if (_waitUntil >= 0)
        {
            if (now < _waitUntil) return;
            _waitUntil = -1;
        }
        if (_waitIdle)
        {
            if (app.Busy) return;
            _waitIdle = false;
        }
        if (_next >= _tokens.Length) return;

        string t = _tokens[_next++];
        string arg = t.Contains(':') ? t[(t.IndexOf(':') + 1)..] : "";
        string name = t.Contains(':') ? t[..t.IndexOf(':')] : t;
        switch (name.ToLowerInvariant())
        {
            case "up": input.Actions.Add(Act.Up); break;
            case "down": input.Actions.Add(Act.Down); break;
            case "left": input.Actions.Add(Act.Left); break;
            case "right": input.Actions.Add(Act.Right); break;
            case "confirm": case "cross": input.Actions.Add(Act.Confirm); break;
            case "back": case "circle": input.Actions.Add(Act.Back); break;
            case "menu": case "start": input.Actions.Add(Act.Menu); break;
            case "square": input.Actions.Add(Act.Square); break;
            case "triangle": input.Actions.Add(Act.Triangle); break;
            case "l1": input.Actions.Add(Act.L1); break;
            case "r1": input.Actions.Add(Act.R1); break;
            case "select": input.Actions.Add(Act.Select); break;
            case "r2": input.LineBreak = true; break;
            case "enter": input.EnterKey = true; input.Actions.Add(Act.Confirm); break;
            case "text": input.Typed += arg; break;
            case "tap":
                string[] xy = arg.Split(':');
                Vector2 p = new(float.Parse(xy[0]), float.Parse(xy[1]));
                input.Tap = p;
                input.PointerStart = p;
                break;
            case "wait": _waitUntil = now + double.Parse(arg) / 1000; break;
            case "idle": _waitIdle = true; break;
            case "shot": app.RequestScreenshot(Path.GetFullPath(arg)); break;
            case "quit": app.Exit(App.ExitNormal); break;
            default: Log.Warn($"script: unknown token '{t}'"); break;
        }
    }
}
