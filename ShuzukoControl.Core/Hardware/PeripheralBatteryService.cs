using HidSharp;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Live battery telemetry reader for:
/// 1) Logitech G Pro Wireless (VID 0x046D, PID 0xC088 wired & 0xC539 Lightspeed 2.4GHz) via HID++ 2.0 (0x1004 / 0x1001 / 0x1000).
/// 2) Xinmeng M75 Pro (VID 0x05AC, PID 0x024F, 33-byte FF60:0061 SONiX interface) via [0x00, 0x20, 0x01, ..., 0x21].
/// Verified directly on user's physical hardware.
/// </summary>
public sealed class PeripheralBatteryService
{
    private const int LogiVid = 0x046D;
    private const int LogiGProWiredPid = 0xC088;
    private const int LogiLightspeedPid = 0xC539;

    private const int XinmengVid = 0x05AC;
    private const int XinmengPid = 0x024F;

    // Standard Logitech G Pro Wireless Li-Po discharge curve (mV -> %) from Solaar/libratbag
    private static readonly (int Mv, int Pct)[] LogiVoltageCurve =
    {
        (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60),
        (3811, 50),  (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3500, 0)
    };

    private readonly object _lock = new();
    private readonly RazerHeadsetController _razerHeadset;
    private PeripheralBatteryInfo _lastLogi = new() { Id = "logitech_gpro", Name = "Logitech G Pro Wireless", DeviceKind = "Mouse" };
    private PeripheralBatteryInfo _lastXinmeng = new() { Id = "xinmeng_m75_pro", Name = "Xinmeng M75 Pro", DeviceKind = "Keyboard" };

    public PeripheralBatteryService(RazerHeadsetController? razerHeadset = null)
    {
        _razerHeadset = razerHeadset ?? new RazerHeadsetController();
    }

    public List<PeripheralBatteryInfo> ReadAll()
    {
        lock (_lock)
        {
            var logi = ReadLogitechGPro();
            var xinmeng = ReadXinmengM75Pro();
            var razer = ReadRazerHammerhead();
            return new List<PeripheralBatteryInfo> { logi, xinmeng, razer };
        }
    }

    private PeripheralBatteryInfo ReadRazerHammerhead()
    {
        var st = _razerHeadset.ReadBatteryOnly();
        int minBat = st.MinBatteryPercent;
        string detail = st.LeftBatteryPercent >= 0 && st.RightBatteryPercent >= 0
            ? $"L {st.LeftBatteryPercent}% • R {st.RightBatteryPercent}%"
            : string.Empty;

        bool docked = st.IsDocked;
        return new PeripheralBatteryInfo
        {
            Id = "razer_hammerhead_v3x",
            Name = "Razer Hammerhead V3 X",
            DeviceKind = "Headset",
            IsConnected = st.IsConnected,
            BatteryPercent = minBat,
            IsCharging = docked,
            IsFull = !docked && minBat >= 100,
            DetailText = detail,
            ConnectionMode = !st.IsConnected
                ? "Offline"
                : (docked ? "Docked / Charging" : "2.4GHz HyperSpeed"),
            LastUpdated = minBat >= 0 ? DateTime.Now : DateTime.MinValue
        };
    }

    private PeripheralBatteryInfo ReadLogitechGPro()
    {
        // Try Wired USB (0xC088, DevIdx=0xFF) first, then Lightspeed Receiver (0xC539, DevIdx=0x01..0x02)
        if (TryQueryLogiDevice(LogiGProWiredPid, 0xFF, "USB Wired", out var wired))
        {
            _lastLogi = wired;
            return wired;
        }

        if (TryQueryLogiDevice(LogiLightspeedPid, 0x01, "2.4GHz Lightspeed", out var wireless) ||
            TryQueryLogiDevice(LogiLightspeedPid, 0x02, "2.4GHz Lightspeed", out wireless))
        {
            _lastLogi = wireless;
            return wireless;
        }

        // Check if receiver is plugged in (mouse might be sleeping)
        bool receiverPresent = DeviceList.Local.GetHidDevices(LogiVid, LogiLightspeedPid).Any();
        if (receiverPresent && _lastLogi.BatteryPercent >= 0)
        {
            return new PeripheralBatteryInfo
            {
                Id = _lastLogi.Id,
                Name = _lastLogi.Name,
                DeviceKind = _lastLogi.DeviceKind,
                IsConnected = true,
                BatteryPercent = _lastLogi.BatteryPercent,
                IsCharging = false,
                IsFull = _lastLogi.IsFull,
                VoltageMv = _lastLogi.VoltageMv,
                ConnectionMode = "2.4GHz (Sleep)",
                LastUpdated = _lastLogi.LastUpdated
            };
        }

        return new PeripheralBatteryInfo
        {
            Id = "logitech_gpro",
            Name = "Logitech G Pro Wireless",
            DeviceKind = "Mouse",
            IsConnected = false,
            BatteryPercent = -1,
            ConnectionMode = "Offline"
        };
    }

