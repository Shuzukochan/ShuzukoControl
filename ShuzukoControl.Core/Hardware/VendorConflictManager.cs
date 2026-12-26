using System.Diagnostics;
using System.ServiceProcess;

namespace ShuzukoControl.Core.Hardware;

public sealed class VendorAppStatus
{
    public string Vendor { get; set; } = string.Empty;
    public bool IsRunning { get; set; }
    public string Details { get; set; } = string.Empty;
}

/// <summary>
/// Detects and cleanly pauses/resumes NZXT CAM, MSI Center / Mystic Light, and Colorful iGameCenter
/// so ShuzukoControl can hold exclusive USB HID & I2C handles without conflicts.
/// </summary>
public static class VendorConflictManager
{
    private static readonly string[] NzxtProcesses = { "NZXT CAM", "cam_helper" };
    private static readonly string[] MsiProcesses = { "MSI Center", "MSI.CentralServer", "MSI.TerminalServer", "MSI.NotifyServer", "LEDKeeper2" };
    private static readonly string[] MsiServices = { "Mystic_Light_Service", "LightKeeperService", "MSI_Center_Service", "MSI_Case_Service" };
    private static readonly string[] ColorfulProcesses = { "iGameCenter", "iGameCenter.Service", "iGameAPI.LED.Immersive" };
    private static readonly string[] ColorfulServices = { "iGameCenterService" };

    public static List<VendorAppStatus> GetStatuses()
    {
        return new List<VendorAppStatus>
        {
            Inspect("NZXT CAM", NzxtProcesses, Array.Empty<string>()),
            Inspect("MSI Center & Mystic Light", MsiProcesses, MsiServices),
            Inspect("Colorful iGameCenter", ColorfulProcesses, ColorfulServices)
        };
    }

    private static VendorAppStatus Inspect(string name, string[] procs, string[] svcs)
    {
        var active = new List<string>();
        foreach (var p in procs)
        {
            if (Process.GetProcessesByName(p).Length > 0)
                active.Add($"App: {p}");
        }
        foreach (var s in svcs)
        {
            try
            {
                using var sc = new ServiceController(s);
                if (sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending)
                    active.Add($"Svc: {s}");
            }
            catch { }
        }
        return new VendorAppStatus
        {
            Vendor = name,
            IsRunning = active.Count > 0,
            Details = active.Count > 0 ? string.Join(", ", active) : "Stopped (Clean)"
        };
    }

    public static List<string> StopAllConflictingApps()
    {
        var log = new List<string>();
        StopServices(MsiServices, log);
        StopServices(ColorfulServices, log);
        StopProcesses(NzxtProcesses, log);
        StopProcesses(MsiProcesses, log);
        StopProcesses(ColorfulProcesses, log);
        return log;
    }

    public static List<string> RestartVendorServices()
    {
        var log = new List<string>();
        foreach (var s in MsiServices.Concat(ColorfulServices))
        {
            try
            {
                using var sc = new ServiceController(s);
                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                    log.Add($"Started service: {s}");
                }
            }
            catch (Exception ex)
            {
                log.Add($"Could not start {s}: {ex.Message}");
            }
        }
        return log;
    }

    private static void StopServices(string[] services, List<string> log)
    {
        foreach (var s in services)
        {
            try
            {
                using var sc = new ServiceController(s);
                if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(6));
                    log.Add($"Stopped service: {s}");
                }
            }
            catch (Exception ex)
            {
                log.Add($"Service {s}: {ex.Message}");
            }
        }
    }

    private static void StopProcesses(string[] procs, List<string> log)
    {
        foreach (var p in procs)
        {
            foreach (var proc in Process.GetProcessesByName(p))
            {
                try
                {
                    proc.Kill(true);
                    proc.WaitForExit(3000);
                    log.Add($"Closed process: {p}");
                }
                catch (Exception ex)
                {
                    log.Add($"Process {p}: {ex.Message}");
                }
            }
        }
    }
}
