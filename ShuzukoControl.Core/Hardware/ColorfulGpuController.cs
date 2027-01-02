using System.Reflection;
using System.Runtime.InteropServices;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Direct bridge matching iGameCenter.Service.exe's exact initialization & render sequence
/// for Colorful iGame GeForce RTX 5060 Ti Ultra W OC 8GB-V (LED3 AD-version):
///   1) iGameEasyCalc.Init()
///   2) iGameGCard.Init() -> GetDeviceList()
///   3) SetEnable + Set_DeviceCalc + Set_EasyCalc_Effects + iGameEasyCalc.Set_Effects
/// Keeps the EasyCalc/GCard session alive for the lifetime of Shuzuko Control without running iGameCenterService.
/// </summary>
public sealed class ColorfulGpuController : IDisposable
{
    public const string DefaultInstallDir = @"C:\Program Files\iGameCenter";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string? lpPathName);

    private readonly object _lock = new();
    private Assembly? _contractsAsm;
    private Type? _easyCalcType;
    private Type? _gCardType;
    private object? _gCardInstance;
    private object? _gpuDevice;
    private string _installDir = DefaultInstallDir;

    public bool IsConnected => _gCardInstance != null && _gpuDevice != null;
    public bool UsingBundledLibs { get; private set; }
    public string ActiveBackend => IsConnected
        ? (UsingBundledLibs ? "Bundled iGameAPI" : "System iGameAPI")
        : "Disconnected";
    public string DetectedCardName { get; private set; } = "Colorful iGame RTX 5060 Ti Ultra W";
    public int DetectedDeviceCount => _gpuDevice != null ? 1 : 0;
    public string LastError { get; private set; } = string.Empty;

    public static string? ResolveApiDirectory(string? explicitDir = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDir))
            candidates.Add(explicitDir);

        // 1) Priority: self-contained libraries bundled inside Shuzuko Control (works even after uninstalling iGameCenter!)
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "VendorLibs", "Colorful"));
        // 2) Fallback: legacy system installation of iGameCenter
        candidates.Add(DefaultInstallDir);

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "iGameAPI.Contracts.dll")) &&
                Directory.Exists(Path.Combine(dir, "iGameAPI")))
                return dir;
        }
        return null;
    }

    public bool Connect(string? installDir = null)
    {
        lock (_lock)
        {
            Disconnect();
            string? resolved = ResolveApiDirectory(installDir);
            if (resolved == null)
            {
                LastError = "Colorful GPU API libraries not found in VendorLibs\\Colorful or C:\\Program Files\\iGameCenter.";
                return false;
            }

            _installDir = resolved;
            UsingBundledLibs = !string.Equals(
                Path.GetFullPath(_installDir).TrimEnd('\\'),
                Path.GetFullPath(DefaultInstallDir).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);

            string contractsPath = Path.Combine(_installDir, "iGameAPI.Contracts.dll");
            string apiSubDir = Path.Combine(_installDir, "iGameAPI");

            string prevCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = _installDir;
                SetDllDirectory(apiSubDir);

                _contractsAsm = Assembly.LoadFrom(contractsPath);
                _easyCalcType = _contractsAsm.GetType("iGameAPI.Contracts.LED.iGameEasyCalc");
                _gCardType = _contractsAsm.GetType("iGameAPI.Contracts.LED.iGameGCard");

                if (_easyCalcType == null || _gCardType == null)
                {
                    LastError = "Could not load iGameEasyCalc or iGameGCard from iGameAPI.Contracts.dll.";
                    return false;
                }

                // Exact iGameCenter.Service.LED.LEDAPIService.Init() order:
                // 1) Initialize EasyCalc engine first
                _easyCalcType.GetMethod("Init", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);

                // 2) Instantiate & initialize iGameGCard (connects RTX 5060 Ti to EasyCalc)
                _gCardInstance = Activator.CreateInstance(_gCardType, nonPublic: true);
                if (_gCardInstance == null)
                {
                    LastError = "Failed to create iGameGCard instance.";
                    return false;
                }

                _gCardType.GetMethod("Init", BindingFlags.Public | BindingFlags.Instance)?.Invoke(_gCardInstance, null);

                var listObj = _gCardType.GetMethod("GetDeviceList", BindingFlags.Public | BindingFlags.Instance)?.Invoke(_gCardInstance, null);
                if (listObj is Array arr && arr.Length > 0)
                {
                    _gpuDevice = arr.GetValue(0);
                    if (_gpuDevice != null)
                    {
                        var nameVal = _gpuDevice.GetType().GetField("Name")?.GetValue(_gpuDevice) as string;
                        if (!string.IsNullOrWhiteSpace(nameVal))
                            DetectedCardName = nameVal.Trim('\0', ' ');
                    }
                    LastError = string.Empty;
                    return true;
                }

                LastError = "No Colorful GPU reported by iGameGCard (ensure iGameCenterService is stopped).";
                Disconnect();
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.InnerException?.Message ?? ex.Message;
                Disconnect();
                return false;
            }
            finally
            {
                Environment.CurrentDirectory = prevCwd;
                SetDllDirectory(null);
            }
        }
    }

    public bool ApplyZone(RgbZoneConfig config)
    {
        lock (_lock)
        {
            if (!IsConnected || _contractsAsm == null || _gCardType == null || _easyCalcType == null || _gCardInstance == null || _gpuDevice == null)
                return false;

            string prevCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = _installDir;

                var paramType = _contractsAsm.GetType("iGameAPI.Contracts.LED.iGameEasyCalc_LEDParameter");
                var ledTypeEnum = _contractsAsm.GetType("iGameAPI.Contracts.LED.iGameEasyCalc_LEDType");
                var rgbType = _contractsAsm.GetType("iGameAPI.Contracts.LED.RGB");
                if (paramType == null || ledTypeEnum == null || rgbType == null)
                    return false;

                var (r, g, b) = config.Effect == RgbEffectMode.Off
                    ? ((byte)0, (byte)0, (byte)0)
                    : config.GetPrimaryRgb();

                object rgb = Activator.CreateInstance(rgbType)!;
                rgbType.GetField("R")?.SetValue(rgb, r);
                rgbType.GetField("G")?.SetValue(rgb, g);
                rgbType.GetField("B")?.SetValue(rgb, b);

                int ledTypeVal = config.Effect switch
                {
                    RgbEffectMode.Off => 0,          // Sleep
                    RgbEffectMode.Static => 1,       // Static
                    RgbEffectMode.Breathing => 2,    // Breath
                    RgbEffectMode.ColorCycle => 3,   // ColorCycle
                    RgbEffectMode.RainbowWave => 4,  // Rainbow
                    RgbEffectMode.Marquee => 5,      // Tune
                    RgbEffectMode.StarryNight => 8,  // StarryNight
                    RgbEffectMode.Pulse => 17,       // Pulse
                    _ => 1
                };

                object param = Activator.CreateInstance(paramType)!;
                paramType.GetField("LEDType")?.SetValue(param, Enum.ToObject(ledTypeEnum, ledTypeVal));
                paramType.GetField("Color")?.SetValue(param, rgb);
                paramType.GetField("Brightness")?.SetValue(param, config.Effect == RgbEffectMode.Off ? 0f : Math.Clamp(config.Brightness, 0, 100) / 100f);
                paramType.GetField("Speed")?.SetValue(param, Math.Clamp(config.Speed + 1, 1, 5));
                paramType.GetField("LEDCount")?.SetValue(param, 24);
                paramType.GetField("FPS")?.SetValue(param, 30);
                paramType.GetField("Direction")?.SetValue(param, config.ReverseDirection ? 1 : 0);

                // 1) Enable device
                _gCardType.GetMethod("SetEnable", BindingFlags.Public | BindingFlags.Instance)
                    ?.Invoke(_gCardInstance, new object[] { _gpuDevice, config.Effect != RgbEffectMode.Off });

                // 2) Push device calculation parameter to iGameGCard
                _gCardType.GetMethod("Set_DeviceCalc", new[] { _gpuDevice.GetType(), paramType })
                    ?.Invoke(_gCardInstance, new object[] { _gpuDevice, param });

                // 3) Activate EasyCalc effect mode on the card
                _gCardType.GetMethod("Set_EasyCalc_Effects", new[] { _gpuDevice.GetType() })
                    ?.Invoke(_gCardInstance, new object[] { _gpuDevice });

                // 4) Drive the EasyCalc render engine with the exact parameter
                _easyCalcType.GetMethod("Set_Effects", BindingFlags.Public | BindingFlags.Static)
                    ?.Invoke(null, new object[] { param });

                LastError = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.InnerException?.Message ?? ex.Message;
                return false;
            }
            finally
            {
                Environment.CurrentDirectory = prevCwd;
                SetDllDirectory(null);
            }
        }
    }

    public void Disconnect()
    {
        if (_gCardInstance != null && _gCardType != null)
        {
            string prevCwd = Environment.CurrentDirectory;
            try
            {
                if (Directory.Exists(_installDir)) Environment.CurrentDirectory = _installDir;
                _gCardType.GetMethod("UnInit", BindingFlags.Public | BindingFlags.Instance)?.Invoke(_gCardInstance, null);
            }
            catch { }
            finally { Environment.CurrentDirectory = prevCwd; }
        }
        _gCardInstance = null;
        _gpuDevice = null;
    }

    public void Dispose()
    {
        lock (_lock) Disconnect();
    }
}
