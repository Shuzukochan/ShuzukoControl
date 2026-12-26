namespace ShuzukoControl.Core.Models;

public enum RgbEffectMode
{
    Off,
    Static,
    Breathing,
    ColorCycle,
    RainbowWave,
    Pulse,
    Marquee,
    StarryNight
}

public sealed class RgbZoneConfig
{
    public string ZoneId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public RgbEffectMode Effect { get; set; } = RgbEffectMode.Static;
    public string PrimaryColorHex { get; set; } = "#8B5CF6";
    public string SecondaryColorHex { get; set; } = "#EC4899";
    public int Brightness { get; set; } = 85; // 0..100
    public int Speed { get; set; } = 2;       // 0..4 (Slowest..Fastest)
    public bool ReverseDirection { get; set; }

    public (byte R, byte G, byte B) GetPrimaryRgb() => ParseHex(PrimaryColorHex);
    public (byte R, byte G, byte B) GetSecondaryRgb() => ParseHex(SecondaryColorHex);

    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (139, 92, 246);
        hex = hex.TrimStart('#');
        if (hex.Length == 8) hex = hex[2..]; // strip alpha
        if (hex.Length != 6) return (139, 92, 246);
        try
        {
            byte r = Convert.ToByte(hex[0..2], 16);
            byte g = Convert.ToByte(hex[2..4], 16);
            byte b = Convert.ToByte(hex[4..6], 16);
            return (r, g, b);
        }
        catch
        {
            return (139, 92, 246);
        }
    }
}

public sealed class RgbProfileConfig
{
    public bool SyncAllZones { get; set; } = true;
    public RgbZoneConfig MasterZone { get; set; } = new()
    {
        ZoneId = "master",
        Name = "Sync All",
        Effect = RgbEffectMode.Static,
        PrimaryColorHex = "#8B5CF6",
        SecondaryColorHex = "#EC4899",
        Brightness = 90,
        Speed = 2
    };

    public RgbZoneConfig NzxtFansZone { get; set; } = new()
    {
        ZoneId = "nzxt_rgb",
        Name = "3x NZXT F120 RGB Fans",
        Effect = RgbEffectMode.Static,
        PrimaryColorHex = "#8B5CF6",
        SecondaryColorHex = "#06B6D4",
        Brightness = 90,
        Speed = 2
    };

    public RgbZoneConfig MsiCaseFansZone { get; set; } = new()
    {
        ZoneId = "msi_mystic",
        Name = "6x Jungle Leopard Fans (MSI Mystic Light)",
        Effect = RgbEffectMode.Static,
        PrimaryColorHex = "#8B5CF6",
        SecondaryColorHex = "#EC4899",
        Brightness = 90,
        Speed = 2
    };

    public RgbZoneConfig ColorfulGpuZone { get; set; } = new()
    {
        ZoneId = "colorful_gpu",
        Name = "Colorful RTX 5060 Ti Ultra W",
        Effect = RgbEffectMode.Static,
        PrimaryColorHex = "#EC4899",
        SecondaryColorHex = "#38BDF8",
        Brightness = 90,
        Speed = 2
    };
}
