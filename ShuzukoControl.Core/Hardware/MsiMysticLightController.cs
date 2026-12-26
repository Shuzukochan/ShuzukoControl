using HidSharp;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Safe direct USB HID controller for MSI B760M GAMING PLUS WIFI DDR4 Mystic Light (VID 0x1462, PID 0x7D99).
/// Automatically detects whether the MCU speaks the 185-byte (0x52) or 761-byte (0x50/0x51) OpenRGB protocol.
/// </summary>
public sealed class MsiMysticLightController : IDisposable
{
    public const int VendorId = 0x1462;
    public const int ProductId = 0x7D99;

    // 185-byte protocol constants (MSIMotherboard185Controller)
    private const int Packet185Size = 185;
    private const byte Report185Id = 0x52;
    private const int OffsetJRgb1 = 1;
    private const int OffsetJRainbow1 = 31;
    private const int OffsetJRainbow2 = 42;
    private const int OffsetOnboard0 = 74;
    private const int OffsetSaveData185 = 184;
    private const byte ColorFlagUseCustomColor = 1 << 7;

    // 761-byte protocol constants (MSIMotherboard761Controller)
    private const int Setup290Size = 290;
    private const byte ReportSetup761Id = 0x50;

    private enum MsiProtocolKind { Unknown, Protocol185, Protocol761 }

    private readonly object _lock = new();
    private HidStream? _stream;
    private MsiProtocolKind _protocol = MsiProtocolKind.Unknown;
    private byte[] _report185 = new byte[Packet185Size];
    private byte[] _setup290 = new byte[Setup290Size];
    private bool _gen1Initialized761;

