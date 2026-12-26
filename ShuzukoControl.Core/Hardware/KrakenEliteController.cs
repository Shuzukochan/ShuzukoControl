using HidSharp;
using SkiaSharp;

namespace ShuzukoControl.Core.Hardware;

public sealed class KrakenStatus
{
    public float LiquidTempC { get; set; }
    public int PumpRpm { get; set; }
    public int PumpDuty { get; set; }
    public int FanRpm { get; set; }
    public int FanDuty { get; set; }
}

/// <summary>
/// Native USB HID + WinUSB driver for NZXT Kraken Elite 360 RGB (2023 - VID 0x1E71, PID 0x300C).
/// Implements verified liquidctl kraken3 protocol:
/// - HID (MI_01): Pump & Radiator Fan curves, Liquid temp, LCD brightness/orientation, bucket management.
/// - WinUSB Bulk OUT 0x02 (MI_00): 640x640 RGB0 (mode 0x02) & Animated GIF (mode 0x01) bucket uploads with strict ACK checks.
/// </summary>
public sealed class KrakenEliteController : IDisposable
{
    public const int VendorId = 0x1E71;
    public const int ProductId = 0x300C;
    private const int PacketSize = 64;
    private const int LcdTotalMemoryKb = 24320;

    private static readonly byte[] BulkHeaderMagic =
    {
        0x12, 0xFA, 0x01, 0xE8, 0xAB, 0xCD, 0xEF, 0x98, 0x76, 0x54, 0x32, 0x10
    };

    private readonly object _lock = new();
    private HidStream? _hidStream;
    private readonly WinUsbBulkChannel _bulk = new();
    private int _nextBucketToggle = 0;
    private bool _bucketsClearedOnce = false;

    public bool IsConnected => _hidStream != null;
    public bool IsLcdBulkReady => _bulk.IsOpen;
    public string FirmwareVersion { get; private set; } = "--";
    public int CurrentBrightness { get; private set; } = 75;
    public int CurrentOrientation { get; private set; } = 0;
    public string LastError { get; private set; } = string.Empty;

