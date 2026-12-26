using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Minimal WinUSB + SetupAPI native bridge for NZXT Kraken Elite (1E71:300C MI_00) bulk LCD transfers.
/// </summary>
internal sealed class WinUsbBulkChannel : IDisposable
{
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    private const uint PIPE_TRANSFER_TIMEOUT = 0x03;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        IntPtr classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Free(IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(
        IntPtr interfaceHandle,
        byte pipeId,
        byte[] buffer,
        uint bufferLength,
        out uint lengthTransferred,
        IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(
        IntPtr interfaceHandle,
        byte pipeId,
        uint policyType,
        uint valueLength,
        ref uint value);

    // Common USB & WinUSB device interface GUIDs
    private static readonly Guid[] CandidateGuids =
    {
        new("A5DCBF10-6530-11D2-901F-00C04FB951ED"), // GUID_DEVINTERFACE_USB_DEVICE
        new("DEE824EF-729B-4A0E-9C14-B7117D33A817"), // GUID_DEVINTERFACE_WINUSB (standard)
        new("88BAE032-5A81-49F0-BC3D-A4FF138216D6"), // Generic USBDevice class
    };

    private SafeFileHandle? _fileHandle;
    private IntPtr _winUsbHandle = IntPtr.Zero;
    public string? DevicePath { get; private set; }
    public bool IsOpen => _winUsbHandle != IntPtr.Zero && _fileHandle != null && !_fileHandle.IsInvalid;

    public bool TryOpen(ushort vid, ushort pid, string? customGuid = null)
    {
        Close();
        string needle = $"vid_{vid:x4}&pid_{pid:x4}";

        var guids = new List<Guid>(CandidateGuids);
        if (!string.IsNullOrWhiteSpace(customGuid) && Guid.TryParse(customGuid, out var parsed))
            guids.Insert(0, parsed);

        // Also inspect registry for DeviceInterfaceGUIDs registered on USB\VID_1E71&PID_300C&MI_00
        foreach (var regGuid in FindRegisteredInterfaceGuids(vid, pid))
        {
            if (!guids.Contains(regGuid))
                guids.Insert(0, regGuid);
        }

        foreach (var guid in guids)
        {
            foreach (var path in EnumerateInterfacePaths(guid))
            {
                string lower = path.ToLowerInvariant();
                if (!lower.Contains(needle)) continue;
                if (lower.Contains("hid#")) continue; // Skip HID interface (MI_01)

                var fh = CreateFile(
                    path,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED,
                    IntPtr.Zero);

                if (fh.IsInvalid)
                {
                    fh.Dispose();
                    continue;
                }

                if (WinUsb_Initialize(fh, out var winUsb))
                {
                    _fileHandle = fh;
                    _winUsbHandle = winUsb;
                    DevicePath = path;

                    uint timeoutMs = 4000;
                    WinUsb_SetPipePolicy(_winUsbHandle, 0x02, PIPE_TRANSFER_TIMEOUT, 4, ref timeoutMs);
                    return true;
                }

                fh.Dispose();
            }
        }

        return false;
    }

    public bool WriteBulk(byte pipeId, byte[] data, int maxChunkSize = 2 * 1024 * 1024)
    {
        if (!IsOpen) return false;
        int offset = 0;
        while (offset < data.Length)
        {
            int len = Math.Min(maxChunkSize, data.Length - offset);
            byte[] chunk = offset == 0 && len == data.Length
                ? data
                : data.AsSpan(offset, len).ToArray();

            if (!WinUsb_WritePipe(_winUsbHandle, pipeId, chunk, (uint)len, out uint transferred, IntPtr.Zero))
                return false;

            if (transferred == 0)
                return false;

            offset += (int)transferred;
        }
        return true;
    }

    private static List<Guid> FindRegisteredInterfaceGuids(ushort vid, ushort pid)
    {
        var result = new List<Guid>();
        try
        {
            string basePath = $@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vid:X4}&PID_{pid:X4}&MI_00";
            using var rootKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(basePath);
            if (rootKey == null) return result;

            foreach (var inst in rootKey.GetSubKeyNames())
            {
                using var dp = rootKey.OpenSubKey($@"{inst}\Device Parameters");
                if (dp == null) continue;
                var val = dp.GetValue("DeviceInterfaceGUIDs");
                if (val is string[] arr)
                {
                    foreach (var s in arr)
                        if (Guid.TryParse(s, out var g)) result.Add(g);
                }
                else if (val is string single && Guid.TryParse(single, out var g2))
                {
                    result.Add(g2);
                }
            }
        }
        catch { }
        return result;
    }

    private static List<string> EnumerateInterfacePaths(Guid interfaceGuid)
    {
        var paths = new List<string>();
        Guid g = interfaceGuid;
        IntPtr infoSet = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE | DIGCF_ALLCLASSES);
        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
            return paths;

        try
        {
            uint idx = 0;
            while (true)
            {
                var ifaceData = new SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
                };

                if (!SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref g, idx, ref ifaceData))
                    break;

                idx++;
                SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize <= 4) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W on x64 is 8, on x86 is 6
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                    {
                        string? devPath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                        if (!string.IsNullOrEmpty(devPath))
                            paths.Add(devPath);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(infoSet);
        }

        return paths;
    }

    public void Close()
    {
        if (_winUsbHandle != IntPtr.Zero)
        {
            WinUsb_Free(_winUsbHandle);
            _winUsbHandle = IntPtr.Zero;
        }
        _fileHandle?.Dispose();
        _fileHandle = null;
        DevicePath = null;
    }

    public void Dispose() => Close();
}
