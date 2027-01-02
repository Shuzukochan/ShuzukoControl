namespace ShuzukoControl.Core.Models;

public enum KrakenLcdDisplayMode
{
    // Ultra-Clean NZXT CAM Pure Minimalist Styles (no boxes, no rings — pure typography over your Photo/GIF!)
    PureDualHorizontal, // Exact match to NZXT CAM clean dual (Big Left | Big Right + clean labels underneath)
    PureSingleBig,      // Single giant clean metric over Photo/GIF
    PureDualVertical,   // Stacked clean top + bottom metrics (no boxes)
    PureTripleClean,    // 3 clean metrics (Slot 1 + Slot 2 + Liquid) no boxes
    PureBottomClean,    // Clean white typography along lower rim (zero box, keeps portrait center 100% open!)

    // Rich Infographic & Decorative Templates
    DualInfographic,    // CPU + GPU + Curved Arcs (NZXT CAM Infographic)
    SideBySideDual,     // Left CPU Ring | Right GPU Ring + Clock
    TripleInfographic,  // CPU + GPU + Liquid + Pump RPM Ring
    BottomPill,         // Frosted Bottom Glass Pill (CPU • GPU • H2O)
    TopBottomMinimal,   // Top & Bottom Floating Pills
    CornerHud,          // Thin Glow Rim + Bottom Temps
    NeonCyberRing,      // Segmented Cyberpunk HUD + Pump/Fan RPM
    UltraWhiteCard,     // Frosted Pastel Glass Card (Matches White Case & Ultra W!)
    ClockAndTemps,      // Digital Clock + Date + Temps
    AnalogClockHud,     // Minimalist Analog Clock + Temps
    MinimalRing,        // Giant Liquid Temp + Gradient Ring
    MediaOnly,          // Full-Screen Image or Native GIF Only
    LiquidNative        // Kraken Built-in Firmware Liquid Mode
}

public enum LcdMetricKind
{
    CpuTemp,
    GpuTemp,
    LiquidTemp,
    CpuLoad,
    GpuLoad,
    CpuPower,
    GpuPower,
    CpuClock,
    GpuClock,
    GpuVram,
    RamLoad,
    PumpRpm,
    RadFanRpm,
    ClockTime
}

public sealed class KrakenLcdConfig
{
    public KrakenLcdDisplayMode Mode { get; set; } = KrakenLcdDisplayMode.PureDualHorizontal;
    public LcdMetricKind PrimaryMetric { get; set; } = LcdMetricKind.CpuTemp;
    public LcdMetricKind SecondaryMetric { get; set; } = LcdMetricKind.GpuTemp;
    public int Brightness { get; set; } = 75;        // 0..100
    public int OrientationDegrees { get; set; } = 0; // 0, 90, 180, 270
    public string BackgroundHex { get; set; } = "#0B0D14";
    public string PrimaryAccentHex { get; set; } = "#8B5CF6";
    public string SecondaryAccentHex { get; set; } = "#EC4899";
    public string TextHex { get; set; } = "#FFFFFF";
    public string CustomMediaPath { get; set; } = string.Empty;
    public int BackgroundDimPercent { get; set; } = 15; // Subtle default so photos look bright & crisp!
    public double MediaZoom { get; set; } = 1.0;        // 0.5 .. 3.5
    public double MediaOffsetX { get; set; } = 0.0;
    public double MediaOffsetY { get; set; } = 0.0;
    public int RefreshIntervalSeconds { get; set; } = 2;
}

public enum AppThemeKind
{
    CamDark,
    UltraWhite
}

public enum AppLanguage
{
    Vietnamese,
    English
}

public sealed class AppSettings
{
    public AppThemeKind Theme { get; set; } = AppThemeKind.CamDark;
    public AppLanguage Language { get; set; } = AppLanguage.Vietnamese;
    public string ActivePresetName { get; set; } = "Balanced";
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool AutoApplyOnStartup { get; set; } = true;
    public bool EnableBatteryAlerts { get; set; } = true;
    public int LowBatteryThreshold { get; set; } = 20; // Notify when <= 20% and not charging
    public AudioRoutingConfig AudioRouting { get; set; } = new();
    public VoiceAiConfig VoiceAi { get; set; } = new();
    public XinmengKeyboardConfig XinmengKeyboard { get; set; } = new();
    public GoodbyeDpiConfig GoodbyeDpi { get; set; } = new();
    public RgbProfileConfig Rgb { get; set; } = new();
    public KrakenLcdConfig KrakenLcd { get; set; } = new();
    public List<FanChannelConfig> FanChannels { get; set; } = new();
}