    private static byte _logiSwId = 2;

    private static byte NextLogiSwId()
    {
        _logiSwId = (byte)((_logiSwId % 14) + 2); // 2..15 (never 0=event, never 1=G HUB)
        return _logiSwId;
    }

    private static bool TryQueryLogiDevice(int pid, byte devIdx, string connMode, out PeripheralBatteryInfo info)
    {
        info = new PeripheralBatteryInfo
        {
            Id = "logitech_gpro",
            Name = "Logitech G Pro Wireless",
            DeviceKind = "Mouse",
            ConnectionMode = connMode
        };

        var dev = DeviceList.Local.GetHidDevices(LogiVid, pid)
            .FirstOrDefault(d => d.GetMaxInputReportLength() == 20 && d.GetMaxOutputReportLength() == 20);
        if (dev == null) return false;

        if (!dev.TryOpen(out var stream)) return false;
        using (stream)
        {
            // Drain any stale queued HID++ packets before querying
            stream.ReadTimeout = 15;
            byte[] drain = new byte[20];
            for (int d = 0; d < 6; d++)
            {
                try { if (stream.Read(drain, 0, 20) <= 0) break; }
                catch { break; }
            }

            stream.ReadTimeout = 450;
            stream.WriteTimeout = 450;

            // 1) Try Feature 0x1001 FIRST (Battery Voltage - exact native feature on Logitech G Pro Wireless 0xC088/0xC539)
            byte idxVolt = QueryLogiFeatureIndex(stream, devIdx, 0x1001);
            if (idxVolt > 0)
            {
                var r = SendLogiHidpp(stream, devIdx, idxVolt, 0x00); // func 0 = get_voltage
                if (r != null && r.Length >= 7)
                {
                    int mv = (r[4] << 8) | r[5];
                    if (mv is >= 2500 and <= 5000)
                    {
                        byte flags = r[6];
                        bool extPower = (flags & 0x80) != 0;
                        int chargeStatus = flags & 0x07; // 0=charging, 1=full, 2=not charging
                        bool full = extPower && chargeStatus == 1;
                        int pct = full ? 100 : VoltageToPercent(mv);

                        info.IsConnected = true;
                        info.BatteryPercent = pct;
                        info.VoltageMv = mv;
                        info.IsCharging = extPower || pid == LogiGProWiredPid;
                        info.IsFull = full || pct >= 100;
                        info.LastUpdated = DateTime.Now;
                        return true;
                    }
                }
            }

            // 2) Try Feature 0x1004 (Unified Battery - newer Superlight / Pro X)
            byte idxUnified = QueryLogiFeatureIndex(stream, devIdx, 0x1004);
            if (idxUnified > 0)
            {
                var r = SendLogiHidpp(stream, devIdx, idxUnified, 0x01); // func 1 = get_status
                if (r != null && r.Length >= 8)
                {
                    int pct = Math.Clamp((int)r[4], 0, 100);
                    byte status = r[6]; // 0=discharging, 1=recharging, 2=almost full, 3=full
                    info.IsConnected = true;
                    info.BatteryPercent = pct;
                    info.IsCharging = status is 1 or 2 or 3 || pid == LogiGProWiredPid;
                    info.IsFull = status == 3 || pct >= 100;
                    info.LastUpdated = DateTime.Now;
                    return true;
                }
            }

            // 3) Fallback Feature 0x1000 (Battery Status)
            byte idxStat = QueryLogiFeatureIndex(stream, devIdx, 0x1000);
            if (idxStat > 0)
            {
                var r = SendLogiHidpp(stream, devIdx, idxStat, 0x00);
                if (r != null && r.Length >= 7)
                {
                    int pct = Math.Clamp((int)r[4], 0, 100);
                    byte st = r[6];
                    info.IsConnected = true;
                    info.BatteryPercent = pct;
                    info.IsCharging = st is 1 or 2 or 3 or 4 || pid == LogiGProWiredPid;
                    info.IsFull = st == 3 || pct >= 100;
                    info.LastUpdated = DateTime.Now;
                    return true;
                }
            }
        }

        return false;
    }

