using ShuzukoControl.Core.Hardware;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("=== ShuzukoControl Hardware Probe ===\n");

Console.WriteLine("[0] Vendor software status:");
foreach (var v in VendorConflictManager.GetStatuses())
    Console.WriteLine($"  - {v.Vendor,-28} Running={v.IsRunning,-5} ({v.Details})");

Console.WriteLine("\n[1] NZXT Kraken Elite (1E71:300C):");
using var kraken = new KrakenEliteController();
if (kraken.Connect())
{
    Console.WriteLine($"  CONNECTED! FW={kraken.FirmwareVersion}, LCD Brightness={kraken.CurrentBrightness}%, Rot={kraken.CurrentOrientation}°, WinUSB Bulk={kraken.IsLcdBulkReady}");
    var st = kraken.ReadStatus();
    if (st != null)
        Console.WriteLine($"  Status: Liquid={st.LiquidTempC:0.0}°C | Pump={st.PumpRpm} RPM ({st.PumpDuty}%) | Rad Fans={st.FanRpm} RPM ({st.FanDuty}%)");
    else
        Console.WriteLine($"  ReadStatus returned null ({kraken.LastError})");
}
else
{
    Console.WriteLine($"  Not connected: {kraken.LastError}");
}

Console.WriteLine("\n[2] NZXT RGB Controller (1E71:2012):");
using var nzxtRgb = new NzxtRgbController();
if (nzxtRgb.Connect())
{
    Console.WriteLine($"  CONNECTED! FW={nzxtRgb.FirmwareVersion} | Channel LEDs=[{string.Join(", ", nzxtRgb.ChannelLedCounts)}]");
}
else
{
    Console.WriteLine($"  Not connected: {nzxtRgb.LastError}");
}

Console.WriteLine("\n[3] MSI Mystic Light (1462:7D99):");
using var msi = new MsiMysticLightController();
if (msi.Connect())
{
    Console.WriteLine($"  CONNECTED! Protocol={msi.ProtocolName}, MaxFeature={msi.MaxFeatureLength} bytes");
}
else
{
    Console.WriteLine($"  Not connected: {msi.LastError}");
}

Console.WriteLine("\n[4] Colorful RTX 5060 Ti Ultra W (Bundled iGameAPI):");
using var gpu = new ColorfulGpuController();
string? customColorfulDir = args.Length > 0 ? args[0] : null;
if (gpu.Connect(customColorfulDir))
{
    Console.WriteLine($"  CONNECTED! Card={gpu.DetectedCardName}, Backend={gpu.ActiveBackend}, Bundled={gpu.UsingBundledLibs}, Devices={gpu.DetectedDeviceCount}");
}
else
{
    Console.WriteLine($"  Not connected: {gpu.LastError}");
}

Console.WriteLine("\n[6] Wireless Peripherals Battery:");
var batSvc = new PeripheralBatteryService();
foreach (var p in batSvc.ReadAll())
    Console.WriteLine($"  - {p.Name,-25} Conn={p.IsConnected,-5} Bat={p.BatteryPercent}% Charging={p.IsCharging} Mode={p.ConnectionMode} ({p.VoltageMv}mV)");

Console.WriteLine("\n[5] LibreHardwareMonitor Sensors:");
using var mon = new HardwareMonitorService();
if (mon.Open())
{
    var t = new ShuzukoControl.Core.Models.HardwareTelemetry();
    mon.PopulateTelemetry(t);
    Console.WriteLine($"  CPU: {t.CpuName} | Temp={t.CpuTempC:0.0}°C | Load={t.CpuLoadPercent:0.0}% | Power={t.CpuPowerWatts:0.0}W");
    Console.WriteLine($"  GPU: {t.GpuName} | Temp={t.GpuTempC:0.0}°C | Load={t.GpuLoadPercent:0.0}% | Power={t.GpuPowerWatts:0.0}W | VRAM={t.GpuVramUsedGb:0.0}/{t.GpuVramTotalGb:0.0}GB");
    Console.WriteLine($"  RAM: {t.RamUsedGb:0.0}/{t.RamTotalGb:0.0} GB ({t.RamLoadPercent:0.0}%)");
    Console.WriteLine($"  Controllable/Detected Fans ({t.Fans.Count}):");
    foreach (var f in t.Fans)
        Console.WriteLine($"    - [{f.Id}] {f.Name} ({f.Source}): {f.Rpm} RPM | {f.DutyPercent:0}% | Ctrl={f.CanControl}");
}
else
{
    Console.WriteLine($"  Monitor error: {mon.LastError}");
}
