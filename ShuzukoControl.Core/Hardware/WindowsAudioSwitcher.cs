using System.Runtime.InteropServices;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Native Windows Core Audio endpoint enumerator and instant default device switcher.
/// Switches Console, Multimedia, and Communications roles simultaneously so both
/// Windows apps and Discord (when set to Default) follow seamlessly in under 50 ms.
/// </summary>
public sealed class WindowsAudioSwitcher
{
    private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr p1;
        public IntPtr p2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        int GetState(out uint pdwState);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint pcDevices);
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        int GetMixFormat(string a, IntPtr b);
        int GetDeviceFormat(string a, int b, IntPtr c);
        int ResetDeviceFormat(string a);
        int SetDeviceFormat(string a, IntPtr b, IntPtr c);
        int GetProcessingPeriod(string a, int b, IntPtr c, IntPtr d);
        int SetProcessingPeriod(string a, IntPtr b);
        int GetShareMode(string a, IntPtr b);
        int SetShareMode(string a, IntPtr b);
        int GetPropertyValue(string a, int b, IntPtr c, IntPtr d);
        int SetPropertyValue(string a, int b, IntPtr c, IntPtr d);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, ERole eRole);
        int SetEndpointVisibility(string a, int b);
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClientCom { }

    private static readonly PROPERTYKEY PkeyDeviceFriendlyName =
        new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    private readonly object _lock = new();

    public List<AudioEndpointInfo> GetPlaybackDevices() => Enumerate(EDataFlow.eRender);
    public List<AudioEndpointInfo> GetCaptureDevices() => Enumerate(EDataFlow.eCapture);

    public string GetDefaultPlaybackId() => GetDefaultId(EDataFlow.eRender);
    public string GetDefaultCaptureId() => GetDefaultId(EDataFlow.eCapture);

    public bool SetDefaultDevice(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        lock (_lock)
        {
            IPolicyConfig? policy = null;
            try
            {
                policy = (IPolicyConfig)new PolicyConfigClientCom();
                int hr0 = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                int hr1 = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                int hr2 = policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                return hr0 == 0 && hr1 == 0 && hr2 == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (policy != null) Marshal.ReleaseComObject(policy);
            }
        }
    }

    public void EnsureDefaultSelections(AudioRoutingConfig cfg)
    {
        var playbacks = GetPlaybackDevices();
        var captures = GetCaptureDevices();

        if (string.IsNullOrWhiteSpace(cfg.HeadsetPlaybackId) || !playbacks.Any(d => d.Id == cfg.HeadsetPlaybackId))
        {
            var razerOut = playbacks.FirstOrDefault(d => d.Name.Contains("Razer Hammerhead", StringComparison.OrdinalIgnoreCase))
                        ?? playbacks.FirstOrDefault(d => d.Name.Contains("Razer", StringComparison.OrdinalIgnoreCase));
            if (razerOut != null) cfg.HeadsetPlaybackId = razerOut.Id;
        }

        if (string.IsNullOrWhiteSpace(cfg.HeadsetCaptureId) || !captures.Any(d => d.Id == cfg.HeadsetCaptureId))
        {
            var razerIn = captures.FirstOrDefault(d => d.Name.Contains("Razer Hammerhead", StringComparison.OrdinalIgnoreCase))
                       ?? captures.FirstOrDefault(d => d.Name.Contains("Razer", StringComparison.OrdinalIgnoreCase));
            if (razerIn != null) cfg.HeadsetCaptureId = razerIn.Id;
        }

        if (string.IsNullOrWhiteSpace(cfg.DesktopPlaybackId) || !playbacks.Any(d => d.Id == cfg.DesktopPlaybackId))
        {
            var deskOut = playbacks.FirstOrDefault(d => d.Id != cfg.HeadsetPlaybackId && d.Name.Contains("Realtek", StringComparison.OrdinalIgnoreCase))
                       ?? playbacks.FirstOrDefault(d => d.Id != cfg.HeadsetPlaybackId);
            if (deskOut != null) cfg.DesktopPlaybackId = deskOut.Id;
        }

        if (string.IsNullOrWhiteSpace(cfg.DesktopCaptureId) || !captures.Any(d => d.Id == cfg.DesktopCaptureId))
        {
            var deskIn = captures.FirstOrDefault(d => d.Id != cfg.HeadsetCaptureId && d.Name.Contains("XOX", StringComparison.OrdinalIgnoreCase))
                      ?? captures.FirstOrDefault(d => d.Id != cfg.HeadsetCaptureId);
            if (deskIn != null) cfg.DesktopCaptureId = deskIn.Id;
        }
    }

    public bool SwitchToHeadset(AudioRoutingConfig cfg)
    {
        EnsureDefaultSelections(cfg);
        bool okOut = SetDefaultDevice(cfg.HeadsetPlaybackId);
        bool okIn = SetDefaultDevice(cfg.HeadsetCaptureId);
        return okOut || okIn;
    }

    public bool SwitchToDesktop(AudioRoutingConfig cfg)
    {
        EnsureDefaultSelections(cfg);
        bool okOut = SetDefaultDevice(cfg.DesktopPlaybackId);
        bool okIn = SetDefaultDevice(cfg.DesktopCaptureId);
        return okOut || okIn;
    }

    public bool IsCurrentlyUsingHeadset(AudioRoutingConfig cfg)
    {
        EnsureDefaultSelections(cfg);
        string curOut = GetDefaultPlaybackId();
        return !string.IsNullOrWhiteSpace(cfg.HeadsetPlaybackId) &&
               string.Equals(curOut, cfg.HeadsetPlaybackId, StringComparison.OrdinalIgnoreCase);
    }

    private List<AudioEndpointInfo> Enumerate(EDataFlow flow)
    {
        var list = new List<AudioEndpointInfo>();
        lock (_lock)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDeviceCollection? col = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                string defId = GetDefaultIdUnsafe(enumerator, flow);

                if (enumerator.EnumAudioEndpoints(flow, 1 /* DEVICE_STATE_ACTIVE */, out col) != 0 || col == null)
                    return list;

                col.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice? dev = null;
                    try
                    {
                        if (col.Item(i, out dev) != 0 || dev == null) continue;
                        dev.GetId(out string id);
                        string name = ReadFriendlyName(dev);
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            list.Add(new AudioEndpointInfo
                            {
                                Id = id,
                                Name = string.IsNullOrWhiteSpace(name) ? id : name.Trim(),
                                IsDefault = string.Equals(id, defId, StringComparison.OrdinalIgnoreCase)
                            });
                        }
                    }
                    finally
                    {
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
            }
            catch { }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }
        return list;
    }

    private string GetDefaultId(EDataFlow flow)
    {
        lock (_lock)
        {
            IMMDeviceEnumerator? enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                return GetDefaultIdUnsafe(enumerator, flow);
            }
            catch { return string.Empty; }
            finally { if (enumerator != null) Marshal.ReleaseComObject(enumerator); }
        }
    }

    private static string GetDefaultIdUnsafe(IMMDeviceEnumerator enumerator, EDataFlow flow)
    {
        IMMDevice? dev = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(flow, ERole.eConsole, out dev) == 0 && dev != null)
            {
                dev.GetId(out string id);
                return id ?? string.Empty;
            }
        }
        catch { }
        finally { if (dev != null) Marshal.ReleaseComObject(dev); }
        return string.Empty;
    }

    private static string ReadFriendlyName(IMMDevice dev)
    {
        IPropertyStore? store = null;
        PROPVARIANT pv = default;
        try
        {
            if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return string.Empty;
            var key = PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out pv) == 0 && pv.vt == 31 && pv.p1 != IntPtr.Zero)
                return Marshal.PtrToStringUni(pv.p1) ?? string.Empty;
        }
        catch { }
        finally
        {
            PropVariantClear(ref pv);
            if (store != null) Marshal.ReleaseComObject(store);
        }
        return string.Empty;
    }
}
