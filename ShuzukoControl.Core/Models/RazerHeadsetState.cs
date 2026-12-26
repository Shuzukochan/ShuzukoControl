namespace ShuzukoControl.Core.Models;

public sealed class RazerHeadsetState
{
    public bool IsConnected { get; set; }
    /// <summary>True when at least one earbud is out of the charging dock and active on 2.4GHz.</summary>
    public bool IsEarbudsActive { get; set; }
    /// <summary>True when USB dongle/dock is plugged in and both earbuds are tucked inside the dock charging.</summary>
    public bool IsDocked => IsConnected && !IsEarbudsActive;
    public string Name { get; set; } = "Razer Hammerhead V3 X HyperSpeed";
    public string SerialNumber { get; set; } = string.Empty;
    public int LeftBatteryPercent { get; set; } = -1;
    public int RightBatteryPercent { get; set; } = -1;
    public int MinBatteryPercent =>
        LeftBatteryPercent >= 0 && RightBatteryPercent >= 0
            ? Math.Min(LeftBatteryPercent, RightBatteryPercent)
            : Math.Max(LeftBatteryPercent, RightBatteryPercent);

    /// <summary>1=Game, 2=Music, 3=Movie, 31(0x1F)=Custom</summary>
    public byte EqPreset { get; set; } = 1;
    public int[] EqBands { get; set; } = new int[10];

    public bool DoNotDisturb { get; set; }
    public bool TouchGesturesEnabled { get; set; } = true;
    public int IdleTimeoutSeconds { get; set; } = 300;
    public bool MicMuted { get; set; }
}
