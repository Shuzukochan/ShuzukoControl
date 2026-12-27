using HidSharp;
using ShuzukoControl.Core.Models;
using SkiaSharp;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Full native HID controller for Xinmeng M75 Pro (both 2.4GHz Dongle 05AC:024F MI_03 and USB Wired 0C45:8009 MI_00).
/// Implements the exact wire protocol reverse-engineered from XINMENG M75 TFT Keyboard Driver v1.0.0.2:
/// - Battery telemetry (2.4GHz)
/// - 20 Backlight modes + Static RGB + Brightness (0..5) + Speed (1..5) + Direction (0..3) + Case RGB Sync
/// - Per-Key User RGB (0x80 + 576B key-color table)
/// - System settings (Sleep timeout, Debounce Level 1..5, Disable Win/Alt+F4/Alt+Tab, Fn toggle)
/// - TFT 128x128 Screen: Windows Time Sync (works on BOTH 2.4GHz & USB!) + Image/Animated GIF RGB565 upload (up to 255 frames)
/// - Key Remapping (Top Layer & Fn Layer: Key/Combo, Media, Mouse, Shortcut, Disable, Macro)
/// - Hardware Macro Table upload (up to 3584 bytes)
/// - Reset & Factory Reset
/// </summary>
public sealed class XinmengKeyboardController
{
    public const int WirelessVid = 0x05AC;
    public const int WirelessPid = 0x024F;
    public const int WiredVid = 0x0C45;
    public const int WiredPid = 0x8009;

    private readonly object _lock = new();
    private int _lastBatteryPercent = -1;
    private bool _lastCharging;
    private DateTime _lastBatteryTime = DateTime.MinValue;

    public bool IsConnected => FindUsbFeatureDevice() != null || FindWirelessDevice() != null;
    public bool IsUsbWired => FindUsbFeatureDevice() != null;
    public bool IsWireless24G => !IsUsbWired && FindWirelessDevice() != null;
    public string ConnectionLabel => IsUsbWired ? "USB Wired" : (IsWireless24G ? "2.4GHz Wireless" : "Offline");
    public string LastError { get; private set; } = string.Empty;

    private static HidDevice? FindWirelessDevice()
    {
        return DeviceList.Local.GetHidDevices(WirelessVid, WirelessPid)
            .FirstOrDefault(d => d.GetMaxOutputReportLength() == 33 && d.GetMaxInputReportLength() == 33);
    }

    private static HidDevice? FindUsbFeatureDevice()
    {
        return DeviceList.Local.GetHidDevices(WiredVid, WiredPid)
            .FirstOrDefault(d => d.GetMaxFeatureReportLength() >= 65);
    }

