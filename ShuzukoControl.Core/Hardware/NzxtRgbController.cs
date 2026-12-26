using HidSharp;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Direct USB HID controller for NZXT 2023 RGB Controller (VID 0x1E71, PID 0x2012) — 3 RGB channels (3x F120 RGB Core fans).
/// Uses verified liquidctl Nzxt2023RgbController 64-byte protocol (0x2A 0x04 effect packet & 0x22 0x10/0xA0 direct packet).
/// </summary>
public sealed class NzxtRgbController : IDisposable
{
    public const int VendorId = 0x1E71;
    public const int ProductId = 0x2012;
    private const int PacketSize = 64;
    private const int NumChannels = 3;

    private readonly object _lock = new();
    private HidStream? _stream;

    public bool IsConnected => _stream != null;
    public string FirmwareVersion { get; private set; } = "--";
    public int[] ChannelLedCounts { get; } = new int[NumChannels];
    public string LastError { get; private set; } = string.Empty;

    public bool Connect()
    {
        lock (_lock)
        {
            Disconnect();
            try
            {
                var dev = DeviceList.Local.GetHidDevices(VendorId, ProductId)
                    .FirstOrDefault(d => d.GetMaxOutputReportLength() >= PacketSize);

                if (dev == null)
                {
                    LastError = "NZXT RGB Controller (1E71:2012) not found.";
                    return false;
                }

                if (!dev.TryOpen(out _stream))
                {
                    LastError = "Cannot open NZXT RGB Controller (close NZXT CAM first).";
                    return false;
                }

                _stream.ReadTimeout = 600;
                _stream.WriteTimeout = 600;

                // Firmware query (0x10 0x01 -> 0x11 0x01)
                SendRaw(0x10, 0x01);
                var fw = ReadUntil(0x11, 0x01, 6);
                if (fw != null && fw.Length >= 20)
                    FirmwareVersion = $"{fw[0x11]}.{fw[0x12]}.{fw[0x13]}";

                // Device accessory query (0x20 0x03 -> 0x21 0x03)
                SendRaw(0x20, 0x03);
                var info = ReadUntil(0x21, 0x03, 6);
                if (info != null && info.Length >= 0x21)
                {
                    for (int ch = 0; ch < NumChannels; ch++)
                    {
                        int sum = 0;
                        int start = 0x0F + 6 * ch;
                        for (int d = 0; d < 6; d++)
                            sum += MapAccessoryLeds(info[start + d]);
                        ChannelLedCounts[ch] = sum > 0 ? sum : 8;
                    }
                }
                else
                {
                    Array.Fill(ChannelLedCounts, 8);
                }

                LastError = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Disconnect();
                return false;
            }
        }
    }

