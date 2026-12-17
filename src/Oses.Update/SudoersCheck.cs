using System.Diagnostics;

namespace Oses.Update;

/// <summary>
/// Syntax check of the sudoers file a system package brings (<c>system/sudoers.d/oses</c>) with <c>visudo -cf</c>.
/// Needs no root: visudo only parses the file. The privileged installer (<c>oses-system-apply</c>) checks it again.
/// </summary>
public static class SudoersCheck
{
    /// <summary>Path of the sudoers file inside a system package.</summary>
    public const string PackagePath = "system/sudoers.d/oses";

    private static readonly string[] VisudoPaths = ["/usr/sbin/visudo", "/usr/bin/visudo", "/sbin/visudo"];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// True if visudo accepts the file, or if there is no visudo (PC, tests). False if visudo rejects it, cannot be
    /// started or does not finish in time.
    /// </summary>
    public static bool IsValid(string path)
    {
        if (!OperatingSystem.IsLinux())
            return true;
        string? visudo = VisudoPaths.FirstOrDefault(File.Exists);
        if (visudo == null)
            return true;
        try
        {
            var psi = new ProcessStartInfo(visudo)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-cf");
            psi.ArgumentList.Add(path);
            using Process p = Process.Start(psi)!;
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(Timeout))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return false;
            }
            Task.WaitAll(stdout, stderr);
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