    public bool IsConnected => _stream != null && _protocol != MsiProtocolKind.Unknown;
    public string ProtocolName => _protocol.ToString();
    public int MaxFeatureLength { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public bool Connect()
    {
        lock (_lock)
        {
            Disconnect();
            try
            {
                var devices = DeviceList.Local.GetHidDevices(VendorId, ProductId).ToList();
                HidDevice? target = devices.FirstOrDefault(d => d.GetMaxFeatureReportLength() >= Packet185Size)
                                    ?? devices.FirstOrDefault();

                if (target == null)
                {
                    LastError = "MSI Mystic Light (1462:7D99) not found.";
                    return false;
                }

                MaxFeatureLength = target.GetMaxFeatureReportLength();
                if (!target.TryOpen(out _stream))
                {
                    LastError = "Cannot open MSI Mystic Light HID (stop MSI Mystic Light service first).";
                    return false;
                }

                _stream.ReadTimeout = 1000;
                _stream.WriteTimeout = 1000;

                // 1) Try 185-byte Feature Report 0x52 first (exact OpenRGB detection order!)
                if (TryReadFeature(Report185Id, Packet185Size, out var buf185))
                {
                    _report185 = buf185;
                    _protocol = MsiProtocolKind.Protocol185;
                    LastError = string.Empty;
                    return true;
                }

                // 2) Try 761-byte MCU Setup Report 0x50 (290 bytes)
                if (TryReadFeature(ReportSetup761Id, Setup290Size, out var buf290))
                {
                    _setup290 = buf290;
                    _protocol = MsiProtocolKind.Protocol761;
                    _gen1Initialized761 = false;
                    LastError = string.Empty;
                    return true;
                }

                LastError = $"Unable to read 0x52 (185B) or 0x50 (290B) from MS-7D99 (MaxFeature={MaxFeatureLength}).";
                Disconnect();
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Disconnect();
                return false;
            }
        }
    }

    private bool TryReadFeature(byte reportId, int length, out byte[] buffer)
    {
        buffer = new byte[length];
        if (_stream == null) return false;
        try
        {
            buffer[0] = reportId;
            _stream.GetFeature(buffer);
            return buffer[0] == reportId;
        }
        catch
        {
            return false;
        }
    }

    public bool ApplyZone(RgbZoneConfig config, bool saveToFlash = false)
    {
        lock (_lock)
        {
            if (_stream == null || _protocol == MsiProtocolKind.Unknown) return false;
            return _protocol == MsiProtocolKind.Protocol185
                ? ApplyZone185(config, saveToFlash)
                : ApplyZone761(config, saveToFlash);
        }
    }

    private bool ApplyZone185(RgbZoneConfig config, bool saveToFlash)
    {
        try
        {
            if (!TryReadFeature(Report185Id, Packet185Size, out var fresh))
                return false;

            byte[] original = (byte[])fresh.Clone();
            byte[] updated = (byte[])fresh.Clone();

            var (r1, g1, b1) = config.GetPrimaryRgb();
            var (r2, g2, b2) = config.GetSecondaryRgb();
            byte briLevel = (byte)Math.Clamp((int)Math.Round(config.Brightness / 10.0), 0, 10);
            byte speedLevel = config.Speed switch { <= 1 => 0, 2 => 1, _ => 2 };

            byte mode;
            bool rainbowColor = false;
            switch (config.Effect)
            {
                case RgbEffectMode.Off: mode = 0; briLevel = 0; r1 = g1 = b1 = 0; break;
                case RgbEffectMode.Static: mode = 1; break;
                case RgbEffectMode.Breathing: mode = 2; break;
                case RgbEffectMode.ColorCycle: mode = 25; rainbowColor = true; break;   // MSI_MODE_RAINBOW (full spectrum cycle)
                case RgbEffectMode.RainbowWave: mode = 26; rainbowColor = true; break;  // MSI_MODE_RAINBOW_WAVE
                case RgbEffectMode.Pulse: mode = 21; break;                             // MSI_MODE_COLOR_PULSE
                case RgbEffectMode.Marquee: mode = 6; break;                            // MSI_MODE_MSI_MARQUEE
                case RgbEffectMode.StarryNight: mode = 7; break;                        // MSI_MODE_METEOR
                default: mode = 1; break;
            }

            WriteZone185(updated, OffsetJRgb1, mode, r1, g1, b1, r2, g2, b2, speedLevel, briLevel, rainbowColor);
            WriteZone185(updated, OffsetJRainbow1, mode, r1, g1, b1, r2, g2, b2, speedLevel, briLevel, rainbowColor);
            WriteZone185(updated, OffsetJRainbow2, mode, r1, g1, b1, r2, g2, b2, speedLevel, briLevel, rainbowColor);

            if (mode > 5)
            {
                updated[OffsetOnboard0 + 4] |= 0x80;
                updated[OffsetOnboard0 + 8] |= 0x30;
            }
            else
            {
                updated[OffsetOnboard0 + 4] &= 0x7F;
                updated[OffsetOnboard0 + 8] &= 0xCF;
            }

            original[OffsetSaveData185] = saveToFlash ? (byte)1 : (byte)0;
            _stream!.SetFeature(original);

            updated[OffsetSaveData185] = saveToFlash ? (byte)1 : (byte)0;
            _stream.SetFeature(updated);

            _report185 = updated;
            LastError = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private bool ApplyZone761(RgbZoneConfig config, bool saveToFlash)
    {
        try
        {
            if (!_gen1Initialized761)
            {
                // Ensure global RGB switch & switch JARGB ports 0..3 to controllable mode per MSIMotherboard761Controller
                Ensure761PortsReady();
                _gen1Initialized761 = true;
            }

            if (TryReadFeature(ReportSetup761Id, Setup290Size, out var fresh))
                _setup290 = fresh;

            var (r1, g1, b1) = config.GetPrimaryRgb();
            var (r2, g2, b2) = config.GetSecondaryRgb();

            byte hwMode = config.Effect switch
            {
                RgbEffectMode.Off => 0x00,
                RgbEffectMode.Static => 0x02,
                RgbEffectMode.Breathing => 0x04,
                RgbEffectMode.ColorCycle => 0x01,
                RgbEffectMode.RainbowWave => 0x01,
                RgbEffectMode.Pulse => 0x05,
                RgbEffectMode.Marquee => 0x05,
                RgbEffectMode.StarryNight => 0x08,
                _ => 0x02
            };

            bool rainbowColor = config.Effect is RgbEffectMode.ColorCycle or RgbEffectMode.RainbowWave;
            byte bri = (byte)Math.Clamp((int)Math.Round(config.Brightness / 20.0), 0, 5);
            byte spd = config.Speed switch { <= 1 => 0, 2 => 1, _ => 2 };
            byte userFlag = rainbowColor ? (byte)0x00 : (byte)0x20;
            byte dirFlag = config.ReverseDirection ? (byte)0x40 : (byte)0x00;
            byte opt2 = (byte)(dirFlag | userFlag | ((bri & 0x07) << 2) | (spd & 0x03));

            // Rows 0=JARGB1, 1=JARGB2, 2=JARGB3, 3=JAF, 9=JRGB1 (each row = 16 bytes starting at index 1)
            int[] rows = { 0, 1, 2, 3, 9 };
            foreach (int row in rows)
            {
                int baseIdx = row * 16;
                _setup290[baseIdx + 1] = hwMode;
                _setup290[baseIdx + 2] = r1;
                _setup290[baseIdx + 3] = g1;
                _setup290[baseIdx + 4] = b1;
                _setup290[baseIdx + 5] = r2;
                _setup290[baseIdx + 6] = g2;
                _setup290[baseIdx + 7] = b2;
                _setup290[baseIdx + 14] = 0x00;
                _setup290[baseIdx + 15] = opt2;
            }

            _setup290[0] = ReportSetup761Id;
            _setup290[Setup290Size - 1] = saveToFlash ? (byte)1 : (byte)0;
            _stream!.SetFeature(_setup290);
            LastError = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private void Ensure761PortsReady()
    {
        if (_stream == null) return;
        try
        {
            byte[] buf = new byte[64];
            buf[0] = 0x01; buf[1] = 0xBA;
            _stream.Write(buf, 0, 64);
            try { _stream.Read(buf, 0, 64); } catch { }
            if (buf[1] == 0x5A && buf[6] == 0)
            {
                Array.Clear(buf);
                buf[0] = 0x01; buf[1] = 0xBB; buf[6] = 0x01;
                _stream.Write(buf, 0, 64);
                try { _stream.Read(buf, 0, 64); } catch { }
            }

            for (byte port = 0; port < 4; port++)
            {
                Array.Clear(buf);
                buf[0] = 0x01; buf[1] = 0x84; buf[6] = port; buf[7] = 0x00;
                _stream.Write(buf, 0, 64);
                try { _stream.Read(buf, 0, 64); } catch { }
            }
        }
        catch { }
    }

    private static void WriteZone185(
        byte[] packet, int offset,
        byte mode,
        byte r1, byte g1, byte b1,
        byte r2, byte g2, byte b2,
        byte speed, byte brightness,
        bool rainbowColor)
    {
        packet[offset + 0] = mode;
        packet[offset + 1] = r1;
        packet[offset + 2] = g1;
        packet[offset + 3] = b1;
        packet[offset + 4] = (byte)(((brightness << 2) & 0x7C) | (speed & 0x03));
        packet[offset + 5] = r2;
        packet[offset + 6] = g2;
        packet[offset + 7] = b2;
        byte existingFlags = packet[offset + 8];
        packet[offset + 8] = rainbowColor
            ? (byte)(existingFlags & ~ColorFlagUseCustomColor)
            : (byte)(existingFlags | ColorFlagUseCustomColor);
        packet[offset + 9] = 0x00;
    }

    public void Disconnect()
    {
        _stream?.Dispose();
        _stream = null;
        _protocol = MsiProtocolKind.Unknown;
    }

    public void Dispose()
    {
        lock (_lock) Disconnect();
    }
}