    public bool Connect()
    {
        lock (_lock)
        {
            Disconnect();
            try
            {
                var devices = DeviceList.Local.GetHidDevices(VendorId, ProductId).ToList();
                HidDevice? target = devices.FirstOrDefault(d =>
                    d.GetMaxOutputReportLength() >= PacketSize &&
                    d.GetMaxInputReportLength() >= PacketSize) ?? devices.FirstOrDefault();

                if (target == null)
                {
                    LastError = "NZXT Kraken Elite (1E71:300C) HID device not found.";
                    return false;
                }

                if (!target.TryOpen(out _hidStream))
                {
                    LastError = "Cannot open Kraken HID (close NZXT CAM first).";
                    return false;
                }

                _hidStream.ReadTimeout = 1000;
                _hidStream.WriteTimeout = 1000;

                // Initialize Kraken 2023 Elite per liquidctl kraken3.py
                WriteHid(0x70, 0x02, 0x01, 0xB8, 0x01);
                WriteHid(0x70, 0x01);

                // Query firmware
                WriteHid(0x10, 0x01);
                var fwMsg = ReadUntilPrefix(0x11, 0x01);
                if (fwMsg != null && fwMsg.Length >= 20)
                    FirmwareVersion = $"{fwMsg[0x11]}.{fwMsg[0x12]}.{fwMsg[0x13]}";

                // Query LCD info
                WriteHid(0x30, 0x01);
                var lcdMsg = ReadUntilPrefix(0x31, 0x01);
                if (lcdMsg != null && lcdMsg.Length >= 27)
                {
                    CurrentBrightness = lcdMsg[0x18];
                    CurrentOrientation = lcdMsg[0x1A] * 90;
                }

                // Attempt to open WinUSB bulk endpoint for LCD frames
                _bulk.TryOpen(VendorId, ProductId);
                _bucketsClearedOnce = false;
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

    public KrakenStatus? ReadStatus()
    {
        lock (_lock)
        {
            if (_hidStream == null) return null;
            try
            {
                WriteHid(0x74, 0x01);
                var msg = ReadUntilPrefix(0x75, 0x01, maxAttempts: 8);
                if (msg == null || msg.Length < 26) return null;

                float temp = msg[15] + msg[16] / 10f;
                int pumpRpm = (msg[18] << 8) | msg[17];
                int pumpDuty = msg[19];
                int fanRpm = (msg[24] << 8) | msg[23];
                int fanDuty = msg[25];

                return new KrakenStatus
                {
                    LiquidTempC = temp,
                    PumpRpm = pumpRpm,
                    PumpDuty = pumpDuty,
                    FanRpm = fanRpm,
                    FanDuty = fanDuty
                };
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return null;
            }
        }
    }

    public bool SetPumpFixedDuty(int dutyPercent)
    {
        int clamped = Math.Clamp(dutyPercent, 20, 100);
        byte[] curve = new byte[40];
        Array.Fill(curve, (byte)clamped);
        return SetSpeedCurve(isPump: true, curve);
    }

    public bool SetFanFixedDuty(int dutyPercent)
    {
        int clamped = Math.Clamp(dutyPercent, 0, 100);
        byte[] curve = new byte[40];
        Array.Fill(curve, (byte)clamped);
        return SetSpeedCurve(isPump: false, curve);
    }

    public bool SetSpeedCurve(bool isPump, byte[] dutyFor20To59C)
    {
        lock (_lock)
        {
            if (_hidStream == null || dutyFor20To59C.Length < 40) return false;
            try
            {
                // Kraken 2023 Elite:
                // Pump: [0x72, 0x01, 0x01, 0x00] + 40 bytes
                // Fan:  [0x72, 0x02, 0x01, 0x01] + 40 bytes
                byte[] pkt = new byte[PacketSize];
                pkt[0] = 0x72;
                pkt[1] = isPump ? (byte)0x01 : (byte)0x02;
                pkt[2] = 0x01;
                pkt[3] = isPump ? (byte)0x00 : (byte)0x01;
                int min = isPump ? 20 : 0;
                for (int i = 0; i < 40; i++)
                    pkt[4 + i] = (byte)Math.Clamp((int)dutyFor20To59C[i], min, 100);

                _hidStream.Write(pkt, 0, pkt.Length);
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public bool SetLcdSettings(int brightness, int orientationDegrees)
    {
        lock (_lock)
        {
            if (_hidStream == null) return false;
            try
            {
                int b = Math.Clamp(brightness, 0, 100);
                int o = (((orientationDegrees % 360) + 360) % 360) / 90;
                WriteHid(0x30, 0x02, 0x01, (byte)b, 0x00, 0x00, 0x01, (byte)o);
                CurrentBrightness = b;
                CurrentOrientation = o * 90;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public bool SetLcdLiquidNativeMode()
    {
        lock (_lock)
        {
            if (_hidStream == null) return false;
            try
            {
                WriteHid(0x38, 0x01, 0x02, 0x00);
                var resp = ReadUntilPrefix(0x39, 0x01, 8);
                return resp != null && resp.Length > 14 && resp[14] == 0x01;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// Kraken 2023 Elite (0x300C) ALWAYS uses 640x640 32-bit RGB0 bucket mode (0x02),
    /// NOT the 0x06 RGB565 stream mode (which is exclusively for 0x300E non-Elite 240x240).
    /// </summary>
    public bool PushLcdFrame(SKBitmap frame640, int orientationDegrees)
    {
        byte[] rgba = KrakenLcdRenderer.ToKrakenRgbaBytes(frame640, orientationDegrees);
        return PushBucketPayload(rgba, isGif: false);
    }

    public bool PushLcdGifFile(string gifPath)
    {
        if (!File.Exists(gifPath)) return false;
        byte[] raw = File.ReadAllBytes(gifPath);
        if (raw.Length >= LcdTotalMemoryKb * 1000)
        {
            LastError = "GIF file exceeds Kraken 24MB memory limit.";
            return false;
        }
        return PushBucketPayload(raw, isGif: true);
    }

    private bool PushBucketPayload(byte[] payload, bool isGif)
    {
        lock (_lock)
        {
            if (_hidStream == null) return false;
            if (!_bulk.IsOpen && !_bulk.TryOpen(VendorId, ProductId))
            {
                LastError = "WinUSB LCD bulk interface not available (close NZXT CAM first).";
                return false;
            }

            try
            {
                // Drain any queued status reports before bucket commands so ACKs never collide with fan/status reads
                DrainInputQueueUnsafe();

                // First time taking over from NZXT CAM: switch to liquid mode briefly and clear stale CAM buckets cleanly
                if (!_bucketsClearedOnce)
                {
                    ClearAllBucketsUnsafe();
                    _bucketsClearedOnce = true;
                }

                // Double-buffer between bucket 0 (offset 0 KB) and bucket 1 (offset 2048 KB)
                // Always writes to the INACTIVE bucket first, then atomically switches -> ZERO black flash!
                byte bucketIdx = (byte)(_nextBucketToggle & 1);
                ushort memOffsetKb = bucketIdx == 0 ? (ushort)0 : (ushort)2048;

                byte[] header = new byte[20];
                Array.Copy(BulkHeaderMagic, 0, header, 0, 12);
                header[12] = isGif ? (byte)0x01 : (byte)0x02;
                BitConverter.GetBytes((uint)payload.Length).CopyTo(header, 16);

                ushort sizeKb = (ushort)((header.Length + payload.Length + 1023) / 1024);
                if (sizeKb > 2048)
                {
                    ClearAllBucketsUnsafe();
                    bucketIdx = 0;
                    memOffsetKb = 0;
                }

                // Delete ONLY the inactive target bucket (never clear all buckets unless setup itself fails!)
                DeleteBucketUnsafe(bucketIdx);

                // Setup bucket and STRICTLY verify ACK (resp[14] == 0x01) before streaming!
                if (!SetupBucketUnsafe(bucketIdx, (byte)(bucketIdx + 1), memOffsetKb, sizeKb))
                {
                    // Try the alternate bucket first before ever resetting
                    bucketIdx ^= 1;
                    memOffsetKb = bucketIdx == 0 ? (ushort)0 : (ushort)2048;
                    DeleteBucketUnsafe(bucketIdx);
                    if (!SetupBucketUnsafe(bucketIdx, (byte)(bucketIdx + 1), memOffsetKb, sizeKb))
                    {
                        LastError = "Kraken refused bucket setup (aborted safely without flashing screen).";
                        return false;
                    }
                }

                // Start bulk transfer
                WriteHid(0x36, 0x01, bucketIdx);
                var startResp = ReadUntilPrefix(0x37, 0x01, 6);
                if (startResp != null && startResp.Length > 14 && startResp[14] != 0x01)
                {
                    LastError = $"Kraken rejected transfer start (code 0x{startResp[14]:X2}).";
                    return false;
                }

                // Send 20-byte header as its own USB bulk transfer (short packet terminates header transfer for MCU DMA!)
                // Then send pixel payload as a separate bulk transfer starting cleanly at (0,0)
                if (!_bulk.WriteBulk(0x02, header) || !_bulk.WriteBulk(0x02, payload))
                {
                    LastError = "WinUSB bulk transfer failed.";
                    return false;
                }

                // End bulk transfer
                WriteHid(0x36, 0x02);
                ReadUntilPrefix(0x37, 0x02, 6);

                // Switch active bucket to newly uploaded bucket
                WriteHid(0x38, 0x01, 0x04, bucketIdx);
                var swResp = ReadUntilPrefix(0x39, 0x01, 8);
                bool switched = swResp != null && swResp.Length > 14 && swResp[14] == 0x01;
                if (switched)
                {
                    _nextBucketToggle = (bucketIdx ^ 1);
                    LastError = string.Empty;
                }
                else
                {
                    LastError = "Failed to switch active LCD bucket.";
                }
                return switched;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    private bool DeleteBucketUnsafe(byte bucketIndex)
    {
        WriteHid(0x32, 0x02, bucketIndex);
        var resp = ReadUntilPrefix(0x33, 0x02, 6);
        return resp != null && resp.Length > 14 && resp[14] == 0x01;
    }

    private bool SetupBucketUnsafe(byte bucketIndex, byte assetIndex, ushort memOffsetKb, ushort sizeKb)
    {
        WriteHid(
            0x32, 0x01,
            bucketIndex, assetIndex,
            (byte)(memOffsetKb & 0xFF), (byte)((memOffsetKb >> 8) & 0xFF),
            (byte)(sizeKb & 0xFF), (byte)((sizeKb >> 8) & 0xFF),
            0x01);

        var resp = ReadUntilPrefix(0x33, 0x01, 6);
        return resp != null && resp.Length > 14 && resp[14] == 0x01;
    }

    private void ClearAllBucketsUnsafe()
    {
        // Switch to built-in liquid mode first so no bucket is currently active/locked
        WriteHid(0x38, 0x01, 0x02, 0x00);
        ReadUntilPrefix(0x39, 0x01, 6);
        for (byte i = 0; i < 16; i++)
        {
            WriteHid(0x32, 0x02, i);
            ReadUntilPrefix(0x33, 0x02, 3);
        }
        _nextBucketToggle = 0;
    }

    private void DrainInputQueueUnsafe()
    {
        if (_hidStream == null) return;
        int prevTimeout = _hidStream.ReadTimeout;
        try
        {
            _hidStream.ReadTimeout = 15;
            byte[] dump = new byte[PacketSize];
            for (int i = 0; i < 6; i++)
            {
                int n = _hidStream.Read(dump, 0, dump.Length);
                if (n <= 0) break;
            }
        }
        catch { }
        finally
        {
            _hidStream.ReadTimeout = prevTimeout;
        }
    }

    private void WriteHid(params byte[] data)
    {
        if (_hidStream == null) return;
        byte[] pkt = new byte[PacketSize];
        Array.Copy(data, pkt, Math.Min(data.Length, PacketSize));
        _hidStream.Write(pkt, 0, pkt.Length);
    }

    private byte[]? ReadOnce()
    {
        if (_hidStream == null) return null;
        byte[] buf = new byte[PacketSize];
        try
        {
            int n = _hidStream.Read(buf, 0, buf.Length);
            return n > 0 ? buf : null;
        }
        catch
        {
            return null;
        }
    }

    private byte[]? ReadUntilPrefix(byte b0, byte b1, int maxAttempts = 12)
    {
        for (int i = 0; i < maxAttempts; i++)
        {
            var msg = ReadOnce();
            if (msg == null) continue;
            if (msg[0] == b0 && msg[1] == b1)
                return msg;
        }
        return null;
    }

    public void Disconnect()
    {
        _hidStream?.Dispose();
        _hidStream = null;
        _bulk.Close();
        _bucketsClearedOnce = false;
    }

    public void Dispose()
    {
        lock (_lock) Disconnect();
    }
}
