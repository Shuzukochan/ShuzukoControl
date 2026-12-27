using System.Text.Json.Serialization;

namespace ShuzukoControl.Core.Models;

public enum XinmengLightMode
{
    Off = 0,
    Static = 1,
    SingleOn = 2,
    SingleOff = 3,
    Glittering = 4,
    Falling = 5,
    Colourful = 6,
    Breath = 7,
    Spectrum = 8,
    Outward = 9,
    Scrolling = 10,
    Rolling = 11,
    Rotating = 12,
    Explode = 13,
    Launch = 14,
    Ripples = 15,
    Flowing = 16,
    Pulsating = 17,
    Tilt = 18,
    Shuttle = 19,
    UserLight = 0x80
}

public enum XinmengKeyActionType
{
    Default = 0,
    Disable = 1,
    KeyCombo = 2,
    Macro = 3,
    Mouse = 5,
    Multimedia = 6,
    Shortcut = 7
}

public enum XinmengMacroStepKind
{
    KeyDown = 2,
    KeyUp = 3,
    MouseDown = 4,
    MouseUp = 5
}

public sealed record XinmengKeyDef(
    string Name,
    byte HidCode,
    int KeyIndex,
    int LightIndex,
    double Left,
    double Top,
    double Width,
    double Height);

public sealed class XinmengKeyBinding
{
    public int KeyIndex { get; set; }
    public byte OriginalHidCode { get; set; }
    public int Layer { get; set; } // 0 = Top Layer, 1 = Fn Layer
    public XinmengKeyActionType ActionType { get; set; } = XinmengKeyActionType.Default;
    public byte TargetHidKey { get; set; } // HID Usage ID (0x04=A .. 0xE7)
    public byte ModifierMask { get; set; } // Bit0=LCtrl, Bit1=LShift, Bit2=LAlt, Bit3=LWin, Bit4=RCtrl, Bit5=RShift, Bit6=RAlt, Bit7=RWin
    public int Param1 { get; set; }        // MacroIndex / MouseAction (1..8) / MediaAction (1..7) / ShortcutAction (1..8)
    public int Param2 { get; set; }        // MacroPlayMode (1=PlayOnce, 2=LoopN, 3=Toggle, 4=Hold)
    public int Param3 { get; set; } = 1;   // MacroLoopCount (1..255)
    public string DisplayLabel { get; set; } = string.Empty;
}

public sealed class XinmengMacroStep
{
    public XinmengMacroStepKind Kind { get; set; } = XinmengMacroStepKind.KeyDown;
    public byte Code { get; set; }       // HID Usage ID (for Key) or Mouse button (1=Left, 2=Middle, 3=Right)
    public string Label { get; set; } = string.Empty;
    public int DelayMs { get; set; } = 25;
}

public sealed class XinmengMacro
{
    public string Name { get; set; } = "Macro 1";
    public List<XinmengMacroStep> Steps { get; set; } = new();
}

public sealed class XinmengKeyboardConfig
{
    // Sync keyboard RGB with Shuzuko Master RGB Sync (9 Fans + RTX 5060 Ti)
    public bool SyncWithCaseRgb { get; set; } = false;

    // Backlight settings
    public int LightMode { get; set; } = (int)XinmengLightMode.Static;
    public string ColorHex { get; set; } = "#8B5CF6";
    public bool Colorful { get; set; } = false;
    public int Brightness { get; set; } = 5; // 0..5
    public int Speed { get; set; } = 3;      // 1..5
    public int Direction { get; set; } = 0;  // 0..3

    // System settings
    public int SleepTime { get; set; } = 2;     // 0=NoSleep, 1=1min, 2=5min, 3=30min
    public int DebounceLevel { get; set; } = 2; // 1..5
    public bool DisableWin { get; set; } = false;
    public bool DisableAltF4 { get; set; } = false;
    public bool DisableAltTab { get; set; } = false;
    public bool FnToggleMode { get; set; } = false;

    // TFT 128x128 Screen
    public bool AutoSyncTimeOnStartup { get; set; } = false;
    public string TftMediaPath { get; set; } = string.Empty;
    public double TftZoom { get; set; } = 1.0;
    public double TftOffsetX { get; set; } = 0.0;
    public double TftOffsetY { get; set; } = 0.0;
    public int TftDefaultDelayMs { get; set; } = 80;

    // Per-Key User RGB (LightIndex -> "#RRGGBB")
    public Dictionary<int, string> PerKeyColors { get; set; } = new();

    // Key Remapping (KeyIndex -> Binding)
    public Dictionary<int, XinmengKeyBinding> TopLayerBindings { get; set; } = new();
    public Dictionary<int, XinmengKeyBinding> FnLayerBindings { get; set; } = new();

