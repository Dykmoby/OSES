// RaylibProbe: проверка Raylib-cs 8.1.0 на ПК (окно 800x480) и на консоли (PLATFORM_DRM, без X11).
// Рисует текст кириллицей, живое состояние всех геймпадов/тача/мыши, fps; пишет всё в stdout.
//
//   RaylibProbe [--frames N] [--screenshot file.png] [--fps N] [--font file.ttf]
//   Переменные: PROBE_FRAMES, PROBE_SCREENSHOT, PROBE_FPS (то же, что аргументы; аргументы главнее).
//   --fps 0 = без ограничения (замер скорости).
using System.Diagnostics;
using System.Numerics;
using Raylib_cs;

internal static class Program
{
    private const int W = 800, H = 480;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime;

    private static long ProcMs() => (long)(DateTime.Now - ProcessStart).TotalMilliseconds;

    private static void Log(string s) => Console.WriteLine($"[probe +{ProcMs(),5} ms] {s}");

    private static string ReadProc(string key)
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith(key, StringComparison.Ordinal)) return line[(key.Length)..].Trim();
        }
        catch { }
        return "n/a";
    }

    private static string? Arg(string[] args, string name, string env)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return Environment.GetEnvironmentVariable(env);
    }

    private static int[] Codepoints()
    {
        var list = new List<int>();
        for (int c = 0x20; c <= 0x7E; c++) list.Add(c);        // Latin
        for (int c = 0xA0; c <= 0xFF; c++) list.Add(c);        // Latin-1
        for (int c = 0x400; c <= 0x4FF; c++) list.Add(c);      // Cyrillic
        foreach (int c in new[] { 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2026, 0x2116,
                                  0x2190, 0x2191, 0x2192, 0x2193, 0x00D7 })
            list.Add(c);
        return list.ToArray();
    }

    private static readonly string[] ButtonNames =
    {
        "unknown", "LF-Up", "LF-Right", "LF-Down", "LF-Left",
        "RF-Up", "RF-Right", "RF-Down", "RF-Left",
        "L1", "L2", "R1", "R2", "Sel(ML)", "Mode(M)", "Start(MR)", "L3", "R3",
    };

    private static readonly string[] AxisNames = { "LX", "LY", "RX", "RY", "LT", "RT" };

    public static int Main(string[] args)
    {
        int maxFrames = int.TryParse(Arg(args, "--frames", "PROBE_FRAMES"), out var f) ? f : -1;
        string? shot = Arg(args, "--screenshot", "PROBE_SCREENSHOT");
        int targetFps = int.TryParse(Arg(args, "--fps", "PROBE_FPS"), out var tf) ? tf : 60;
        string fontPath = Arg(args, "--font", "PROBE_FONT")
            ?? Path.Combine(AppContext.BaseDirectory, "assets", "PTSans-Regular.ttf");

        Log($"start, pid={Environment.ProcessId}, frames={maxFrames}, fps={targetFps}, font={fontPath}, rss={ReadProc("VmRSS:")}");

        Raylib.SetConfigFlags(ConfigFlags.VSyncHint);
        Raylib.InitWindow(W, H, "OSES RaylibProbe");
        Log($"InitWindow done: screen={Raylib.GetScreenWidth()}x{Raylib.GetScreenHeight()} render={Raylib.GetRenderWidth()}x{Raylib.GetRenderHeight()} " +
            $"monitors={Raylib.GetMonitorCount()} refresh={Raylib.GetMonitorRefreshRate(0)}");
        if (targetFps > 0) Raylib.SetTargetFPS(targetFps);
        Raylib.SetExitKey(KeyboardKey.Null);

        var cps = Codepoints();
        Font font;
        if (File.Exists(fontPath))
        {
            font = Raylib.LoadFontEx(fontPath, 22, cps, cps.Length);
            Raylib.SetTextureFilter(font.Texture, TextureFilter.Bilinear);
            Log($"font loaded: glyphs={font.GlyphCount}, base={font.BaseSize}, ready={Raylib.IsFontValid(font)}");
        }
        else
        {
            font = Raylib.GetFontDefault();
            Log("font file NOT found, using default font (no Cyrillic)");
        }

        var prevPad = new bool[4, 18];
        var prevAxis = new float[4, 6];
        var padSeen = new bool[4];
        bool prevMouse = false;
        int prevTouch = 0;
        string lastKey = "-";
        long firstFrameMs = -1;
        int frame = 0;
        double fpsAcc = 0; int fpsN = 0;
        var swTotal = Stopwatch.StartNew();
        var white = Color.White; var gray = new Color(150, 150, 150, 255); var green = new Color(80, 220, 120, 255);
        var yellow = new Color(255, 220, 80, 255);
        var bg = new Color(20, 24, 40, 255);

        void T(string s, float x, float y, Color c, float size = 20f) =>
            Raylib.DrawTextEx(font, s, new Vector2(x, y), size, 0, c);

        while (!Raylib.WindowShouldClose())
        {
            // ---- события в лог ----
            for (int p = 0; p < 4; p++)
            {
                bool avail = Raylib.IsGamepadAvailable(p);
                if (avail != padSeen[p])
                {
                    padSeen[p] = avail;
                    Log(avail
                        ? $"gamepad {p} appeared: '{Raylib.GetGamepadName_(p)}', axes={Raylib.GetGamepadAxisCount(p)}"
                        : $"gamepad {p} gone");
                }
                if (!avail) continue;
                for (int b = 1; b < 18; b++)
                {
                    bool d = Raylib.IsGamepadButtonDown(p, (GamepadButton)b);
                    if (d != prevPad[p, b]) { prevPad[p, b] = d; Log($"pad{p} {ButtonNames[b]} (raylib {b}) {(d ? "DOWN" : "UP")}"); }
                }
                for (int a = 0; a < Math.Min(6, Raylib.GetGamepadAxisCount(p)); a++)
                {
                    float v = Raylib.GetGamepadAxisMovement(p, (GamepadAxis)a);
                    if (MathF.Abs(v - prevAxis[p, a]) > 0.25f) { prevAxis[p, a] = v; Log($"pad{p} axis {AxisNames[a]} ({a}) = {v:F2}"); }
                }
            }
            bool mDown = Raylib.IsMouseButtonDown(MouseButton.Left);
            int tc = Raylib.GetTouchPointCount();
            if (mDown != prevMouse) { prevMouse = mDown; var mp = Raylib.GetMousePosition(); Log($"mouse left {(mDown ? "DOWN" : "UP")} at {mp.X:F0},{mp.Y:F0}"); }
            if (tc != prevTouch)
            {
                prevTouch = tc;
                var sb = new System.Text.StringBuilder($"touch points={tc}");
                for (int i = 0; i < tc; i++) { var tp = Raylib.GetTouchPosition(i); sb.Append($" [id{Raylib.GetTouchPointId(i)} {tp.X:F0},{tp.Y:F0}]"); }
                Log(sb.ToString());
            }
            int key;
            while ((key = Raylib.GetKeyPressed()) != 0) { lastKey = $"key {key}"; Log($"keyboard {lastKey}"); }

            // ---- рисование ----
            Raylib.BeginDrawing();
            Raylib.ClearBackground(bg);
            float fps = Raylib.GetFPS();
            T("OSES RaylibProbe — Привет, мир! Ёё Ъъ Щщ Ыы Жж. ABC abc 0123", 10, 6, white, 24);
            T($"кадр {frame}   fps {fps:F0}   t {Clock.Elapsed.TotalSeconds:F1} с   экран {Raylib.GetScreenWidth()}x{Raylib.GetScreenHeight()}", 10, 36, yellow);

            float y = 66;
            for (int p = 0; p < 4; p++)
            {
                if (!Raylib.IsGamepadAvailable(p)) { T($"pad{p}: нет", 10, y, gray); y += 22; continue; }
                T($"pad{p}: {Raylib.GetGamepadName_(p)}  осей {Raylib.GetGamepadAxisCount(p)}", 10, y, green);
                y += 22;
                var axes = new System.Text.StringBuilder();
                for (int a = 0; a < Math.Min(6, Raylib.GetGamepadAxisCount(p)); a++)
                    axes.Append($"{AxisNames[a]}={Raylib.GetGamepadAxisMovement(p, (GamepadAxis)a),5:F2} ");
                T(axes.ToString(), 24, y, white, 18); y += 20;
                var btns = new System.Text.StringBuilder();
                for (int b = 1; b < 18; b++)
                    if (Raylib.IsGamepadButtonDown(p, (GamepadButton)b)) btns.Append(ButtonNames[b]).Append(' ');
                T("кнопки: " + (btns.Length == 0 ? "-" : btns.ToString()), 24, y, yellow, 18); y += 24;
            }

            var m = Raylib.GetMousePosition();
            T($"мышь {m.X:F0},{m.Y:F0}  LMB {(mDown ? "ВНИЗУ" : "-")}  касаний {tc}  {lastKey}", 10, 440, white, 18);
            Raylib.DrawCircleLines((int)m.X, (int)m.Y, 14, mDown ? green : gray);
            for (int i = 0; i < tc; i++)
            {
                var tp = Raylib.GetTouchPosition(i);
                Raylib.DrawCircle((int)tp.X, (int)tp.Y, 22, new Color(255, 80, 80, 160));
                T($"{i}", tp.X - 5, tp.Y - 11, white);
            }
            if (shot != null && maxFrames > 0 && frame + 1 >= maxFrames)
            {
                // снимаем последний кадр до EndDrawing (после свопа задний буфер хранит предыдущий кадр);
                // TakeScreenshot кладёт файл в рабочую папку и не принимает путь, поэтому читаем экран сами
                Rlgl.DrawRenderBatchActive();
                var img = Raylib.LoadImageFromScreen();
                bool ok = Raylib.ExportImage(img, shot);
                Raylib.UnloadImage(img);
                Log($"screenshot {(ok ? "saved" : "FAILED")}: {shot}");
            }
            Raylib.EndDrawing();

            if (firstFrameMs < 0)
            {
                firstFrameMs = ProcMs();
                Log($"FIRST FRAME at {firstFrameMs} ms since process start (raylib time {Raylib.GetTime() * 1000:F0} ms since InitWindow), " +
                    $"rss={ReadProc("VmRSS:")}, hwm={ReadProc("VmHWM:")}");
            }
            frame++;
            if (frame > 30) { fpsAcc += fps; fpsN++; }
            if (frame % 120 == 0) Log($"frame {frame}: fps={fps:F0}, rss={ReadProc("VmRSS:")}");

            if (maxFrames > 0 && frame >= maxFrames)
            {
                break;
            }
        }

        double secs = swTotal.Elapsed.TotalSeconds;
        Log($"EXIT frames={frame} avg fps (after 30 frames)={(fpsN > 0 ? fpsAcc / fpsN : 0):F1}, overall={frame / secs:F1}, " +
            $"rss={ReadProc("VmRSS:")}, hwm={ReadProc("VmHWM:")}");
        Raylib.CloseWindow();
        Log("CloseWindow done");
        return 0;
    }
}
