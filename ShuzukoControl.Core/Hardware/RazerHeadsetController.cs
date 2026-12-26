using System.Text;
using HidSharp;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Direct USB HID protocol40 (64-byte Feature Report ID 0x02, UsagePage 0xFF82) controller
/// for Razer Hammerhead V3 X HyperSpeed (VID 0x1532, PID 0x0A64) — zero Razer Synapse needed.
/// Verified live on physical hardware:
///   - Battery L/R:       0x07:0x80 -> [left%, right%]
///   - Idle Power-Off:    0x07:0x83 / 0x07:0x03 (big-endian seconds)
///   - Hardware EQ Preset:0x18:0x80 / 0x18:0x00 (1=Game, 2=Music, 3=Movie, 31=Custom)
///   - 10-Band EQ:        0x18:0x81 / 0x18:0x01 (sign-magnitude dB)
///   - Do Not Disturb:    0x18:0x85 / 0x18:0x05
///   - Touch Gestures:    0x18:0xA2 / 0x18:0x22
///   - Mic Mute State:    0x18:0x84
/// </summary>
public sealed class RazerHeadsetController
{
    public const int VendorId = 0x1532;
    public const int ProductId = 0x0A64;
    private const byte ReportId = 0x02;
    private const int ReportLength = 64;

    public static readonly string[] BandLabels =
        { "31Hz", "63Hz", "125Hz", "250Hz", "500Hz", "1kHz", "2kHz", "4kHz", "8kHz", "16kHz" };

    private readonly object _lock = new();
    private byte _txCounter;
    private RazerHeadsetState _lastState = new();

    public RazerHeadsetState LatestState => _lastState;
    public bool IsConnected => _lastState.IsConnected;

    private static HidDevice? FindDevice()
    {
        return DeviceList.Local.GetHidDevices(VendorId, ProductId)
            .FirstOrDefault(d => d.GetMaxFeatureReportLength() == ReportLength);
    }

    private byte[] BuildRequest(byte size, byte cls, byte cmd, params byte[] data)
    {
        var req = new byte[ReportLength];
        req[0] = ReportId;
        _txCounter = (byte)((_txCounter % 31) + 1);
        req[2] = (byte)(0x60 | _txCounter);
        req[6] = size;
        req[7] = cls;
        req[8] = cmd;
        if (data.Length > 0)
            Array.Copy(data, 0, req, 9, Math.Min(data.Length, ReportLength - 11));

        byte crc = 0;
        for (int i = 3; i < ReportLength - 2; i++)
            crc ^= req[i];
        req[62] = crc;
        return req;
    }

    private (bool ok, byte[] payload) Transact(HidStream stream, byte size, byte cls, byte cmd, params byte[] data)
    {
        var req = BuildRequest(size, cls, cmd, data);
        try
        {
            stream.SetFeature(req);
            var resp = new byte[ReportLength];
            for (int attempt = 0; attempt < 18; attempt++)
            {
                Thread.Sleep(45);
                Array.Clear(resp);
                resp[0] = ReportId;
                stream.GetFeature(resp);

                if (resp[0] == ReportId &&
                    resp[2] == req[2] &&
                    resp[7] == cls &&
                    resp[8] == cmd &&
                    resp[1] != 0x01) // 0x01 = Busy
                {
                    if (resp[1] != 0x02) return (false, Array.Empty<byte>());
                    int len = (resp[5] << 8) | resp[6];
                    if (len < 0 || len > ReportLength - 11) return (false, Array.Empty<byte>());

                    byte crc = 0;
                    for (int i = 3; i < ReportLength - 2; i++) crc ^= resp[i];
                    if (crc != resp[62]) return (false, Array.Empty<byte>());

                    return (true, resp.Skip(9).Take(len).ToArray());
                }
            }
        }
        catch { }
        return (false, Array.Empty<byte>());
    }

    public RazerHeadsetState ReadBatteryOnly()
    {
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null)
            {
                _lastState = new RazerHeadsetState { IsConnected = false, IsEarbudsActive = false };
                return _lastState;
            }