    public bool ApplyZone(RgbZoneConfig config)
    {
        lock (_lock)
        {
            if (_stream == null) return false;
            try
            {
                float bri = Math.Clamp(config.Brightness, 0, 100) / 100f;
                var (r1, g1, b1) = Scale(config.GetPrimaryRgb(), bri);
                var (r2, g2, b2) = Scale(config.GetSecondaryRgb(), bri);

                int speedIdx = Math.Clamp(config.Speed, 0, 4);
                byte dirByte = config.ReverseDirection ? (byte)0x02 : (byte)0x00;

                byte cmode0;
                byte mod2 = 0x00;
                byte colorCount = 1;
                byte[] speedBytes = { 0x32, 0x00 };
                byte[] grbColors = new byte[48];

                switch (config.Effect)
                {
                    case RgbEffectMode.Off:
                        cmode0 = 0x00;
                        speedBytes = new byte[] { 0x00, 0x00 };
                        colorCount = 1;
                        grbColors[0] = 0; grbColors[1] = 0; grbColors[2] = 0;
                        break;

                    case RgbEffectMode.Static:
                        cmode0 = 0x00;
                        speedBytes = new byte[] { 0x32, 0x00 };
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;

                    case RgbEffectMode.Breathing:
                        // Match MSI & Colorful: breathe Primary color smoothly
                        cmode0 = 0x07;
                        mod2 = 0x08;
                        speedBytes = BreathingSpeeds[speedIdx];
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;

                    case RgbEffectMode.ColorCycle:
                        // Match MSI Color Shift & Colorful ColorCycle: full spectrum cycle!
                        cmode0 = 0x02; // Spectrum Wave
                        mod2 = 0x00;
                        speedBytes = RainbowSpeeds[speedIdx];
                        colorCount = 0;
                        break;

                    case RgbEffectMode.RainbowWave:
                        cmode0 = 0x0B; // Rainbow Flow
                        mod2 = 0x00;
                        speedBytes = RainbowSpeeds[speedIdx];
                        colorCount = 0;
                        break;

                    case RgbEffectMode.Pulse:
                        cmode0 = 0x06;
                        mod2 = 0x08;
                        speedBytes = PulseSpeeds[speedIdx];
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;

                    case RgbEffectMode.Marquee:
                        cmode0 = 0x04; // Covering Marquee
                        mod2 = 0x00;
                        speedBytes = RainbowSpeeds[speedIdx];
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;

                    case RgbEffectMode.StarryNight:
                        cmode0 = 0x09;
                        mod2 = 0x00;
                        speedBytes = PulseSpeeds[speedIdx];
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;

                    default:
                        cmode0 = 0x00;
                        colorCount = 1;
                        grbColors[0] = g1; grbColors[1] = r1; grbColors[2] = b1;
                        break;
                }

                // Exact liquidctl Nzxt2023RgbController (0x2A 0x04) packet for VID 1E71 PID 2012!
                // Send to each channel individually (bit 0, 1, 2) AND sync bitmask (0x07)
                for (int ch = 0; ch < NumChannels; ch++)
                {
                    byte cid = (byte)(1 << ch);
                    byte[] pkt = new byte[PacketSize];
                    pkt[0x00] = 0x2A;
                    pkt[0x01] = 0x04;
                    pkt[0x02] = cid;
                    pkt[0x03] = cid;
                    pkt[0x04] = cmode0;
                    pkt[0x05] = speedBytes[0];
                    pkt[0x06] = speedBytes[1];
                    if (colorCount > 0)
                        Array.Copy(grbColors, 0, pkt, 0x07, Math.Min(colorCount * 3, 48));

                    // Footer bytes [0x37..0x3B] per liquidctl smart_device.py Nzxt2023RgbController
                    pkt[0x37] = dirByte;
                    pkt[0x38] = colorCount;
                    pkt[0x39] = mod2;
                    pkt[0x3A] = (byte)Math.Clamp(ChannelLedCounts[ch], 8, 40);
                    pkt[0x3B] = 0x03;

                    _stream.Write(pkt, 0, pkt.Length);
                }

                LastError = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    private static readonly byte[][] BreathingSpeeds =
    {
        new byte[] { 0x28, 0x00 }, new byte[] { 0x1E, 0x00 }, new byte[] { 0x14, 0x00 },
        new byte[] { 0x0A, 0x00 }, new byte[] { 0x04, 0x00 }
    };

    private static readonly byte[][] FadingSpeeds =
    {
        new byte[] { 0x50, 0x00 }, new byte[] { 0x3C, 0x00 }, new byte[] { 0x28, 0x00 },
        new byte[] { 0x14, 0x00 }, new byte[] { 0x0A, 0x00 }
    };

    private static readonly byte[][] PulseSpeeds =
    {
        new byte[] { 0x19, 0x00 }, new byte[] { 0x14, 0x00 }, new byte[] { 0x0F, 0x00 },
        new byte[] { 0x07, 0x00 }, new byte[] { 0x04, 0x00 }
    };

    private static readonly byte[][] RainbowSpeeds =
    {
        new byte[] { 0x5E, 0x01 }, new byte[] { 0x2C, 0x01 }, new byte[] { 0xFA, 0x00 },
        new byte[] { 0x96, 0x00 }, new byte[] { 0x50, 0x00 }
    };

    private static (byte R, byte G, byte B) Scale((byte R, byte G, byte B) c, float bri)
        => ((byte)(c.R * bri), (byte)(c.G * bri), (byte)(c.B * bri));

    private static int MapAccessoryLeds(byte id) => id switch
    {
        0x01 or 0x04 or 0x0A => 10,
        0x02 or 0x05 or 0x0B or 0x0C or 0x10 or 0x17 or 0x18 or 0x19 => 8,
        0x06 => 6,
        0x08 => 14,
        0x09 => 15,
        0x11 => 1,
        0x13 or 0x14 => 18,
        0x15 or 0x16 => 20,
        0x1C => 16,
        0x1D or 0x1E or 0x1F or 0x2A => 24,
        _ => 0
    };

    private void SendRaw(params byte[] data)
    {
        if (_stream == null) return;
        byte[] pkt = new byte[PacketSize];
        Array.Copy(data, pkt, Math.Min(data.Length, PacketSize));
        _stream.Write(pkt, 0, pkt.Length);
    }

    private byte[]? ReadUntil(byte b0, byte b1, int attempts)
    {
        if (_stream == null) return null;
        byte[] buf = new byte[PacketSize];
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                int n = _stream.Read(buf, 0, buf.Length);
                if (n >= 2 && buf[0] == b0 && buf[1] == b1)
                    return buf;
            }
            catch { return null; }
        }
        return null;
    }

    public void Disconnect()
    {
        _stream?.Dispose();
        _stream = null;
    }

    public void Dispose()
    {
        lock (_lock) Disconnect();
    }
}
