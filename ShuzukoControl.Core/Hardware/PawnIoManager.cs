using System.Diagnostics;
using System.ServiceProcess;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Manages the bundled Microsoft-signed PawnIO driver required by LibreHardwareMonitorLib 0.9.6+
/// for CPU temperatures and MSI B760M Super I/O fan control without triggering Windows Defender.
/// </summary>
public static class PawnIoManager
{
    public static bool IsInstalled()
    {
        if (File.Exists(@"C:\Windows\System32\drivers\PawnIO.sys") ||
            Directory.Exists(@"C:\Program Files\PawnIO"))
        {
            return true;
        }

        try
        {
            using var sc = new ServiceController("PawnIO");
            _ = sc.Status;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? FindBundledInstaller(string? baseDir = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDir) ? AppContext.BaseDirectory : baseDir;
        string path = Path.Combine(root, "Drivers", "PawnIO_setup.exe");
        return File.Exists(path) ? path : null;
    }

    public static (bool Success, string Message) EnsureInstalledSilently(string? baseDir = null)
    {
        if (IsInstalled())
            return (true, "PawnIO driver is already installed.");

        string? installer = FindBundledInstaller(baseDir);
        if (installer == null)
            return (false, "Bundled Drivers\\PawnIO_setup.exe not found.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = installer,
                Arguments = "-install -silent",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(installer)!
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return (false, "Failed to start bundled PawnIO installer.");

            proc.WaitForExit(30_000);
            bool ok = proc.ExitCode == 0 || proc.ExitCode == 3010 || IsInstalled();
            string msg = proc.ExitCode == 3010
                ? "PawnIO installed (reboot may be required to finish activating)."
                : ok
                    ? "PawnIO driver installed silently."
                    : $"PawnIO installer exited with code {proc.ExitCode}.";

            return (ok, msg);
        }
        catch (Exception ex)
        {
            return (false, $"PawnIO install error: {ex.Message}");
        }
    }
}