    private static byte QueryLogiFeatureIndex(HidStream stream, byte devIdx, ushort featureId)
    {
        var r = SendLogiHidpp(stream, devIdx, 0x00, 0x00, (byte)(featureId >> 8), (byte)(featureId & 0xFF));
        return r != null && r.Length >= 5 ? r[4] : (byte)0;
    }

    private static byte[]? SendLogiHidpp(HidStream stream, byte devIdx, byte featIdx, byte funcId, byte p0 = 0, byte p1 = 0)
    {
        try
        {
            byte swId = NextLogiSwId();
            byte funcAndSwId = (byte)((funcId << 4) | (swId & 0x0F));

            byte[] req = new byte[20];
            req[0] = 0x11;
            req[1] = devIdx;
            req[2] = featIdx;
            req[3] = funcAndSwId;
            req[4] = p0;
            req[5] = p1;
            stream.Write(req, 0, 20);

            byte[] resp = new byte[20];
            for (int attempt = 0; attempt < 12; attempt++)
            {
                int n = stream.Read(resp, 0, 20);
                if (n < 7) continue;
                // Strictly require exact matching devIdx, featIdx, AND funcAndSwId (prevents stale/event packet mixups!)
                if (resp[0] == 0x11 && resp[1] == devIdx && resp[2] == featIdx && resp[3] == funcAndSwId)
                    return resp;
                if (resp[0] == 0x11 && resp[1] == devIdx && resp[2] == 0xFF && resp[3] == featIdx && resp[4] == funcAndSwId)
                    return null;
            }
        }
        catch { }
        return null;
    }

    private static int VoltageToPercent(int mv)
    {
        if (mv >= LogiVoltageCurve[0].Mv) return 100;
        if (mv <= LogiVoltageCurve[^1].Mv) return 0;
        for (int i = 0; i < LogiVoltageCurve.Length - 1; i++)
        {
            var hi = LogiVoltageCurve[i];
            var lo = LogiVoltageCurve[i + 1];
            if (mv <= hi.Mv && mv >= lo.Mv)
            {
                double t = (double)(mv - lo.Mv) / Math.Max(1, hi.Mv - lo.Mv);
                return Math.Clamp((int)Math.Round(lo.Pct + t * (hi.Pct - lo.Pct)), 0, 100);
            }
        }
        return 50;
    }

    private PeripheralBatteryInfo ReadXinmengM75Pro()
    {
        var dev33 = DeviceList.Local.GetHidDevices(XinmengVid, XinmengPid)
            .FirstOrDefault(d => d.GetMaxOutputReportLength() == 33 && d.GetMaxInputReportLength() == 33);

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
                stream.ReadTimeout = 800;
                stream.WriteTimeout = 800;
                try
                {
                    // Verified SONiX 33-byte FF60:0061 battery query for Xinmeng M75 Pro (05AC:024F)
                    byte[] req = new byte[33];
                    req[0] = 0x00;
                    req[1] = 0x20;
                    req[2] = 0x01;
                    req[32] = 0x21;
                    stream.Write(req, 0, 33);

                    byte[] resp = new byte[33];
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        int n = stream.Read(resp, 0, 33);
                        if (n >= 6 && resp[1] == 0x20 && resp[2] == 0x01 && resp[4] >= 1 && resp[4] <= 100)
                        {
                            int pct = resp[4];
                            bool charging = resp[3] == 0x01 || resp[5] == 0x01;
                            _lastXinmeng = new PeripheralBatteryInfo
                            {
                                Id = "xinmeng_m75_pro",
                                Name = "Xinmeng M75 Pro",
                                DeviceKind = "Keyboard",
                                IsConnected = true,
                                BatteryPercent = pct,
                                IsCharging = charging,
                                IsFull = pct >= 100,
                                ConnectionMode = "2.4GHz Wireless",
                                LastUpdated = DateTime.Now
                            };
                            return _lastXinmeng;
                        }
                    }
                }
                catch { }
            }
        }

        // Preserve last known battery % if keyboard is currently in wireless power-saving sleep
        if (_lastXinmeng.BatteryPercent >= 0)
        {
            return new PeripheralBatteryInfo
            {
                Id = _lastXinmeng.Id,
                Name = _lastXinmeng.Name,
                DeviceKind = _lastXinmeng.DeviceKind,
                IsConnected = true,
                BatteryPercent = _lastXinmeng.BatteryPercent,
                IsCharging = false,
                IsFull = _lastXinmeng.IsFull,
                ConnectionMode = "2.4GHz (Sleep)",
                LastUpdated = _lastXinmeng.LastUpdated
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