    // Hardware Macros
    public List<XinmengMacro> Macros { get; set; } = new();
}

/// <summary>
/// Exact 75% key layout & hardware indices extracted from Xinmeng M75 Pro's rgb-keyboard.xml.
/// </summary>
public static class XinmengM75Layout
{
    public const int TftWidth = 128;
    public const int TftHeight = 128;
    public const int TftHeaderLength = 256;
    public const int TftMaxFrames = 255;

    public static readonly IReadOnlyList<XinmengKeyDef> Keys = new List<XinmengKeyDef>
    {
        // Row 0: Function Row (Esc, F1..F12)
        new("Esc", 0x29, 1, 1, 96, 36, 28, 28),
        new("F1", 0x3A, 2, 2, 145, 36, 28, 28),
        new("F2", 0x3B, 3, 3, 183, 36, 28, 28),
        new("F3", 0x3C, 4, 4, 221, 36, 28, 28),
        new("F4", 0x3D, 5, 5, 259, 36, 28, 28),
        new("F5", 0x3E, 6, 6, 307, 36, 28, 28),
        new("F6", 0x3F, 7, 7, 346, 36, 28, 28),
        new("F7", 0x40, 8, 8, 384, 36, 28, 28),
        new("F8", 0x41, 9, 9, 422, 36, 28, 28),
        new("F9", 0x42, 10, 10, 470, 36, 28, 28),
        new("F10", 0x43, 11, 11, 509, 36, 28, 28),
        new("F11", 0x44, 12, 12, 547, 36, 28, 28),
        new("F12", 0x45, 13, 13, 585, 36, 28, 28),

        // Row 1: Number Row
        new("~", 0x35, 19, 19, 96, 85, 28, 28),
        new("1", 0x1E, 20, 20, 135, 85, 28, 28),
        new("2", 0x1F, 21, 21, 174, 85, 28, 28),
        new("3", 0x20, 22, 22, 212, 85, 28, 28),
        new("4", 0x21, 23, 23, 250, 85, 28, 28),
        new("5", 0x22, 24, 24, 288, 85, 28, 28),
        new("6", 0x23, 25, 25, 327, 85, 28, 28),
        new("7", 0x24, 26, 26, 365, 85, 28, 28),
        new("8", 0x25, 27, 27, 404, 85, 28, 28),
        new("9", 0x26, 28, 28, 442, 85, 28, 28),
        new("0", 0x27, 29, 29, 481, 85, 28, 28),
        new("-", 0x2D, 30, 30, 519, 85, 28, 28),
        new("=", 0x2E, 31, 31, 557, 85, 28, 28),
        new("Back", 0x2A, 103, 103, 596, 85, 66, 28),
        new("Del", 0x4C, 119, 119, 672, 85, 28, 28),

        // Row 2: QWERTY
        new("Tab", 0x2B, 37, 37, 96, 121, 48, 28),
        new("Q", 0x14, 38, 38, 154, 121, 28, 28),
        new("W", 0x1A, 39, 39, 193, 121, 28, 28),
        new("E", 0x08, 40, 40, 231, 121, 28, 28),
        new("R", 0x15, 41, 41, 269, 121, 28, 28),
        new("T", 0x17, 42, 42, 308, 121, 28, 28),
        new("Y", 0x1C, 43, 43, 346, 121, 28, 28),
        new("U", 0x18, 44, 44, 384, 121, 28, 28),
        new("I", 0x0C, 45, 45, 422, 121, 28, 28),
        new("O", 0x12, 46, 46, 460, 121, 28, 28),
        new("P", 0x13, 47, 47, 499, 121, 28, 28),
        new("[", 0x2F, 48, 48, 538, 121, 28, 28),
        new("]", 0x30, 49, 49, 576, 121, 28, 28),
        new("\\", 0x31, 67, 67, 615, 121, 47, 28),
        new("End", 0x4D, 120, 120, 672, 121, 28, 28),

        // Row 3: ASDF
        new("Caps", 0x39, 55, 55, 96, 158, 58, 28),
        new("A", 0x04, 56, 56, 164, 158, 28, 28),
        new("S", 0x16, 57, 57, 202, 158, 28, 28),
        new("D", 0x07, 58, 58, 240, 158, 28, 28),
        new("F", 0x09, 59, 59, 278, 158, 28, 28),
        new("G", 0x0A, 60, 60, 316, 158, 28, 28),
        new("H", 0x0B, 61, 61, 355, 158, 28, 28),
        new("J", 0x0D, 62, 62, 394, 158, 28, 28),
        new("K", 0x0E, 63, 63, 432, 158, 28, 28),
        new("L", 0x0F, 64, 64, 470, 158, 28, 28),
        new(";", 0x33, 65, 65, 508, 158, 28, 28),
        new("'", 0x34, 66, 66, 546, 158, 28, 28),
        new("Enter", 0x28, 85, 85, 584, 158, 78, 28),
        new("PgUp", 0x4B, 118, 118, 672, 158, 28, 28),

        // Row 4: ZXCV
        new("LShift", 0xE1, 73, 73, 96, 194, 77, 28),
        new("Z", 0x1D, 74, 74, 183, 194, 28, 28),
        new("X", 0x1B, 75, 75, 221, 194, 28, 28),
        new("C", 0x06, 76, 76, 259, 194, 28, 28),
        new("V", 0x19, 77, 77, 297, 194, 28, 28),
        new("B", 0x05, 78, 78, 335, 194, 28, 28),
        new("N", 0x11, 79, 79, 374, 194, 28, 28),
        new("M", 0x10, 80, 80, 413, 194, 28, 28),
        new(",", 0x36, 81, 81, 451, 194, 28, 28),
        new(".", 0x37, 82, 82, 490, 194, 28, 28),
        new("/", 0x38, 83, 83, 528, 194, 28, 28),
        new("RShift", 0xE5, 84, 84, 567, 194, 56, 28),
        new("↑", 0x52, 101, 101, 634, 194, 28, 28),
        new("PgDn", 0x4E, 121, 121, 672, 194, 28, 28),

        // Row 5: Bottom Row
        new("LCtrl", 0xE0, 91, 91, 96, 232, 38, 28),
        new("Win", 0xE3, 92, 92, 144, 232, 38, 28),
        new("LAlt", 0xE2, 93, 93, 192, 232, 38, 28),
        new("Space", 0x2C, 94, 94, 240, 232, 230, 28),
        new("Fn", 0xAF, 96, 96, 480, 232, 38, 28),
        new("RCtrl", 0xE4, 98, 98, 528, 232, 38, 28),
        new("←", 0x50, 99, 99, 595, 232, 28, 28),
        new("↓", 0x51, 100, 100, 634, 232, 28, 28),
        new("→", 0x4F, 102, 102, 672, 232, 28, 28)
    };