            if (dev.TryOpen(out var stream))
            {
                using (stream)
                {
                    var (okConn, conn) = Transact(stream, 0x00, 0x00, 0x87);
                    var (okMask, mask) = Transact(stream, 0x01, 0x18, 0x9A, 0x01);
                    bool active = IsActiveFromRegisters(okConn, conn, okMask, mask);

                    _lastState.IsConnected = true;
                    _lastState.IsEarbudsActive = active;

                    var (okBat, bat) = Transact(stream, 0x00, 0x07, 0x80);
                    if (okBat && bat.Length >= 2)
                    {
                        int left = Math.Clamp((int)bat[0], 0, 100);
                        int right = Math.Clamp((int)bat[1], 0, 100);
                        if (left > 0 || right > 0)
                        {
                            _lastState.LeftBatteryPercent = left;
                            _lastState.RightBatteryPercent = right;
                        }
                    }
                    return _lastState;
                }
            }

            _lastState.IsConnected = true;
            return _lastState;
        }
    }

    /// <summary>
    /// Ultra-fast dock/undock check (~90 ms) verified live on Razer Hammerhead V3 X (1532:0A64):
    ///   - Wearing (Out of Dock): 00:87 = [01 05 00 00 01 05 00 00], 18:9A = [01 03 00]
    ///   - Docked / Closed Lid:   00:87 = [00 00 00 00 00 00 00 00], 18:9A = [01 00 00]
    /// </summary>
    public (bool donglePresent, bool earbudsActive) CheckEarbudsActiveFast()
    {
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null)
            {
                _lastState.IsConnected = false;
                _lastState.IsEarbudsActive = false;
                return (false, false);
            }

            if (dev.TryOpen(out var stream))
            {
                using (stream)
                {
                    var (okConn, conn) = Transact(stream, 0x00, 0x00, 0x87);
                    var (okMask, mask) = Transact(stream, 0x01, 0x18, 0x9A, 0x01);
                    if (okConn || okMask)
                    {
                        bool active = IsActiveFromRegisters(okConn, conn, okMask, mask);
                        _lastState.IsConnected = true;
                        _lastState.IsEarbudsActive = active;
                        return (true, active);
                    }
                }
            }
            return (_lastState.IsConnected, _lastState.IsEarbudsActive);
        }
    }

    private static bool IsActiveFromRegisters(bool okConn, byte[] conn, bool okMask, byte[] mask)
    {
        if (okMask && mask.Length >= 2)
            return mask[1] != 0; // Bit 0 = Left, Bit 1 = Right (0x03 = both out, 0x00 = both docked)
        if (okConn && conn.Length >= 5)
            return conn[0] != 0 || conn[4] != 0;
        return false;
    }

    public RazerHeadsetState ReadFullState()
    {
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null)
            {
                _lastState = new RazerHeadsetState { IsConnected = false };
                return _lastState;
            }

            var st = new RazerHeadsetState
            {
                IsConnected = true,
                SerialNumber = _lastState.SerialNumber,
                LeftBatteryPercent = _lastState.LeftBatteryPercent,
                RightBatteryPercent = _lastState.RightBatteryPercent,
                EqPreset = _lastState.EqPreset,
                EqBands = (int[])_lastState.EqBands.Clone(),
                DoNotDisturb = _lastState.DoNotDisturb,
                TouchGesturesEnabled = _lastState.TouchGesturesEnabled,
                IdleTimeoutSeconds = _lastState.IdleTimeoutSeconds,
                MicMuted = _lastState.MicMuted
            };

            if (dev.TryOpen(out var stream))
            {
                using (stream)
                {
                    var (okConn, conn) = Transact(stream, 0x00, 0x00, 0x87); // wake
                    var (okMask, mask) = Transact(stream, 0x01, 0x18, 0x9A, 0x01);
                    st.IsEarbudsActive = IsActiveFromRegisters(okConn, conn, okMask, mask);

                    var (okSer, ser) = Transact(stream, 0x16, 0x00, 0x82);
                    if (okSer && ser.Length > 0)
                        st.SerialNumber = Encoding.ASCII.GetString(ser).Trim('\0', ' ');

                    var (okBat, bat) = Transact(stream, 0x00, 0x07, 0x80);
                    if (okBat && bat.Length >= 2 && (bat[0] > 0 || bat[1] > 0))
                    {
                        st.LeftBatteryPercent = Math.Clamp((int)bat[0], 0, 100);
                        st.RightBatteryPercent = Math.Clamp((int)bat[1], 0, 100);
                    }

                    var (okIdle, idle) = Transact(stream, 0x02, 0x07, 0x83);
                    if (okIdle && idle.Length >= 2)
                        st.IdleTimeoutSeconds = (idle[0] << 8) | idle[1];

                    var (okEqP, eqP) = Transact(stream, 0x02, 0x18, 0x80, 0x00, 0x01);
                    if (okEqP && eqP.Length >= 4)
                        st.EqPreset = eqP[3];

                    var (okEqB, eqB) = Transact(stream, 0x02, 0x18, 0x81, 0x00, 0x01);
                    if (okEqB && eqB.Length >= 12)
                    {
                        for (int i = 0; i < 10; i++)
                            st.EqBands[i] = DecodeSignedMag(eqB[2 + i]);
                    }

                    var (okDnd, dnd) = Transact(stream, 0x01, 0x18, 0x85, 0x01);
                    if (okDnd && dnd.Length >= 2)
                        st.DoNotDisturb = dnd[1] == 1;

                    var (okGest, gest) = Transact(stream, 0x02, 0x18, 0xA2, 0x01);
                    if (okGest && gest.Length >= 2)
                        st.TouchGesturesEnabled = gest[1] == 1;

                    var (okMic, mic) = Transact(stream, 0x03, 0x18, 0x84, 0x00, 0x02, 0x00);
                    if (okMic && mic.Length >= 3)
                        st.MicMuted = mic[2] == 1;
                }
            }

            _lastState = st;
            return st;
        }
    }

    public bool SetEqPreset(byte presetId, out int[] updatedBands)
    {
        updatedBands = (int[])_lastState.EqBands.Clone();
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null || !dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                Transact(stream, 0x00, 0x00, 0x87);
                var (ok, _) = Transact(stream, 0x04, 0x18, 0x00, 0x00, 0x01, 0x00, presetId);
                if (!ok) return false;

                Thread.Sleep(60);
                _lastState.EqPreset = presetId;
                var (okB, eqB) = Transact(stream, 0x02, 0x18, 0x81, 0x00, 0x01);
                if (okB && eqB.Length >= 12)
                {
                    for (int i = 0; i < 10; i++)
                        updatedBands[i] = DecodeSignedMag(eqB[2 + i]);
                    _lastState.EqBands = (int[])updatedBands.Clone();
                }
                return true;
            }
        }
    }

    public bool SetCustomEqBands(int[] bands)
    {
        if (bands.Length != 10) return false;
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null || !dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                Transact(stream, 0x00, 0x00, 0x87);
                // Switch to Custom preset (0x1F = 31) first so hardware stores custom curve cleanly
                Transact(stream, 0x04, 0x18, 0x00, 0x00, 0x01, 0x00, 31);
                Thread.Sleep(50);

                var payload = new byte[12];
                payload[0] = 0x01;
                payload[1] = 0x01;
                for (int i = 0; i < 10; i++)
                    payload[2 + i] = EncodeSignedMag(Math.Clamp(bands[i], -12, 12));

                var (ok, _) = Transact(stream, 0x0C, 0x18, 0x01, payload);
                if (ok)
                {
                    _lastState.EqPreset = 31;
                    _lastState.EqBands = bands.Select(b => Math.Clamp(b, -12, 12)).ToArray();
                }
                return ok;
            }
        }
    }

    public bool SetDoNotDisturb(bool enabled)
    {
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null || !dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                Transact(stream, 0x00, 0x00, 0x87);
                var (ok, _) = Transact(stream, 0x02, 0x18, 0x05, 0x01, enabled ? (byte)1 : (byte)0);
                if (ok) _lastState.DoNotDisturb = enabled;
                return ok;
            }
        }
    }

    public bool SetTouchGestures(bool enabled)
    {
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null || !dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                Transact(stream, 0x00, 0x00, 0x87);
                var (ok, _) = Transact(stream, 0x02, 0x18, 0x22, 0x01, enabled ? (byte)1 : (byte)0);
                if (ok) _lastState.TouchGesturesEnabled = enabled;
                return ok;
            }
        }
    }

    public bool SetIdleTimeoutSeconds(int seconds)
    {
        ushort clamped = (ushort)Math.Clamp(seconds, 0, 3600);
        lock (_lock)
        {
            var dev = FindDevice();
            if (dev == null || !dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                Transact(stream, 0x00, 0x00, 0x87);
                var (ok, _) = Transact(stream, 0x02, 0x07, 0x03, (byte)(clamped >> 8), (byte)(clamped & 0xFF));
                if (ok) _lastState.IdleTimeoutSeconds = clamped;
                return ok;
            }
        }
    }

    private static int DecodeSignedMag(byte raw) =>
        (raw & 0x80) != 0 ? -(raw & 0x7F) : raw;

    private static byte EncodeSignedMag(int db) =>
        db < 0 ? (byte)(0x80 | Math.Abs(db)) : (byte)db;
}