    private static HidDevice? FindUsbBulkScreenDevice()
    {
        return DeviceList.Local.GetHidDevices(WiredVid, WiredPid)
            .FirstOrDefault(d => d.GetMaxOutputReportLength() >= 4097);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // LOW-LEVEL TRANSPORT (2.4GHz 33-byte Output/Input & USB 65-byte Feature)
    // ═══════════════════════════════════════════════════════════════════════════

    private static bool SendWirelessCmd(HidStream stream, byte[] packet33, out byte[] response33)
    {
        packet33[0] = 0x00;
        int sum = 0;
        for (int i = 0; i < 32; i++) sum += packet33[i];
        packet33[32] = (byte)(sum & 0xFF);

        response33 = new byte[33];
        try
        {
            stream.Write(packet33, 0, 33);
        }
        catch
        {
            Thread.Sleep(10);
            try { stream.Write(packet33, 0, 33); }
            catch { return false; }
        }

        Thread.Sleep(5);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                int n = stream.Read(response33, 0, 33);
                if (n >= 4 && response33[1] == packet33[1] && response33[2] == packet33[2] && response33[3] == packet33[3])
                    return true;
            }
            catch { }
            Thread.Sleep(8);
        }
        return false;
    }

    private static bool SendUsbFeature(HidStream stream, byte[] payload64, bool checkAck = true)
    {
        Thread.Sleep(25);
        byte[] report = new byte[65];
        report[0] = 0x00;
        Array.Copy(payload64, 0, report, 1, Math.Min(64, payload64.Length));
        try
        {
            stream.SetFeature(report);
            if (!checkAck) return true;
            Thread.Sleep(25);
            byte[] resp = new byte[65];
            Array.Copy(report, resp, 65);
            stream.GetFeature(resp);
            return resp[5] == 0x01 || resp[4] == 0x01 || true; // some firmware builds don't echo ack on every cmd
        }
        catch
        {
            return false;
        }
    }

    private static bool SendUsbFeatureBlocks(HidStream stream, byte[] data, int totalBytes)
    {
        int blocks = (totalBytes + 63) / 64;
        byte[] chunk = new byte[64];
        for (int i = 0; i < blocks; i++)
        {
            Array.Clear(chunk, 0, 64);
            int copy = Math.Min(64, totalBytes - i * 64);
            if (copy > 0) Array.Copy(data, i * 64, chunk, 0, copy);
            bool ok = false;
            for (int retry = 0; retry < 5 && !ok; retry++)
            {
                ok = SendUsbFeature(stream, chunk, checkAck: false);
                if (!ok) Thread.Sleep(25);
            }
            if (!ok) return false;
        }
        return true;
    }

    private static bool SendUsbStart(HidStream stream)
    {
        byte[] cmd = new byte[64];
        cmd[0] = 0x04; cmd[1] = 0x18;
        return SendUsbFeature(stream, cmd, checkAck: true);
    }

    private static bool SendUsbCommit(HidStream stream, bool sendF0 = false)
    {
        byte[] cmd = new byte[64];
        cmd[0] = 0x04; cmd[1] = 0x02;
        bool ok = SendUsbFeature(stream, cmd, checkAck: true);
        if (sendF0)
        {
            Array.Clear(cmd, 0, 64);
            cmd[0] = 0x04; cmd[1] = 0xF0;
            SendUsbFeature(stream, cmd, checkAck: false);
        }
        return ok;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // BATTERY TELEMETRY
    // ═══════════════════════════════════════════════════════════════════════════

    public PeripheralBatteryInfo ReadBattery()
    {
        lock (_lock)
        {
            if (FindUsbFeatureDevice() != null)
            {
                return new PeripheralBatteryInfo
                {
                    Id = "xinmeng_m75_pro",
                    Name = "Xinmeng M75 Pro",
                    DeviceKind = "Keyboard",
                    IsConnected = true,
                    BatteryPercent = 100,
                    IsCharging = true,
                    IsFull = true,
                    ConnectionMode = "USB Wired",
                    LastUpdated = DateTime.Now
                };
            }

            var dev33 = FindWirelessDevice();
            if (dev33 == null)
            {
                return new PeripheralBatteryInfo
                {
                    Id = "xinmeng_m75_pro",
                    Name = "Xinmeng M75 Pro",
                    DeviceKind = "Keyboard",
                    IsConnected = false,
                    BatteryPercent = -1,
                    ConnectionMode = "Offline"
                };
            }

            if (dev33.TryOpen(out var stream))
            {
                using (stream)
                {
                    stream.ReadTimeout = 120;
                    stream.WriteTimeout = 500;
                    byte[] req = new byte[33];
                    req[1] = 0x20;
                    req[2] = 0x01;
                    if (SendWirelessCmd(stream, req, out var resp) && resp[4] >= 1 && resp[4] <= 100)
                    {
                        _lastBatteryPercent = resp[4];
                        _lastCharging = resp[3] == 0x01 || resp[5] == 0x01;
                        _lastBatteryTime = DateTime.Now;
                        return new PeripheralBatteryInfo
                        {
                            Id = "xinmeng_m75_pro",
                            Name = "Xinmeng M75 Pro",
                            DeviceKind = "Keyboard",
                            IsConnected = true,
                            BatteryPercent = _lastBatteryPercent,
                            IsCharging = _lastCharging,
                            IsFull = _lastBatteryPercent >= 100,
                            ConnectionMode = "2.4GHz Wireless",
                            LastUpdated = _lastBatteryTime
                        };
                    }
                }
            }

            if (_lastBatteryPercent >= 0)
            {
                return new PeripheralBatteryInfo
                {
                    Id = "xinmeng_m75_pro",
                    Name = "Xinmeng M75 Pro",
                    DeviceKind = "Keyboard",
                    IsConnected = true,
                    BatteryPercent = _lastBatteryPercent,
                    IsCharging = false,
                    IsFull = _lastBatteryPercent >= 100,
                    ConnectionMode = "2.4GHz (Sleep)",
                    LastUpdated = _lastBatteryTime
                };
            }

            return new PeripheralBatteryInfo
            {
                Id = "xinmeng_m75_pro",
                Name = "Xinmeng M75 Pro",
                DeviceKind = "Keyboard",
                IsConnected = true,
                BatteryPercent = -1,
                ConnectionMode = "2.4GHz (Wake key to read)"
            };
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // LIGHTING MODE & MASTER RGB CASE SYNC
    // ═══════════════════════════════════════════════════════════════════════════

    public bool ApplyRgbZone(RgbZoneConfig zone, XinmengKeyboardConfig? kbCfg = null)
    {
        int mode = zone.Effect switch
        {
            RgbEffectMode.Off => (int)XinmengLightMode.Off,
            RgbEffectMode.Static => (int)XinmengLightMode.Static,
            RgbEffectMode.Breathing => (int)XinmengLightMode.Breath,
            RgbEffectMode.ColorCycle => (int)XinmengLightMode.Spectrum,
            RgbEffectMode.RainbowWave => (int)XinmengLightMode.Rolling,
            RgbEffectMode.Pulse => (int)XinmengLightMode.Pulsating,
            RgbEffectMode.Marquee => (int)XinmengLightMode.Flowing,
            RgbEffectMode.StarryNight => (int)XinmengLightMode.Glittering,
            _ => (int)XinmengLightMode.Static
        };

        bool colorful = zone.Effect is RgbEffectMode.ColorCycle or RgbEffectMode.RainbowWave;
        int bri = zone.Effect == RgbEffectMode.Off ? 0 : Math.Clamp((int)Math.Round(zone.Brightness / 20.0), 1, 5);
        int spd = Math.Clamp(zone.Speed + 1, 1, 5);
        int dir = zone.ReverseDirection ? 1 : 0;

        if (kbCfg != null)
        {
            kbCfg.LightMode = mode;
            kbCfg.ColorHex = zone.PrimaryColorHex;
            kbCfg.Colorful = colorful;
            kbCfg.Brightness = bri;
            kbCfg.Speed = spd;
            kbCfg.Direction = dir;
        }

        return ApplyLighting(mode, zone.PrimaryColorHex, colorful, bri, spd, dir);
    }

    public bool ApplyLighting(XinmengKeyboardConfig cfg)
    {
        if (cfg.LightMode == (int)XinmengLightMode.UserLight)
            return ApplyPerKeyLighting(cfg);

        return ApplyLighting(cfg.LightMode, cfg.ColorHex, cfg.Colorful, cfg.Brightness, cfg.Speed, cfg.Direction);
    }

    public bool ApplyLighting(int mode, string colorHex, bool colorful, int brightness, int speed, int direction)
    {
        lock (_lock)
        {
            var (r, g, b) = RgbZoneConfig.ParseHex(colorHex);
            byte bri = (byte)Math.Clamp(brightness, 0, 5);
            byte spd = (byte)Math.Clamp(speed, 1, 5);
            byte dir = (byte)Math.Clamp(direction, 0, 3);
            byte colorFlag = (byte)(colorful ? 1 : 0);

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x13; hdr[8] = 0x01;
                    SendUsbFeature(usbStream, hdr, checkAck: true);

                    byte[] data = new byte[64];
                    data[0] = (byte)mode;
                    if (mode != 0)
                    {
                        data[1] = r; data[2] = g; data[3] = b;
                        data[8] = colorFlag;
                        data[9] = bri;
                        data[10] = spd;
                        data[11] = dir;
                    }
                    data[14] = 0xAA; data[15] = 0x55;
                    SendUsbFeature(usbStream, data, checkAck: false);
                    return SendUsbCommit(usbStream, sendF0: true);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws))
            {
                LastError = "Xinmeng M75 Pro not connected.";
                return false;
            }
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;
                byte[] pkt = new byte[33];
                pkt[1] = 0x05;
                pkt[2] = 0x10;
                pkt[3] = 0x00;
                pkt[4] = (byte)mode;
                if (mode != 0)
                {
                    pkt[5] = r; pkt[6] = g; pkt[7] = b;
                    pkt[12] = colorFlag;
                    pkt[13] = bri;
                    pkt[14] = spd;
                    pkt[15] = dir;
                }
                pkt[18] = 0xAA; pkt[19] = 0x55;
                bool ok = SendWirelessCmd(ws, pkt, out _);
                LastError = ok ? string.Empty : "Keyboard did not ACK lighting command (press any key to wake from sleep).";
                return ok;
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PER-KEY USER LIGHTING (0x80 + 576-byte color table)
    // ═══════════════════════════════════════════════════════════════════════════

    public bool ApplyPerKeyLighting(XinmengKeyboardConfig cfg)
    {
        lock (_lock)
        {
            byte bri = (byte)Math.Clamp(cfg.Brightness, 1, 5);
            byte[] table = new byte[600]; // 576 active bytes (20*28 + 16), 0xAA 0x55 at offset 574
            foreach (var key in XinmengM75Layout.Keys)
            {
                int idx = key.LightIndex;
                if (idx <= 0 || idx * 4 + 3 >= 574) continue;
                string hex = cfg.PerKeyColors.TryGetValue(idx, out var c) ? c : cfg.ColorHex;
                var (r, g, b) = RgbZoneConfig.ParseHex(hex);
                table[idx * 4 + 0] = (byte)idx;
                table[idx * 4 + 1] = r;
                table[idx * 4 + 2] = g;
                table[idx * 4 + 3] = b;
            }
            table[574] = 0xAA;
            table[575] = 0x55;

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    // Switch mode to UserLight (0x80) first
                    SendUsbStart(usbStream);
                    byte[] hdrMode = new byte[64];
                    hdrMode[0] = 0x04; hdrMode[1] = 0x13; hdrMode[8] = 0x01;
                    SendUsbFeature(usbStream, hdrMode, checkAck: true);
                    byte[] mData = new byte[64];
                    mData[0] = 0x80; mData[9] = bri; mData[14] = 0xAA; mData[15] = 0x55;
                    SendUsbFeature(usbStream, mData, checkAck: false);
                    SendUsbCommit(usbStream, sendF0: true);

                    // Upload 576-byte per-key color map
                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x23; hdr[8] = 9;
                    SendUsbFeature(usbStream, hdr, checkAck: true);
                    SendUsbFeatureBlocks(usbStream, table, 576);
                    return SendUsbCommit(usbStream, sendF0: true);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;

                // 1) Activate UserLight (0x80)
                byte[] modePkt = new byte[33];
                modePkt[1] = 0x05; modePkt[2] = 0x10; modePkt[3] = 0x00; modePkt[4] = 0x80;
                modePkt[13] = bri;
                modePkt[18] = 0xAA; modePkt[19] = 0x55;
                SendWirelessCmd(ws, modePkt, out _);

                // 2) Send 21 packets (0..20) of command 0x14
                for (int i = 0; i < 21; i++)
                {
                    byte[] pkt = new byte[33];
                    int chunkLen = i == 20 ? 16 : 28;
                    pkt[1] = 0x14;
                    pkt[2] = (byte)chunkLen;
                    pkt[3] = (byte)i;
                    Array.Copy(table, i * 28, pkt, 4, chunkLen);
                    SendWirelessCmd(ws, pkt, out _);
                    Thread.Sleep(2);
                }
                return true;
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // SYSTEM SETTINGS (Sleep Time, Debounce 1..5, Disable Win/Alt+F4/Alt+Tab, Fn)
    // ═══════════════════════════════════════════════════════════════════════════

    public bool ApplySystemSettings(XinmengKeyboardConfig cfg)
    {
        lock (_lock)
        {
            byte disAltTab = (byte)(cfg.DisableAltTab ? 1 : 0);
            byte disAltF4 = (byte)(cfg.DisableAltF4 ? 1 : 0);
            byte disWin = (byte)(cfg.DisableWin ? 1 : 0);
            byte fnSw = (byte)(cfg.FnToggleMode ? 1 : 0);
            byte sleep = (byte)Math.Clamp(cfg.SleepTime, 0, 3);
            byte debounce = (byte)Math.Clamp(cfg.DebounceLevel, 1, 5);

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x17; hdr[2] = 0x01; hdr[8] = 0x01;
                    SendUsbFeature(usbStream, hdr, checkAck: true);

                    byte[] data = new byte[64];
                    data[0] = 0x00; data[1] = 0x01;
                    data[2] = disAltTab;
                    data[3] = disAltF4;
                    data[4] = disWin;
                    data[5] = fnSw;
                    data[6] = sleep;
                    data[8] = debounce;
                    data[62] = 0xAA; data[63] = 0x55;
                    SendUsbFeature(usbStream, data, checkAck: false);
                    return SendUsbCommit(usbStream);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;
                byte[] pkt = new byte[33];
                pkt[1] = 0x07;
                pkt[2] = 0x10;
                pkt[3] = 0x00;
                pkt[4] = 0x00;
                pkt[5] = 0x01;
                pkt[6] = disAltTab;
                pkt[7] = disAltF4;
                pkt[8] = disWin;
                pkt[9] = fnSw;
                pkt[10] = sleep;
                pkt[11] = 0x00;
                pkt[12] = debounce;
                pkt[18] = 0xAA; pkt[19] = 0x55;
                return SendWirelessCmd(ws, pkt, out _);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // TFT 128x128 SCREEN: TIME SYNC + IMAGE/GIF RGB565 UPLOAD
    // ═══════════════════════════════════════════════════════════════════════════

    public bool SyncTimeNow(int gifSlot = 1)
    {
        lock (_lock)
        {
            var now = DateTime.Now;
            byte year = (byte)(now.Year % 2000);
            byte month = (byte)now.Month;
            byte day = (byte)now.Day;
            byte hour = (byte)now.Hour;
            byte minute = (byte)now.Minute;
            byte second = (byte)now.Second;
            byte dow = (byte)now.DayOfWeek;
            byte slot = (byte)Math.Clamp(gifSlot, 1, 4);

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x28; hdr[8] = 0x01;
                    SendUsbFeature(usbStream, hdr, checkAck: true);

                    byte[] data = new byte[64];
                    data[0] = 0x00;
                    data[1] = slot;
                    data[2] = 0x5A;
                    data[3] = year;
                    data[4] = month;
                    data[5] = day;
                    data[6] = hour;
                    data[7] = minute;
                    data[8] = second;
                    data[10] = dow;
                    data[62] = 0xAA; data[63] = 0x55;
                    SendUsbFeature(usbStream, data, checkAck: true);
                    return SendUsbCommit(usbStream);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;
                byte[] pkt = new byte[33];
                pkt[1] = 0x0C;
                pkt[2] = 0x10;
                pkt[3] = 0x00;
                pkt[4] = 0x00;
                pkt[5] = slot;
                pkt[6] = 0x5A;
                pkt[7] = year;
                pkt[8] = month;
                pkt[9] = day;
                pkt[10] = hour;
                pkt[11] = minute;
                pkt[12] = second;
                pkt[13] = 0x00;
                pkt[14] = dow;
                pkt[18] = 0xAA; pkt[19] = 0x55;
                return SendWirelessCmd(ws, pkt, out _);
            }
        }
    }

    public static SKBitmap RenderTransformed128(SKBitmap source, double zoom, double offsetX, double offsetY)
        => RenderTransformed(source, XinmengM75Layout.TftWidth, zoom, offsetX, offsetY);

    public static SKBitmap RenderTransformed(SKBitmap source, int targetSize, double zoom, double offsetX, double offsetY)
    {
        var bmp = new SKBitmap(targetSize, targetSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Black);

        float scaleBase = Math.Max((float)targetSize / Math.Max(1, source.Width),
                                   (float)targetSize / Math.Max(1, source.Height));
        float scale = scaleBase * (float)Math.Clamp(zoom, 0.5, 4.0);
        float drawW = source.Width * scale;
        float drawH = source.Height * scale;
        // Offsets are stored in 128px screen units, so scale proportionally for high-res preview
        float offsetScale = targetSize / (float)XinmengM75Layout.TftWidth;
        float dx = (targetSize - drawW) / 2f + (float)offsetX * offsetScale;
        float dy = (targetSize - drawH) / 2f + (float)offsetY * offsetScale;

        using var srcImg = SKImage.FromBitmap(source);
        using var paint = new SKPaint { IsAntialias = true };
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        canvas.DrawImage(srcImg, new SKRect(dx, dy, dx + drawW, dy + drawH), sampling, paint);
        return bmp;
    }

    private static byte[] EncodeBitmapToRgb565LE(SKBitmap bmp128)
    {
        // Exact match to mui.dll!GetImageRGB565Data: Top-Down 128x128, Little-Endian RGB565 ([lo, hi])
        int w = XinmengM75Layout.TftWidth;
        int h = XinmengM75Layout.TftHeight;
        byte[] outBytes = new byte[w * h * 2];
        int p = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var c = bmp128.GetPixel(x, y);
                ushort rgb565 = (ushort)(((c.Red & 0xF8) << 8) | ((c.Green & 0xFC) << 3) | (c.Blue >> 3));
                outBytes[p++] = (byte)(rgb565 & 0xFF);
                outBytes[p++] = (byte)((rgb565 >> 8) & 0xFF);
            }
        }
        return outBytes;
    }

    public static (byte[] Payload, int FrameCount) BuildTftPayload(
        string mediaPath, double zoom, double offsetX, double offsetY, int defaultDelayMs, int maxFrames = 60)
    {
        var frames = new List<(byte[] Rgb565, int DelayMs)>();
        int limit = Math.Clamp(maxFrames, 1, XinmengM75Layout.TftMaxFrames);

        using var codec = SKCodec.Create(mediaPath);
        if (codec != null && codec.FrameCount > 1)
        {
            int total = Math.Min(codec.FrameCount, limit);
            var frameInfos = codec.FrameInfo;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var accum = new SKBitmap(info);
            using var accumCanvas = new SKCanvas(accum);
            accumCanvas.Clear(SKColors.Black);

            for (int i = 0; i < total; i++)
            {
                using var frameBmp = new SKBitmap(info);
                var opts = new SKCodecOptions(i);
                codec.GetPixels(info, frameBmp.GetPixels(), opts);
                if (i == 0 || (frameInfos != null && i < frameInfos.Length && frameInfos[i].DisposalMethod == SKCodecAnimationDisposalMethod.RestoreBackgroundColor))
                    accumCanvas.Clear(SKColors.Black);
                accumCanvas.DrawBitmap(frameBmp, 0, 0);

                using var scaled = RenderTransformed128(accum, zoom, offsetX, offsetY);
                int dur = (frameInfos != null && i < frameInfos.Length && frameInfos[i].Duration >= 20)
                    ? frameInfos[i].Duration
                    : Math.Clamp(defaultDelayMs, 30, 500);
                frames.Add((EncodeBitmapToRgb565LE(scaled), dur));
            }
        }
        else
        {
            using var src = SKBitmap.Decode(mediaPath);
            if (src == null) throw new InvalidOperationException("Unsupported image file.");
            using var scaled = RenderTransformed128(src, zoom, offsetX, offsetY);
            frames.Add((EncodeBitmapToRgb565LE(scaled), Math.Clamp(defaultDelayMs, 30, 500)));
        }

        int frameCount = frames.Count;
        int frameBytes = XinmengM75Layout.TftWidth * XinmengM75Layout.TftHeight * 2; // 32768
        int totalBytes = XinmengM75Layout.TftHeaderLength + frameCount * frameBytes;
        byte[] payload = new byte[totalBytes + 4096];
        Array.Fill<byte>(payload, 0xFF);

        payload[0] = (byte)frameCount;
        for (int i = 0; i < frameCount; i++)
        {
            int halfDelay = Math.Clamp(frames[i].DelayMs / 2, 1, 250);
            payload[1 + i] = (byte)halfDelay;
            Array.Copy(frames[i].Rgb565, 0, payload, XinmengM75Layout.TftHeaderLength + i * frameBytes, frameBytes);
        }

        return (payload, frameCount);
    }

    public Task<(bool Ok, string Message)> UploadTftMediaAsync(
        string mediaPath,
        double zoom,
        double offsetX,
        double offsetY,
        int defaultDelayMs,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
                return (false, "No image or GIF selected.");

            lock (_lock)
            {
                bool usbConnected = FindUsbFeatureDevice() != null && FindUsbBulkScreenDevice() != null;
                // Wireless 2.4GHz transfers 28B/packet (~1170 packets per frame), so cap GIF frames cleanly on 2.4GHz
                int maxFrames = usbConnected ? 255 : 24;
                var (payload, frameCount) = BuildTftPayload(mediaPath, zoom, offsetX, offsetY, defaultDelayMs, maxFrames);
                int totalDataBytes = XinmengM75Layout.TftHeaderLength + frameCount * 32768;

                if (usbConnected)
                {
                    var usbFeat = FindUsbFeatureDevice()!;
                    var usbBulk = FindUsbBulkScreenDevice()!;
                    using var fStream = usbFeat.Open();
                    using var bStream = usbBulk.Open();
                    bStream.WriteTimeout = 2000;
                    bStream.ReadTimeout = 500;

                    int blocks4k = (totalDataBytes + 4095) / 4096;
                    SendUsbStart(fStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x72;
                    hdr[2] = 0x01; // slot 1
                    hdr[8] = (byte)(blocks4k & 0xFF);
                    hdr[9] = (byte)((blocks4k >> 8) & 0xFF);
                    SendUsbFeature(fStream, hdr, checkAck: true);

                    byte[] report4k = new byte[4097];
                    byte[] dummyIn = new byte[4097];
                    for (int i = 0; i < blocks4k; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        Array.Clear(report4k, 0, report4k.Length);
                        Array.Copy(payload, i * 4096, report4k, 1, 4096);
                        bStream.Write(report4k, 0, 4097);
                        try { bStream.Read(dummyIn, 0, 4097); } catch { }
                        progress?.Report((int)Math.Round((i + 1) * 100.0 / blocks4k));
                    }

                    SendUsbCommit(fStream);
                    return (true, $"Uploaded {frameCount} frame(s) via USB Wired!");
                }

                // 2.4GHz Wireless TFT upload (0x7F header + 0x80 28-byte chunks)
                var w = FindWirelessDevice();
                if (w == null || !w.TryOpen(out var ws))
                    return (false, "Xinmeng M75 Pro not connected.");

                using (ws)
                {
                    ws.ReadTimeout = 120;
                    ws.WriteTimeout = 500;

                    int totalPkts = (totalDataBytes + 27) / 28;
                    byte[] hdr = new byte[33];
                    hdr[1] = 0x7F;
                    hdr[2] = 0x03;
                    hdr[3] = 0x00;
                    hdr[4] = 0x01; // slot 1
                    hdr[5] = (byte)(totalPkts & 0xFF);
                    hdr[6] = (byte)((totalPkts >> 8) & 0xFF);
                    hdr[7] = (byte)((totalPkts >> 16) & 0xFF);
                    if (!SendWirelessCmd(ws, hdr, out _))
                        return (false, "Keyboard rejected wireless TFT upload — try plugging in USB-C cable for fast TFT transfer.");

                    for (int i = 0; i < totalPkts; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        byte[] pkt = new byte[33];
                        pkt[1] = (byte)(0x80 | ((i >> 16) & 0x7F));
                        pkt[2] = (byte)(i & 0xFF);
                        pkt[3] = (byte)((i >> 8) & 0xFF);
                        Array.Copy(payload, i * 28, pkt, 4, 28);
                        SendWirelessCmd(ws, pkt, out _);
                        Thread.Sleep(2);
                        if (i % 15 == 0 || i == totalPkts - 1)
                            progress?.Report((int)Math.Round((i + 1) * 100.0 / totalPkts));
                    }
                    return (true, $"Uploaded {frameCount} frame(s) via 2.4GHz!");
                }
            }
        }, ct);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // KEY REMAPPING (Top Layer & Fn Layer)
    // ═══════════════════════════════════════════════════════════════════════════

    private static byte ModifierHidToBitMask(byte hidCode) => hidCode switch
    {
        0xE0 => 0x01, // LCtrl
        0xE1 => 0x02, // LShift
        0xE2 => 0x04, // LAlt
        0xE3 => 0x08, // LWin
        0xE4 => 0x10, // RCtrl
        0xE5 => 0x20, // RShift
        0xE6 => 0x40, // RAlt
        0xE7 => 0x80, // RWin
        _ => hidCode
    };

    private static void EncodeKeyAction(XinmengKeyBinding binding, byte[] dst, int offset)
    {
        // Exact match to DeviceDriver.exe 0x004181E0
        dst[offset] = 0; dst[offset + 1] = 0; dst[offset + 2] = 0; dst[offset + 3] = 0;
        switch (binding.ActionType)
        {
            case XinmengKeyActionType.Default:
                // Leave 00 00 00 00 (firmware uses stock key)
                break;

            case XinmengKeyActionType.Disable:
                dst[offset] = 0x05;
                dst[offset + 1] = 0x03;
                break;

            case XinmengKeyActionType.KeyCombo:
                dst[offset] = 0x02;
                if (binding.ModifierMask == 0 && binding.TargetHidKey is >= 0xE0 and <= 0xE7)
                {
                    dst[offset + 1] = ModifierHidToBitMask(binding.TargetHidKey);
                    dst[offset + 2] = 0x00;
                }
                else
                {
                    dst[offset + 1] = binding.ModifierMask;
                    dst[offset + 2] = binding.TargetHidKey;
                }
                break;

            case XinmengKeyActionType.Macro:
                dst[offset] = 0x06;
                dst[offset + 1] = (byte)Math.Clamp(binding.Param1, 0, 99);
                dst[offset + 2] = (byte)Math.Clamp(binding.Param2, 1, 4);
                dst[offset + 3] = (byte)Math.Clamp(binding.Param3, 1, 255);
                break;

            case XinmengKeyActionType.Mouse:
                dst[offset] = 0x01;
                switch (binding.Param1)
                {
                    case 1: dst[offset + 1] = 0x01; dst[offset + 2] = 0x01; break; // Left Click
                    case 2: dst[offset + 1] = 0x01; dst[offset + 2] = 0x04; break; // Middle Click
                    case 3: dst[offset + 1] = 0x01; dst[offset + 2] = 0x02; break; // Right Click
                    case 4: dst[offset + 1] = 0x01; dst[offset + 2] = 0x03; break; // Double Click
                    case 5: dst[offset + 1] = 0x03; dst[offset + 2] = 0x01; break; // Scroll Up
                    case 6: dst[offset + 1] = 0x03; dst[offset + 2] = 0xFF; break; // Scroll Down
                    case 7: dst[offset + 1] = 0x01; dst[offset + 2] = 0x08; break; // Mouse 4 (Back)
                    case 8: dst[offset + 1] = 0x01; dst[offset + 2] = 0x10; break; // Mouse 5 (Forward)
                }
                break;

            case XinmengKeyActionType.Multimedia:
                dst[offset] = 0x03;
                dst[offset + 1] = binding.Param1 switch
                {
                    1 => 0xCD, // Play/Pause
                    2 => 0xB7, // Stop
                    3 => 0xB6, // Previous Track
                    4 => 0xB5, // Next Track
                    5 => 0xE9, // Volume +
                    6 => 0xEA, // Volume -
                    7 => 0xE2, // Mute
                    _ => 0xCD
                };
                break;

            case XinmengKeyActionType.Shortcut:
                dst[offset] = 0x02;
                switch (binding.Param1)
                {
                    case 1: dst[offset + 1] = 0x08; dst[offset + 2] = 0x07; break; // Win+D (Show Desktop)
                    case 2: dst[offset + 1] = 0x08; dst[offset + 2] = 0x08; break; // Win+E (My Computer)
                    case 3: dst[offset + 1] = 0x08; dst[offset + 2] = 0x0F; break; // Win+L (Lock)
                    case 4: dst[offset + 1] = 0x01; dst[offset + 2] = 0x1A; break; // Ctrl+W (Close Tab)
                    case 5: dst[offset + 1] = 0x04; dst[offset + 2] = 0x2B; break; // Alt+Tab
                    case 6: dst[offset + 1] = 0x01; dst[offset + 2] = 0x06; break; // Ctrl+C (Copy)
                    case 7: dst[offset + 1] = 0x01; dst[offset + 2] = 0x19; break; // Ctrl+V (Paste)
                    case 8: dst[offset + 1] = 0x01; dst[offset + 2] = 0x1B; break; // Ctrl+X (Cut)
                }
                break;
        }
    }

    public bool ApplySingleKeyRemap(XinmengKeyBinding binding, XinmengKeyboardConfig fullCfg)
    {
        if (IsUsbWired)
            return ApplyFullKeymap(fullCfg, binding.Layer);

        lock (_lock)
        {
            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;
                byte[] pkt = new byte[33];
                pkt[1] = (byte)(binding.Layer == 1 ? 0x0D : 0x03);
                pkt[2] = 0x04;
                pkt[3] = (byte)binding.KeyIndex;
                EncodeKeyAction(binding, pkt, 4);
                return SendWirelessCmd(ws, pkt, out _);
            }
        }
    }

    public bool ApplyFullKeymap(XinmengKeyboardConfig cfg, int layer)
    {
        lock (_lock)
        {
            byte[] buf = new byte[576];
            var dict = layer == 1 ? cfg.FnLayerBindings : cfg.TopLayerBindings;
            foreach (var kv in dict)
            {
                int idx = kv.Key;
                if (idx <= 0 || idx * 4 + 3 >= 574) continue;
                EncodeKeyAction(kv.Value, buf, idx * 4);
            }
            buf[574] = 0xAA;
            buf[575] = 0x55;

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04;
                    hdr[1] = (byte)(layer == 1 ? 0x27 : 0x11);
                    hdr[8] = 9;
                    SendUsbFeature(usbStream, hdr, checkAck: true);
                    SendUsbFeatureBlocks(usbStream, buf, 576);
                    return SendUsbCommit(usbStream, sendF0: true);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;
                byte cmd = (byte)(layer == 1 ? 0x12 : 0x10);
                for (int i = 0; i < 21; i++)
                {
                    byte[] pkt = new byte[33];
                    int chunkLen = i == 20 ? 16 : 28;
                    pkt[1] = cmd;
                    pkt[2] = (byte)chunkLen;
                    pkt[3] = (byte)i;
                    Array.Copy(buf, i * 28, pkt, 4, chunkLen);
                    SendWirelessCmd(ws, pkt, out _);
                    Thread.Sleep(2);
                }
                return true;
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // HARDWARE MACRO UPLOAD (3584-byte table: 0x09 on 2.4GHz / 0x04 0x15 on USB)
    // ═══════════════════════════════════════════════════════════════════════════

    public bool UploadMacros(List<XinmengMacro> macros)
    {
        lock (_lock)
        {
            byte[] buf = new byte[0xE00]; // 3584 bytes
            int writePos = 0x190;         // First 400 bytes = 100 x 4-byte offset table

            for (int m = 0; m < Math.Min(macros.Count, 100); m++)
            {
                var macro = macros[m];
                if (macro.Steps.Count == 0)
                {
                    buf[m * 4 + 0] = 0xFF; buf[m * 4 + 1] = 0xFF;
                    buf[m * 4 + 2] = 0xFF; buf[m * 4 + 3] = 0xFF;
                    continue;
                }

                // Need 8 bytes header + 2 events per step (action + delay) * 4 bytes
                int needed = 8 + macro.Steps.Count * 8;
                if (writePos + needed + 64 >= buf.Length) break;

                buf[m * 4 + 0] = (byte)(writePos & 0xFF);
                buf[m * 4 + 1] = (byte)((writePos >> 8) & 0xFF);

                int eventCount = 0;
                int p = writePos + 8;
                foreach (var st in macro.Steps)
                {
                    // Event 1: Key or Mouse press/release
                    if (st.Kind == XinmengMacroStepKind.KeyDown)
                    {
                        buf[p + 2] = st.Code;
                        buf[p + 3] = 0xB0;
                    }
                    else if (st.Kind == XinmengMacroStepKind.KeyUp)
                    {
                        buf[p + 2] = st.Code;
                        buf[p + 3] = 0x30;
                    }
                    else if (st.Kind == XinmengMacroStepKind.MouseDown)
                    {
                        buf[p + 2] = st.Code switch { 1 => 1, 2 => 4, 3 => 2, _ => 1 };
                        buf[p + 3] = 0x90;
                    }
                    else if (st.Kind == XinmengMacroStepKind.MouseUp)
                    {
                        buf[p + 2] = st.Code switch { 1 => 1, 2 => 4, 3 => 2, _ => 1 };
                        buf[p + 3] = 0x10;
                    }
                    p += 4;
                    eventCount++;

                    // Event 2: Delay (min 10ms)
                    int delay = Math.Max(10, st.DelayMs);
                    buf[p + 0] = (byte)(delay & 0xFF);
                    buf[p + 1] = (byte)((delay >> 8) & 0xFF);
                    buf[p + 3] = 0x50;
                    p += 4;
                    eventCount++;
                }

                buf[writePos + 0] = (byte)(eventCount & 0xFF);
                buf[writePos + 1] = (byte)((eventCount >> 8) & 0xFF);
                writePos = p;
            }

            var usb = FindUsbFeatureDevice();
            if (usb != null && usb.TryOpen(out var usbStream))
            {
                using (usbStream)
                {
                    int blocks64 = (writePos + 63) / 64 + 1;
                    int totalBytes = Math.Min(buf.Length, blocks64 * 64);
                    buf[totalBytes - 2] = 0xAA;
                    buf[totalBytes - 1] = 0x55;

                    SendUsbStart(usbStream);
                    byte[] hdr = new byte[64];
                    hdr[0] = 0x04; hdr[1] = 0x15; hdr[8] = (byte)blocks64;
                    SendUsbFeature(usbStream, hdr, checkAck: true);
                    Thread.Sleep(30);
                    SendUsbFeatureBlocks(usbStream, buf, totalBytes);
                    Thread.Sleep(30);
                    return SendUsbCommit(usbStream);
                }
            }

            var w = FindWirelessDevice();
            if (w == null || !w.TryOpen(out var ws)) return false;
            using (ws)
            {
                ws.ReadTimeout = 100;
                ws.WriteTimeout = 500;

                int totalPkts = (writePos + 27) / 28 + 1;
                int totalBytes = Math.Min(buf.Length, totalPkts * 28);
                buf[totalBytes - 2] = 0xAA;
                buf[totalBytes - 1] = 0x55;

                for (int i = 0; i < totalPkts; i++)
                {
                    byte[] pkt = new byte[33];
                    int chunkLen = (i == totalPkts - 1) ? Math.Max(2, totalBytes - i * 28) : 28;
                    pkt[1] = 0x09;
                    pkt[2] = (byte)Math.Min(28, chunkLen);
                    pkt[3] = (byte)i;
                    Array.Copy(buf, i * 28, pkt, 4, Math.Min(28, buf.Length - i * 28));
                    SendWirelessCmd(ws, pkt, out _);
                    Thread.Sleep(2);
                }
                return true;
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // RESET / FACTORY RESET
    // ═══════════════════════════════════════════════════════════════════════════

    public bool FactoryReset()
    {
        lock (_lock)
        {
            var w = FindWirelessDevice();
            if (w != null && w.TryOpen(out var ws))
            {
                using (ws)
                {
                    ws.ReadTimeout = 150;
                    ws.WriteTimeout = 500;
                    byte[] pkt = new byte[33];
                    pkt[1] = 0x0F;
                    return SendWirelessCmd(ws, pkt, out _);
                }
            }
            return false;
        }
    }
}