    public static readonly IReadOnlyList<(string Label, byte HidCode)> CommonHidKeys = new List<(string, byte)>
    {
        ("A", 0x04), ("B", 0x05), ("C", 0x06), ("D", 0x07), ("E", 0x08), ("F", 0x09),
        ("G", 0x0A), ("H", 0x0B), ("I", 0x0C), ("J", 0x0D), ("K", 0x0E), ("L", 0x0F),
        ("M", 0x10), ("N", 0x11), ("O", 0x12), ("P", 0x13), ("Q", 0x14), ("R", 0x15),
        ("S", 0x16), ("T", 0x17), ("U", 0x18), ("V", 0x19), ("W", 0x1A), ("X", 0x1B),
        ("Y", 0x1C), ("Z", 0x1D),
        ("1", 0x1E), ("2", 0x1F), ("3", 0x20), ("4", 0x21), ("5", 0x22),
        ("6", 0x23), ("7", 0x24), ("8", 0x25), ("9", 0x26), ("0", 0x27),
        ("Enter", 0x28), ("Esc", 0x29), ("Backspace", 0x2A), ("Tab", 0x2B), ("Space", 0x2C),
        ("-", 0x2D), ("=", 0x2E), ("[", 0x2F), ("]", 0x30), ("\\", 0x31), (";", 0x33),
        ("'", 0x34), ("~", 0x35), (",", 0x36), (".", 0x37), ("/", 0x38), ("CapsLock", 0x39),
        ("F1", 0x3A), ("F2", 0x3B), ("F3", 0x3C), ("F4", 0x3D), ("F5", 0x3E), ("F6", 0x3F),
        ("F7", 0x40), ("F8", 0x41), ("F9", 0x42), ("F10", 0x43), ("F11", 0x44), ("F12", 0x45),
        ("PrintScreen", 0x46), ("ScrollLock", 0x47), ("Pause", 0x48), ("Insert", 0x49),
        ("Home", 0x4A), ("PageUp", 0x4B), ("Delete", 0x4C), ("End", 0x4D), ("PageDown", 0x4E),
        ("Right →", 0x4F), ("Left ←", 0x50), ("Down ↓", 0x51), ("Up ↑", 0x52),
        ("LCtrl", 0xE0), ("LShift", 0xE1), ("LAlt", 0xE2), ("LWin", 0xE3),
        ("RCtrl", 0xE4), ("RShift", 0xE5), ("RAlt", 0xE6), ("RWin", 0xE7)
    };
}
