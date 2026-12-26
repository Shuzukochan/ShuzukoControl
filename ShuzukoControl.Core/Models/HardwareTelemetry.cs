namespace ShuzukoControl.Core.Models;

public sealed class FanChannelTelemetry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty; // "NZXT Kraken", "MSI Mainboard", "Colorful GPU"
    public int Rpm { get; set; }
    public float DutyPercent { get; set; }
    public bool CanControl { get; set; }
    public int MinDuty { get; set; } = 0;
    public int MaxDuty { get; set; } = 100;
}

public sealed class HardwareTelemetry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;

    public string CpuName { get; set; } = "Intel Core i5-14400F";
    public float CpuTempC { get; set; }
    public float CpuLoadPercent { get; set; }
    public float CpuPowerWatts { get; set; }
    public float CpuClockMhz { get; set; }

    public string GpuName { get; set; } = "Colorful iGame RTX 5060 Ti Ultra W";
    public float GpuTempC { get; set; }
    public float GpuLoadPercent { get; set; }
    public float GpuPowerWatts { get; set; }
    public float GpuClockMhz { get; set; }
    public float GpuVramUsedGb { get; set; }
    public float GpuVramTotalGb { get; set; } = 8f;

    public float RamLoadPercent { get; set; }
    public float RamUsedGb { get; set; }
    public float RamTotalGb { get; set; }

    public bool KrakenConnected { get; set; }
    public string KrakenFirmware { get; set; } = "--";
    public float LiquidTempC { get; set; }
    public int KrakenPumpRpm { get; set; }
    public int KrakenPumpDuty { get; set; }
    public int KrakenFanRpm { get; set; }
    public int KrakenFanDuty { get; set; }

    public bool NzxtRgbConnected { get; set; }
    public bool MsiMysticConnected { get; set; }
    public bool ColorfulRgbConnected { get; set; }

    public List<FanChannelTelemetry> Fans { get; set; } = new();
    public List<PeripheralBatteryInfo> Peripherals { get; set; } = new();
    public bool UsingHeadsetAudio { get; set; }
    public bool RazerEarbudsDocked { get; set; }
}
