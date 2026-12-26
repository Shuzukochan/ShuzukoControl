using LibreHardwareMonitor.Hardware;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Wraps LibreHardwareMonitorLib for Intel Core i5-14400F, Colorful RTX 5060 Ti, and MSI B760M Super I/O fan sensors & PWM controls.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
                sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    private readonly object _lock = new();
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly Dictionary<string, ISensor> _controlSensors = new();
    private readonly HashSet<string> _modifiedControls = new();
    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public string LastError { get; private set; } = string.Empty;

    public HardwareMonitorService()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true,
            IsMemoryEnabled = true,
            IsStorageEnabled = false,
            IsNetworkEnabled = false
        };
    }

    public bool Open()
    {
        lock (_lock)
        {
            if (_isOpen) return true;
            try
            {
                _computer.Open();
                _computer.Accept(_visitor);
                _isOpen = true;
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

    public void PopulateTelemetry(HardwareTelemetry telemetry)
    {
        lock (_lock)
        {
            if (!_isOpen) return;
            try
            {
                _computer.Accept(_visitor);
                _controlSensors.Clear();

                foreach (var hw in _computer.Hardware)
                {
                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            telemetry.CpuName = hw.Name;
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Temperature &&
                                    (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                     s.Name.Contains("Core Max", StringComparison.OrdinalIgnoreCase)) &&
                                    s.Value.HasValue)
                                {
                                    telemetry.CpuTempC = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Load &&
                                         s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.CpuLoadPercent = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Power &&
                                         s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.CpuPowerWatts = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Clock &&
                                         s.Name.Contains("Core #1", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.CpuClockMhz = s.Value.Value;
                                }
                            }
                            break;

                        case HardwareType.GpuNvidia:
                            telemetry.GpuName = hw.Name;
                            var gpuFanRpms = new Dictionary<int, int>();
                            var gpuFanControls = new List<ISensor>();
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Temperature &&
                                    s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) &&
                                    s.Value.HasValue)
                                {
                                    telemetry.GpuTempC = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Load &&
                                         s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.GpuLoadPercent = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Power &&
                                         s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.GpuPowerWatts = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.Clock &&
                                         s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.GpuClockMhz = s.Value.Value;
                                }
                                else if (s.SensorType == SensorType.SmallData &&
                                         s.Name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.GpuVramUsedGb = s.Value.Value / 1024f;
                                }
                                else if (s.SensorType == SensorType.SmallData &&
                                         s.Name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase) &&
                                         s.Value.HasValue)
                                {
                                    telemetry.GpuVramTotalGb = s.Value.Value / 1024f;
                                }
                                else if (s.SensorType == SensorType.Fan && s.Value.HasValue)
                                {
                                    gpuFanRpms[s.Index] = (int)Math.Round(s.Value.Value);
                                }
                                else if (s.SensorType == SensorType.Control)
                                {
                                    gpuFanControls.Add(s);
                                }
                            }

                            foreach (var ctrl in gpuFanControls)
                            {
                                string id = $"gpu_fan_{ctrl.Index}";
                                _controlSensors[id] = ctrl;
                                gpuFanRpms.TryGetValue(ctrl.Index, out int rpm);
                                telemetry.Fans.Add(new FanChannelTelemetry
                                {
                                    Id = id,
                                    Name = $"RTX 5060 Ti Fan #{ctrl.Index}",
                                    Source = "Colorful GPU",
                                    Rpm = rpm,
                                    DutyPercent = ctrl.Value ?? 0f,
                                    CanControl = ctrl.Control != null,
                                    MinDuty = 0,
                                    MaxDuty = 100
                                });
                            }
                            break;

                        case HardwareType.Memory:
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Load && s.Name.Equals("Memory", StringComparison.OrdinalIgnoreCase) && s.Value.HasValue)
                                    telemetry.RamLoadPercent = s.Value.Value;
                                else if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase) && s.Value.HasValue)
                                    telemetry.RamUsedGb = s.Value.Value;
                                else if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase) && s.Value.HasValue)
                                    telemetry.RamTotalGb = telemetry.RamUsedGb + s.Value.Value;
                            }
                            break;

                        case HardwareType.Motherboard:
                            foreach (var sub in hw.SubHardware)
                            {
                                var fanRpms = new Dictionary<int, int>();
                                var controls = new List<ISensor>();
                                foreach (var s in sub.Sensors)
                                {
                                    if (s.SensorType == SensorType.Fan && s.Value.HasValue)
                                        fanRpms[s.Index] = (int)Math.Round(s.Value.Value);
                                    else if (s.SensorType == SensorType.Control)
                                        controls.Add(s);
                                }

                                foreach (var ctrl in controls)
                                {
                                    fanRpms.TryGetValue(ctrl.Index, out int rpm);
                                    string id = $"mb_fan_{ctrl.Index}";
                                    _controlSensors[id] = ctrl;
                                    // Include headers that report RPM > 0 or have active PWM control
                                    if (rpm > 0 || ctrl.Control != null)
                                    {
                                        string friendly = ctrl.Index switch
                                        {
                                            0 => "MSI CPU_FAN1",
                                            1 => "MSI PUMP_FAN1",
                                            _ => $"MSI SYS_FAN{ctrl.Index - 1}"
                                        };
                                        telemetry.Fans.Add(new FanChannelTelemetry
                                        {
                                            Id = id,
                                            Name = $"{friendly} ({ctrl.Name})",
                                            Source = "MSI Mainboard",
                                            Rpm = rpm,
                                            DutyPercent = ctrl.Value ?? 0f,
                                            CanControl = ctrl.Control != null,
                                            MinDuty = 0,
                                            MaxDuty = 100
                                        });
                                    }
                                }
                            }
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }
    }

    public bool SetFanDuty(string channelId, float? dutyPercent)
    {
        lock (_lock)
        {
            if (!_controlSensors.TryGetValue(channelId, out var sensor) || sensor.Control == null)
                return false;

            try
            {
                if (dutyPercent.HasValue)
                {
                    float clamped = Math.Clamp(dutyPercent.Value, 0f, 100f);
                    sensor.Control.SetSoftware(clamped);
                    _modifiedControls.Add(channelId);
                }
                else
                {
                    sensor.Control.SetDefault();
                    _modifiedControls.Remove(channelId);
                }
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public void RestoreAllFansToDefault()
    {
        lock (_lock)
        {
            foreach (var id in _modifiedControls.ToList())
            {
                if (_controlSensors.TryGetValue(id, out var sensor) && sensor.Control != null)
                {
                    try { sensor.Control.SetDefault(); } catch { }
                }
            }
            _modifiedControls.Clear();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            RestoreAllFansToDefault();
            if (_isOpen)
            {
                try { _computer.Close(); } catch { }
                _isOpen = false;
            }
        }
    }
}
