namespace ShuzukoControl.Core.Models;

public sealed class PeripheralBatteryInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DeviceKind { get; set; } = string.Empty; // "Mouse", "Keyboard", or "Headset"
    public bool IsConnected { get; set; }
    public int BatteryPercent { get; set; } = -1; // -1 = unknown
    public bool IsCharging { get; set; }
    public bool IsFull { get; set; }
    public int VoltageMv { get; set; }
    public string DetailText { get; set; } = string.Empty; // e.g., "L 98% • R 97%"
    public string ConnectionMode { get; set; } = "Offline";
    public DateTime LastUpdated { get; set; } = DateTime.MinValue;
}

public sealed class LowBatteryAlertEventArgs
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public int BatteryPercent { get; set; }
    public bool IsCritical { get; set; }
}
