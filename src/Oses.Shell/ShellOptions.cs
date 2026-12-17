namespace Oses.Shell;

/// <summary>
/// Command line. Used on the console without arguments; the rest is for development and automated checks:
/// <code>
/// --data &lt;dir&gt;        OSES_DATA_DIR (fixture instead of /data)
/// --run &lt;dir&gt;         OSES_RUN_DIR (instead of /run/oses)
/// --screenshot &lt;png&gt;  save the last frame before exit
/// --frames &lt;N&gt;        exit after N loop ticks
/// --script "a,b,..."  inject inputs, one token per tick:
///                     up down left right confirm back menu square triangle l1 r1 select
///                     tap:X:Y  text:abc  wait:MS  idle  shot:file.png  quit
/// --fake-system       fake nmcli/timedatectl/... (default when not on Linux; env OSES_SHELL_FAKE_SYSTEM=1)
/// --fake-updates      fake update backend with simulated download (env OSES_SHELL_FAKE_UPDATES=1)
/// --verbose           raylib info log and shell diagnostics (env OSES_SHELL_VERBOSE=1)
/// </code>
/// </summary>
internal sealed class ShellOptions
{
    public string? Screenshot { get; private set; }
    public int? Frames { get; private set; }
    public string? Script { get; private set; }
    public bool FakeSystem { get; private set; }
    public bool FakeUpdates { get; private set; }
    public bool Verbose { get; private set; }

    public static ShellOptions Parse(string[] args)
    {
        var o = new ShellOptions
        {
            FakeSystem = !OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_SYSTEM") == "1",
            FakeUpdates = Environment.GetEnvironmentVariable("OSES_SHELL_FAKE_UPDATES") == "1",
            Verbose = Environment.GetEnvironmentVariable("OSES_SHELL_VERBOSE") == "1",
        };

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            switch (a)
            {
                case "--data": Environment.SetEnvironmentVariable("OSES_DATA_DIR", Path.GetFullPath(Next())); break;
                case "--run": Environment.SetEnvironmentVariable("OSES_RUN_DIR", Path.GetFullPath(Next())); break;
                case "--screenshot": o.Screenshot = Path.GetFullPath(Next()); break;
                case "--frames": o.Frames = int.Parse(Next()); break;
                case "--script": o.Script = Next(); break;
                case "--fake-system": o.FakeSystem = true; break;
                case "--fake-updates": o.FakeUpdates = true; break;
                case "--verbose": o.Verbose = true; break;
                default: throw new ArgumentException($"unknown argument {a}");
            }
        }
        return o;
    }
}
