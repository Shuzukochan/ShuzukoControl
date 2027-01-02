using System.Diagnostics;
using System.Text.Json;
using ShuzukoControl.Core.Models;
using SkiaSharp;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Central hardware orchestrator uniting NZXT Kraken Elite + NZXT RGB + MSI B760M + Colorful RTX 5060 Ti Ultra W.
/// </summary>
public sealed class ShuzukoEngine : IDisposable
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ShuzukoControl",
        "settings.json");

    public HardwareMonitorService Monitor { get; } = new();
    public KrakenEliteController Kraken { get; } = new();
    public NzxtRgbController NzxtRgb { get; } = new();
    public MsiMysticLightController MsiMystic { get; } = new();
    public ColorfulGpuController ColorfulGpu { get; } = new();
    public RazerHeadsetController RazerHeadset { get; } = new();
    public XinmengKeyboardController XinmengKeyboard { get; } = new();
    public GoodbyeDpiManager GoodbyeDpi { get; } = new();
    public VoiceAiManager VoiceAi { get; } = new();
    public WindowsAudioSwitcher AudioSwitcher { get; } = new();
    public PeripheralBatteryService Peripherals { get; }

    public AppSettings Settings { get; private set; } = new();
    public HardwareTelemetry LatestTelemetry { get; private set; } = new();

    public event Action<HardwareTelemetry>? TelemetryUpdated;
    public event Action<SKBitmap>? KrakenPreviewUpdated;
    public event Action<LowBatteryAlertEventArgs>? LowBatteryAlertTriggered;

    private List<PeripheralBatteryInfo> _cachedPeripherals = new();
    private DateTime _lastPeripheralPoll = DateTime.MinValue;
    private DateTime _lastDockCheck = DateTime.MinValue;
    private bool? _lastEarbudsActive;
    private bool? _lastGameRunning;
    private readonly Dictionary<string, (DateTime LastNotified, bool SentCritical)> _batteryAlertHistory = new();

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private Task? _lcdTask;
    private bool _lcdNeedsImmediatePush = true;

    public ShuzukoEngine()
    {
        Peripherals = new PeripheralBatteryService(RazerHeadset, XinmengKeyboard);
        LoadSettings();
    }

    public void InitializeHardware()
    {
        // Auto-install bundled signed PawnIO driver silently on first run (requires Admin)
        PawnIoManager.EnsureInstalledSilently(AppContext.BaseDirectory);

        Monitor.Open();
        Kraken.Connect();
        NzxtRgb.Connect();
        MsiMystic.Connect();
        ColorfulGpu.Connect();

        if (!File.Exists(SettingsPath) && Kraken.IsConnected)
        {
            Settings.KrakenLcd.OrientationDegrees = Kraken.CurrentOrientation;
            Settings.KrakenLcd.Brightness = Kraken.CurrentBrightness;
        }

        EnsureDefaultFanChannels();

        if (Settings.AutoApplyOnStartup)
        {
            ApplyRgbProfile();
            ApplyKrakenLcdSettings();
        }

        if (Settings.XinmengKeyboard.AutoSyncTimeOnStartup && XinmengKeyboard.IsConnected)
        {
            _ = Task.Run(() => XinmengKeyboard.SyncTimeNow());
        }

        if (Settings.GoodbyeDpi.AutoStartWithApp && GoodbyeDpi.IsInstalled(Settings.GoodbyeDpi))
        {
            _ = Task.Run(() => GoodbyeDpi.Start(Settings.GoodbyeDpi));
        }
    }

    public void ReconnectAll()
    {
        Kraken.Connect();
        NzxtRgb.Connect();
        MsiMystic.Connect();
        ColorfulGpu.Connect();
        _lcdNeedsImmediatePush = true;
    }

    public void StartLoops()
    {
        StopLoops();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _pollTask = Task.Run(() => PollLoopAsync(ct), ct);
        _lcdTask = Task.Run(() => LcdLoopAsync(ct), ct);
    }

    public void StopLoops()
    {
        _cts?.Cancel();
        try { _pollTask?.Wait(1500); } catch { }
        try { _lcdTask?.Wait(1500); } catch { }
        _cts?.Dispose();
        _cts = null;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var t = CollectTelemetryOnce();
                LatestTelemetry = t;
                EvaluateAndApplyFanCurves(t);
                TelemetryUpdated?.Invoke(t);
            }
            catch { }

            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private string _lastLcdStateKey = string.Empty;

    private async Task LcdLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var cfg = Settings.KrakenLcd;
                using var frame = KrakenLcdRenderer.RenderFrame(cfg, LatestTelemetry);

                // Notify UI preview with a copy
                KrakenPreviewUpdated?.Invoke(frame.Copy());

                if (Kraken.IsConnected)
                {
                    if (cfg.Mode == KrakenLcdDisplayMode.LiquidNative)
                    {
                        if (_lcdNeedsImmediatePush)
                        {
                            Kraken.SetLcdLiquidNativeMode();
                            _lcdNeedsImmediatePush = false;
                        }
                    }
                    else if (cfg.Mode == KrakenLcdDisplayMode.MediaOnly && KrakenLcdRenderer.HasAnimatedGifLoaded(cfg.CustomMediaPath)
                             && Math.Abs(cfg.MediaZoom - 1.0) < 0.01 && Math.Abs(cfg.MediaOffsetX) < 0.01 && Math.Abs(cfg.MediaOffsetY) < 0.01)
                    {
                        // Full-speed native animated GIF playback when uncropped
                        if (_lcdNeedsImmediatePush)
                        {
                            Kraken.PushLcdGifFile(cfg.CustomMediaPath);
                            _lcdNeedsImmediatePush = false;
                        }
                    }
                    else if (cfg.Mode == KrakenLcdDisplayMode.MediaOnly)
                    {
                        bool isGifBg = KrakenLcdRenderer.HasAnimatedGifLoaded(cfg.CustomMediaPath);
                        if (_lcdNeedsImmediatePush || isGifBg)
                        {
                            using var pushFrame = isGifBg
                                ? KrakenLcdRenderer.RenderFrame(cfg, LatestTelemetry, advanceGifFrame: true)
                                : frame.Copy();
                            KrakenPreviewUpdated?.Invoke(pushFrame.Copy());
                            if (Kraken.PushLcdFrame(pushFrame, cfg.OrientationDegrees))
                                _lcdNeedsImmediatePush = false;
                        }
                    }
                    else
                    {
                        // Live telemetry overlay (works over solid color, custom PNG/JPG, OR animated GIF frames with Zoom & Pan!)
                        bool isGifBg = KrakenLcdRenderer.HasAnimatedGifLoaded(cfg.CustomMediaPath);
                        var m1 = KrakenLcdRenderer.FormatMetric(cfg.PrimaryMetric, LatestTelemetry);
                        var m2 = KrakenLcdRenderer.FormatMetric(cfg.SecondaryMetric, LatestTelemetry);
                        string stateKey = $"{cfg.Mode}|{cfg.PrimaryMetric}|{cfg.SecondaryMetric}|{cfg.OrientationDegrees}|{cfg.BackgroundHex}|{cfg.PrimaryAccentHex}|{cfg.SecondaryAccentHex}|{cfg.CustomMediaPath}|{cfg.BackgroundDimPercent}|{cfg.MediaZoom:0.00}|{cfg.MediaOffsetX:0.00}|{cfg.MediaOffsetY:0.00}|" +
                                          $"{m1.Value}|{m2.Value}|{LatestTelemetry.LiquidTempC:0.0}|{DateTime.Now:HH:mm}";
                        if (_lcdNeedsImmediatePush || isGifBg || stateKey != _lastLcdStateKey)
                        {
                            using var pushFrame = isGifBg
                                ? KrakenLcdRenderer.RenderFrame(cfg, LatestTelemetry, advanceGifFrame: true)
                                : frame.Copy();
                            KrakenPreviewUpdated?.Invoke(pushFrame.Copy());
                            if (Kraken.PushLcdFrame(pushFrame, cfg.OrientationDegrees))
                            {
                                _lastLcdStateKey = stateKey;
                                _lcdNeedsImmediatePush = false;
                            }
                        }
                    }
                }
            }
            catch { }

            int delayMs = Math.Clamp(Settings.KrakenLcd.RefreshIntervalSeconds, 2, 10) * 1000;
            try { await Task.Delay(delayMs, ct); } catch (OperationCanceledException) { break; }
        }
    }

    public void ForceRefreshPeripherals()
    {
        _lastPeripheralPoll = DateTime.MinValue;
        PollPeripheralsIfDue(force: true);
    }

    private void PollPeripheralsIfDue(bool force = false)
    {
        // Poll wireless keyboard & mouse politely every 30s so typing/sleep is never disturbed
        if (!force && (DateTime.Now - _lastPeripheralPoll).TotalSeconds < 30)
            return;

        _lastPeripheralPoll = DateTime.Now;
        try
        {
            _cachedPeripherals = Peripherals.ReadAll();
            CheckLowBatteryAlerts(_cachedPeripherals);
        }
        catch { }
    }

    private void CheckLowBatteryAlerts(List<PeripheralBatteryInfo> list)
    {
        if (!Settings.EnableBatteryAlerts) return;
        int threshold = Math.Clamp(Settings.LowBatteryThreshold, 5, 50);
        int criticalThreshold = Math.Min(10, threshold);

        foreach (var dev in list)
        {
            if (!dev.IsConnected || dev.BatteryPercent < 0) continue;

            if (dev.IsCharging || dev.BatteryPercent > threshold + 3)
            {
                // Reset alert cooldown once plugged in or charged above threshold
                _batteryAlertHistory.Remove(dev.Id);
                continue;
            }

            if (dev.BatteryPercent <= threshold)
            {
                bool isCritical = dev.BatteryPercent <= criticalThreshold;
                bool shouldNotify = false;

                if (!_batteryAlertHistory.TryGetValue(dev.Id, out var hist))
                {
                    shouldNotify = true;
                }
                else if (isCritical && !hist.SentCritical)
                {
                    shouldNotify = true; // Escalate once when dropping into critical <= 10%
                }
                else if ((DateTime.Now - hist.LastNotified).TotalMinutes >= 20)
                {
                    shouldNotify = true; // Gentle reminder every 20 minutes while still low
                }

                if (shouldNotify)
                {
                    _batteryAlertHistory[dev.Id] = (DateTime.Now, isCritical);
                    LowBatteryAlertTriggered?.Invoke(new LowBatteryAlertEventArgs
                    {
                        DeviceId = dev.Id,
                        DeviceName = dev.Name,
                        BatteryPercent = dev.BatteryPercent,
                        IsCritical = isCritical
                    });
                }
            }
        }
    }

    public bool SwitchAudioToHeadset()
    {
        bool ok = AudioSwitcher.SwitchToHeadset(Settings.AudioRouting);
        LatestTelemetry.UsingHeadsetAudio = AudioSwitcher.IsCurrentlyUsingHeadset(Settings.AudioRouting);
        return ok;
    }

    public bool SwitchAudioToDesktop()
    {
        bool ok = AudioSwitcher.SwitchToDesktop(Settings.AudioRouting);
        LatestTelemetry.UsingHeadsetAudio = AudioSwitcher.IsCurrentlyUsingHeadset(Settings.AudioRouting);
        return ok;
    }

    public bool ToggleAudioOutput()
    {
        return AudioSwitcher.IsCurrentlyUsingHeadset(Settings.AudioRouting)
            ? SwitchAudioToDesktop()
            : SwitchAudioToHeadset();
    }

    private void EvaluateSmartAudioSwitch()
    {
        if ((DateTime.Now - _lastDockCheck).TotalSeconds < 2)
            return;
        _lastDockCheck = DateTime.Now;

        var cfg = Settings.AudioRouting;

        // 1) Auto-switch on Razer Hammerhead dock / undock (24/7 plugged dock workflow!)
        if (cfg.AutoSwitchOnRazerDock)
        {
            var (donglePresent, active) = RazerHeadset.CheckEarbudsActiveFast();
            if (donglePresent)
            {
                if (_lastEarbudsActive == null)
                {
                    // On app startup, align Windows audio cleanly with actual earbud dock state
                    _lastEarbudsActive = active;
                    if (active) AudioSwitcher.SwitchToHeadset(cfg);
                    else AudioSwitcher.SwitchToDesktop(cfg);
                }
                else if (active != _lastEarbudsActive.Value)
                {
                    _lastEarbudsActive = active;
                    if (active)
                        AudioSwitcher.SwitchToHeadset(cfg);
                    else
                        AudioSwitcher.SwitchToDesktop(cfg);

                    // Trigger immediate peripheral card refresh so Docked/Active badge updates right away
                    _lastPeripheralPoll = DateTime.MinValue;
                }
            }
        }

        // 2) Optional: auto-switch when target game (e.g., cs2) starts or exits
        if (cfg.AutoSwitchOnGame && !string.IsNullOrWhiteSpace(cfg.GameProcessNames))
        {
            var names = cfg.GameProcessNames
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool running = false;
            foreach (var n in names)
            {
                string procName = n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
                if (Process.GetProcessesByName(procName).Length > 0)
                {
                    running = true;
                    break;
                }
            }

            if (_lastGameRunning != null && running != _lastGameRunning.Value)
            {
                if (running) AudioSwitcher.SwitchToHeadset(cfg);
                else AudioSwitcher.SwitchToDesktop(cfg);
            }
            _lastGameRunning = running;
        }
        // 3) Riot Vanguard safety: auto-pause GoodbyeDPI & unload WinDivert ONLY for Riot games (never Steam/CS2)
        GoodbyeDpi.EvaluateRiotVanguardAutoPause(Settings.GoodbyeDpi);
    }

    public HardwareTelemetry CollectTelemetryOnce()
    {
        EvaluateSmartAudioSwitch();
        PollPeripheralsIfDue();

        var t = new HardwareTelemetry
        {
            Timestamp = DateTime.Now,
            KrakenConnected = Kraken.IsConnected,
            KrakenFirmware = Kraken.FirmwareVersion,
            NzxtRgbConnected = NzxtRgb.IsConnected,
            MsiMysticConnected = MsiMystic.IsConnected,
            ColorfulRgbConnected = ColorfulGpu.IsConnected,
            Peripherals = _cachedPeripherals.ToList(),
            UsingHeadsetAudio = AudioSwitcher.IsCurrentlyUsingHeadset(Settings.AudioRouting),
            RazerEarbudsDocked = RazerHeadset.LatestState.IsDocked
        };

        Monitor.PopulateTelemetry(t);

        if (Kraken.IsConnected)
        {
            var ks = Kraken.ReadStatus();
            if (ks != null)
            {
                t.LiquidTempC = ks.LiquidTempC;
                t.KrakenPumpRpm = ks.PumpRpm;
                t.KrakenPumpDuty = ks.PumpDuty;
                t.KrakenFanRpm = ks.FanRpm;
                t.KrakenFanDuty = ks.FanDuty;

                t.Fans.Insert(0, new FanChannelTelemetry
                {
                    Id = "nzxt_fan",
                    Name = "3x NZXT Radiator Fans",
                    Source = "NZXT Kraken",
                    Rpm = ks.FanRpm,
                    DutyPercent = ks.FanDuty,
                    CanControl = true,
                    MinDuty = 0,
                    MaxDuty = 100
                });

                t.Fans.Insert(0, new FanChannelTelemetry
                {
                    Id = "nzxt_pump",
                    Name = "NZXT Kraken Pump",
                    Source = "NZXT Kraken",
                    Rpm = ks.PumpRpm,
                    DutyPercent = ks.PumpDuty,
                    CanControl = true,
                    MinDuty = 20,
                    MaxDuty = 100
                });
            }
        }

        return t;
    }

    private readonly Dictionary<string, int?> _lastAppliedDuty = new();

    private void EvaluateAndApplyFanCurves(HardwareTelemetry t)
    {
        foreach (var cfg in Settings.FanChannels)
        {
            if (cfg.Mode == FanControlMode.Auto)
            {
                if (_lastAppliedDuty.TryGetValue(cfg.ChannelId, out var prev) && prev == null)
                    continue;

                if (cfg.ChannelId.StartsWith("mb_fan_") || cfg.ChannelId.StartsWith("gpu_fan_"))
                    Monitor.SetFanDuty(cfg.ChannelId, null);

                _lastAppliedDuty[cfg.ChannelId] = null;
                continue;
            }

            float temp = cfg.Source switch
            {
                TempSource.Cpu => t.CpuTempC,
                TempSource.Gpu => t.GpuTempC,
                TempSource.Liquid => t.LiquidTempC > 0 ? t.LiquidTempC : t.CpuTempC,
                TempSource.MaxCpuGpu => Math.Max(t.CpuTempC, t.GpuTempC),
                _ => t.CpuTempC
            };

            int minDuty = cfg.ChannelId == "nzxt_pump" ? 20 : 0;
            int duty = cfg.EvaluateDuty(temp, minDuty: minDuty, maxDuty: 100);

            // Only write to hardware when target duty actually changed — prevents spamming USB HID / Super I/O!
            if (_lastAppliedDuty.TryGetValue(cfg.ChannelId, out var last) && last == duty)
                continue;

            bool ok = false;
            if (cfg.ChannelId == "nzxt_pump" && Kraken.IsConnected)
                ok = Kraken.SetPumpFixedDuty(duty);
            else if (cfg.ChannelId == "nzxt_fan" && Kraken.IsConnected)
                ok = Kraken.SetFanFixedDuty(duty);
            else if (cfg.ChannelId.StartsWith("mb_fan_") || cfg.ChannelId.StartsWith("gpu_fan_"))
                ok = Monitor.SetFanDuty(cfg.ChannelId, duty);

            if (ok) _lastAppliedDuty[cfg.ChannelId] = duty;
        }
    }

    public void ApplyRgbProfile()
    {
        var rgb = Settings.Rgb;
        var nzxtCfg = rgb.SyncAllZones ? rgb.MasterZone : rgb.NzxtFansZone;
        var msiCfg = rgb.SyncAllZones ? rgb.MasterZone : rgb.MsiCaseFansZone;
        var gpuCfg = rgb.SyncAllZones ? rgb.MasterZone : rgb.ColorfulGpuZone;

        if (NzxtRgb.IsConnected) NzxtRgb.ApplyZone(nzxtCfg);
        if (MsiMystic.IsConnected) MsiMystic.ApplyZone(msiCfg);
        if (ColorfulGpu.IsConnected) ColorfulGpu.ApplyZone(gpuCfg);
        if (Settings.XinmengKeyboard.SyncWithCaseRgb && XinmengKeyboard.IsConnected)
        {
            var kbZone = rgb.SyncAllZones ? rgb.MasterZone : gpuCfg;
            _ = Task.Run(() => XinmengKeyboard.ApplyRgbZone(kbZone, Settings.XinmengKeyboard));
        }
    }

    public void ApplyKrakenLcdSettings()
    {
        if (Kraken.IsConnected)
            Kraken.SetLcdSettings(Settings.KrakenLcd.Brightness, Settings.KrakenLcd.OrientationDegrees);
        _lcdNeedsImmediatePush = true;
    }

    public void ApplyPreset(string presetName)
    {
        Settings.ActivePresetName = presetName;
        EnsureDefaultFanChannels();

        switch (presetName)
        {
            case "Silent":
                foreach (var f in Settings.FanChannels)
                {
                    f.Mode = FanControlMode.Curve;
                    f.CurvePoints = f.ChannelId == "nzxt_pump"
                        ? new() { new(25, 55), new(35, 65), new(45, 80), new(55, 100) }
                        : new() { new(30, 25), new(50, 35), new(70, 55), new(85, 80) };
                }
                break;

            case "Performance":
                foreach (var f in Settings.FanChannels)
                {
                    f.Mode = FanControlMode.Curve;
                    f.CurvePoints = f.ChannelId == "nzxt_pump"
                        ? new() { new(25, 80), new(35, 90), new(45, 100) }
                        : new() { new(30, 45), new(50, 65), new(65, 85), new(75, 100) };
                }
                break;

            case "Stealth":
                Settings.Rgb.SyncAllZones = true;
                Settings.Rgb.MasterZone.Effect = RgbEffectMode.Off;
                Settings.KrakenLcd.Brightness = 0;
                ApplyRgbProfile();
                ApplyKrakenLcdSettings();
                break;

            default: // Balanced
                foreach (var f in Settings.FanChannels)
                {
                    f.Mode = FanControlMode.Curve;
                    f.CurvePoints = f.ChannelId == "nzxt_pump"
                        ? new() { new(25, 65), new(35, 75), new(45, 90), new(55, 100) }
                        : new() { new(30, 32), new(50, 48), new(68, 70), new(82, 100) };
                }
                break;
        }

        SaveSettings();
    }

    public void EnsureDefaultFanChannels()
    {
        if (Settings.FanChannels.Count == 0)
        {
            Settings.FanChannels.Add(new FanChannelConfig
            {
                ChannelId = "nzxt_pump",
                DisplayName = "NZXT Kraken Pump",
                Mode = FanControlMode.Curve,
                Source = TempSource.Liquid,
                FixedDuty = 75,
                CurvePoints = new() { new(25, 65), new(35, 75), new(45, 90), new(55, 100) }
            });
            Settings.FanChannels.Add(new FanChannelConfig
            {
                ChannelId = "nzxt_fan",
                DisplayName = "3x NZXT Radiator Fans",
                Mode = FanControlMode.Curve,
                Source = TempSource.Liquid,
                FixedDuty = 55,
                CurvePoints = new() { new(25, 35), new(35, 50), new(45, 75), new(55, 100) }
            });
        }

        // Auto-discover any MSI / GPU controllable fans not yet in Settings
        var snap = CollectTelemetryOnce();
        foreach (var f in snap.Fans)
        {
            if (f.CanControl && Settings.FanChannels.All(c => c.ChannelId != f.Id))
            {
                Settings.FanChannels.Add(new FanChannelConfig
                {
                    ChannelId = f.Id,
                    DisplayName = f.Name,
                    Mode = FanControlMode.Auto,
                    Source = f.Source.Contains("GPU") ? TempSource.Gpu : TempSource.MaxCpuGpu,
                    FixedDuty = 50
                });
            }
        }
    }

    public void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                // Seamless one-time migration from legacy OmniRig profile path
                string legacyPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "OmniRig",
                    "settings.json");
                if (File.Exists(legacyPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                    File.Copy(legacyPath, SettingsPath, overwrite: false);
                }
            }

            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) Settings = loaded;
            }
        }
        catch { }
    }

    public void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }

    public void Dispose()
    {
        StopLoops();
        SaveSettings();
        Monitor.Dispose();
        Kraken.Dispose();
        NzxtRgb.Dispose();
        MsiMystic.Dispose();
        ColorfulGpu.Dispose();
        GoodbyeDpi.Dispose();
        VoiceAi.Dispose();
    }
}
