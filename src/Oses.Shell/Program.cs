using Oses.Shell;
using Oses.Shell.Services;

// Exit codes for the supervisor: 0 — normal (launch a game if /run/oses/launch exists), 10 — restart the system
// after OTA, 11 — power-off already requested. Anything else (crash) — the supervisor restarts the shell.
ShellOptions options;
try
{
    options = ShellOptions.Parse(args);
}
catch (Exception ex) when (ex is ArgumentException or FormatException)
{
    Console.Error.WriteLine($"oses-shell: {ex.Message}");
    return 2;
}
Log.Verbose = options.Verbose;

using var app = new App(options);
return app.Run();
