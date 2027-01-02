using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace ShuzukoControl.App.Views;

public partial class VoiceAiView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;
    private bool _devicesLoadedOnce;
    private List<VoiceModelEntry> _models = new();

    public VoiceAiView()
    {
        InitializeComponent();
        App.Engine.VoiceAi.StateChanged += () => Dispatcher.BeginInvoke(RefreshState);
        App.Engine.VoiceAi.DevicesUpdated += () => Dispatcher.BeginInvoke(PopulateDevicesCombos);
        App.Engine.VoiceAi.LiveStatsUpdated += stats => Dispatcher.BeginInvoke(() => UpdateLiveMeters(stats));
        App.Engine.VoiceAi.LogAppended += _ => Dispatcher.BeginInvoke(RefreshLogOnly);
        LoadFromSettings();
    }

    public void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            App.Engine.Settings.VoiceAi ??= new VoiceAiConfig();
            var cfg = App.Engine.Settings.VoiceAi;
            PitchSlider.Value = Math.Clamp(cfg.PitchSemitones, -12, 18);
            IndexRateSlider.Value = Math.Clamp(Math.Round(cfg.IndexRate * 100.0), 0, 100);
            NoiseGateSlider.Value = Math.Clamp(cfg.NoiseGateDb, -65, -15);
            GainSlider.Value = Math.Clamp(Math.Round(cfg.OutputGain * 100.0), 50, 200);
            ChkEnableMonitor.IsChecked = cfg.EnableMonitor;

            for (int i = 0; i < ChunkCombo.Items.Count; i++)
            {
                if (ChunkCombo.Items[i] is ComboBoxItem ci && ci.Tag?.ToString() == cfg.ChunkMs.ToString())
                {
                    ChunkCombo.SelectedIndex = i;
                    break;
                }
            }
            if (ChunkCombo.SelectedIndex < 0) ChunkCombo.SelectedIndex = 1;

            UpdateSliderLabels();
            RefreshModelsList();
            RefreshState();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void SetStatus(string text, bool isWarning = false)
    {
        ActionStatusText.Text = text;
        ActionStatusText.Foreground = isWarning
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11))
            : (System.Windows.Media.Brush)FindResource("StatusOkBrush");
    }

    public async void OnViewActivated()
    {
        RefreshModelsList();
        RefreshState();
        if (!_devicesLoadedOnce && App.Engine.VoiceAi.IsEngineReady())
        {
            _devicesLoadedOnce = true;
            bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
            SetStatus(vi
                ? "Đang khởi động GPU Server (PyTorch CUDA 12.8) và quét thiết bị âm thanh..."
                : "Starting GPU Server (PyTorch CUDA 12.8) and scanning audio devices...");
            bool ok = await App.Engine.VoiceAi.RefreshDevicesAsync();
            if (ok)
            {
                PopulateDevicesCombos();
                SetStatus(vi ? "✓ GPU Server sẵn sàng! Chọn giọng & Micro rồi bấm Bật Giọng AI." : "✓ GPU Server ready! Pick your voice & mic, then click Start Voice AI.");
            }
            else
            {
                _devicesLoadedOnce = false;
                SetStatus($"⚠ {App.Engine.VoiceAi.LastError}", isWarning: true);
            }
            RefreshState();
        }
    }

    private void UpdateSliderLabels()
    {
        if (PitchSlider == null || IndexRateSlider == null || NoiseGateSlider == null || GainSlider == null ||
            PitchValText == null || IndexRateValText == null || NoiseGateValText == null || GainValText == null)
            return;

        int pitch = (int)PitchSlider.Value;
        PitchValText.Text = pitch > 0 ? $"+{pitch} st" : $"{pitch} st";
        IndexRateValText.Text = $"{(int)IndexRateSlider.Value}%";
        NoiseGateValText.Text = $"{(int)NoiseGateSlider.Value} dB";
        GainValText.Text = $"{(int)GainSlider.Value}%";
    }

    private void RefreshModelsList()
    {
        _suppress = true;
        try
        {
            _models = App.Engine.VoiceAi.ScanLocalModels();
            ModelCombo.ItemsSource = null;
            ModelCombo.ItemsSource = _models;

            var cfg = App.Engine.Settings.VoiceAi;
            int selIdx = _models.FindIndex(m => string.Equals(m.PthPath, cfg.SelectedModelPath, StringComparison.OrdinalIgnoreCase));
            if (selIdx < 0 && _models.Count > 0)
            {
                selIdx = 0;
                cfg.SelectedModelPath = _models[0].PthPath;
                cfg.SelectedIndexPath = _models[0].IndexPath;
                App.Engine.SaveSettings();
            }
            ModelCombo.SelectedIndex = selIdx;
        }
        finally
        {
            _suppress = false;
        }
    }

    private void PopulateDevicesCombos()
    {
        _suppress = true;
        try
        {
            var mgr = App.Engine.VoiceAi;
            var cfg = App.Engine.Settings.VoiceAi;

            InputDeviceCombo.ItemsSource = null;
            InputDeviceCombo.ItemsSource = mgr.InputDevices;

            OutputDeviceCombo.ItemsSource = null;
            OutputDeviceCombo.ItemsSource = mgr.OutputDevices;

            MonitorDeviceCombo.ItemsSource = null;
            MonitorDeviceCombo.ItemsSource = mgr.OutputDevices;

            // Input: match saved name, or prefer Razer / XOX mic
            int inIdx = mgr.InputDevices.FindIndex(d => string.Equals(d.Name, cfg.InputDeviceName, StringComparison.OrdinalIgnoreCase));
            if (inIdx < 0)
                inIdx = mgr.InputDevices.FindIndex(d => d.Name.Contains("Razer", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Microphone", StringComparison.OrdinalIgnoreCase));
            if (inIdx < 0 && mgr.InputDevices.Count > 0) inIdx = 0;
            InputDeviceCombo.SelectedIndex = inIdx;

            // Output: match saved name, or auto-pick exact "CABLE Input (VB-Audio Virtual Cable)" (avoid "CABLE In 16ch")
            int outIdx = mgr.OutputDevices.FindIndex(d => string.Equals(d.Name, cfg.OutputDeviceName, StringComparison.OrdinalIgnoreCase));
            if (outIdx < 0)
                outIdx = mgr.OutputDevices.FindIndex(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            if (outIdx < 0)
                outIdx = mgr.OutputDevices.FindIndex(d => d.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase));
            if (outIdx < 0 && mgr.OutputDevices.Count > 0) outIdx = 0;
            OutputDeviceCombo.SelectedIndex = outIdx;

            // Monitor: match saved name, or auto-pick Razer / Realtek speakers
            int monIdx = mgr.OutputDevices.FindIndex(d => string.Equals(d.Name, cfg.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (monIdx < 0)
                monIdx = mgr.OutputDevices.FindIndex(d => d.Name.Contains("Razer", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Speakers", StringComparison.OrdinalIgnoreCase));
            if (monIdx < 0 && mgr.OutputDevices.Count > 0) monIdx = 0;
            MonitorDeviceCombo.SelectedIndex = monIdx;
        }
        finally
        {
            _suppress = false;
        }
    }

    public void RefreshState()
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        var mgr = App.Engine.VoiceAi;
        var cfg = App.Engine.Settings.VoiceAi;

        bool engineReady = mgr.IsEngineReady() && mgr.IsContentVecInstalled();
        bool vbCableOk = mgr.IsVbCableInstalled(App.Engine.AudioSwitcher);

        EngineBadgeText.Text = engineReady
            ? (vi ? "✓ AI Engine CUDA 12.8 sẵn sàng" : "✓ AI Engine CUDA 12.8 Ready")
            : (vi ? "⚠ Chưa cài AI Engine" : "⚠ AI Engine Not Installed");
        EngineBadgeText.Foreground = engineReady
            ? (System.Windows.Media.Brush)FindResource("StatusOkBrush")
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));

        VbCableBadgeText.Text = vbCableOk
            ? (vi ? "✓ Mic ảo VB-Cable sẵn sàng" : "✓ VB-Cable Ready")
            : (vi ? "⚠ Chưa cài VB-Cable" : "⚠ VB-Cable Missing");
        VbCableBadgeText.Foreground = vbCableOk
            ? (System.Windows.Media.Brush)FindResource("StatusOkBrush")
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));

        BtnInstallEngine.IsEnabled = !mgr.IsInstalling;
        BtnStartStop.IsEnabled = engineReady && !mgr.IsInstalling;
        BtnLoadModel.IsEnabled = engineReady && !mgr.IsInstalling;

        if (mgr.Stats.IsStreaming)
        {
            if (cfg.Bypass)
            {
                StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
                StatusPillText.Text = vi ? "Đang nói giọng thật (Bypass)" : "Real Voice (Bypass)";
            }
            else
            {
                StatusDot.Fill = (System.Windows.Media.Brush)FindResource("StatusOkBrush");
                StatusPillText.Text = vi
                    ? $"Đang đổi giọng AI • {mgr.Stats.InferMs:0} ms"
                    : $"AI Voice Active • {mgr.Stats.InferMs:0} ms";
            }
            BtnStartStop.Content = vi ? "Dừng Giọng AI" : "Stop Voice AI";
        }
        else if (mgr.Stats.ModelLoaded)
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            StatusPillText.Text = vi ? "Đã nạp giọng • Sẵn sàng" : "Model Loaded • Ready";
            BtnStartStop.Content = vi ? "Bật Giọng AI" : "Start Voice AI";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            StatusPillText.Text = vi ? "Đã tắt" : "Stopped";
            BtnStartStop.Content = vi ? "Bật Giọng AI" : "Start Voice AI";
        }

        BtnBypass.Content = cfg.Bypass
            ? (vi ? "🔊 Đang dùng: Giọng thật" : "🔊 Mode: Real Voice")
            : (vi ? "🎀 Đang dùng: Giọng nữ AI" : "🎀 Mode: Female AI");

        if (!string.IsNullOrWhiteSpace(mgr.Stats.GpuName))
        {
            GpuLatencyText.Text = mgr.Stats.IsStreaming
                ? $"{mgr.Stats.GpuName} • {mgr.Stats.InferMs:0} ms"
                : mgr.Stats.GpuName;
        }

        RefreshLogOnly();
    }

    private void UpdateLiveMeters(VoiceAiLiveStats stats)
    {
        // Map -70 dB .. 0 dB -> 0 .. 100
        double inPct = Math.Clamp((stats.InputDb + 70.0) / 70.0 * 100.0, 0, 100);
        double outPct = Math.Clamp((stats.OutputDb + 70.0) / 70.0 * 100.0, 0, 100);
        InputMeterBar.Value = inPct;
        OutputMeterBar.Value = outPct;
        InputDbText.Text = $"{stats.InputDb:0} dB";
        OutputDbText.Text = $"{stats.OutputDb:0} dB";

        if (!string.IsNullOrWhiteSpace(stats.GpuName))
            GpuLatencyText.Text = $"{stats.GpuName} • AI {stats.InferMs:0} ms";

        if (stats.IsStreaming && !stats.IsBypassed)
        {
            bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
            StatusPillText.Text = vi
                ? $"Đang đổi giọng AI • {stats.InferMs:0} ms"
                : $"AI Voice Active • {stats.InferMs:0} ms";
        }
    }

    private void RefreshLogOnly()
    {
        LogTextBox.Text = App.Engine.VoiceAi.GetRecentLogs();
        LogTextBox.ScrollToEnd();
    }

    private void SaveUiToConfig()
    {
        var cfg = App.Engine.Settings.VoiceAi;
        cfg.PitchSemitones = (int)PitchSlider.Value;
        cfg.IndexRate = IndexRateSlider.Value / 100.0;
        cfg.NoiseGateDb = (int)NoiseGateSlider.Value;
        cfg.OutputGain = GainSlider.Value / 100.0;
        cfg.EnableMonitor = ChkEnableMonitor.IsChecked == true;

        if (ChunkCombo.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int chunkMs))
            cfg.ChunkMs = chunkMs;

        if (ModelCombo.SelectedItem is VoiceModelEntry m)
        {
            cfg.SelectedModelPath = m.PthPath;
            cfg.SelectedIndexPath = m.IndexPath;
        }
        if (InputDeviceCombo.SelectedItem is VoiceAudioDeviceInfo inDev)
            cfg.InputDeviceName = inDev.Name;
        if (OutputDeviceCombo.SelectedItem is VoiceAudioDeviceInfo outDev)
            cfg.OutputDeviceName = outDev.Name;
        if (MonitorDeviceCombo.SelectedItem is VoiceAudioDeviceInfo monDev)
            cfg.MonitorDeviceName = monDev.Name;

        App.Engine.SaveSettings();
    }

    private async void InstallEngine_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        InstallProgressPanel.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 2;
        InstallStatusText.Text = vi
            ? "Đang tải Python 3.11 + PyTorch CUDA 12.8 (RTX 5060 Ti) + ContentVec768 + Giọng nữ mẫu (chỉ tải 1 lần duy nhất)..."
            : "Downloading Python 3.11 + PyTorch CUDA 12.8 (RTX 5060 Ti) + ContentVec768 + starter female voice (one-time)...";
        ActionStatusText.Text = string.Empty;

        var statusProg = new Progress<string>(s => InstallStatusText.Text = s);
        var pctProg = new Progress<int>(p => InstallProgressBar.Value = p);

        var (ok, msg) = await App.Engine.VoiceAi.InstallEngineAsync(statusProg, pctProg);
        SetStatus(ok ? $"✓ {msg}" : $"⚠ {msg}", isWarning: !ok);

        RefreshModelsList();
        if (ok)
        {
            _devicesLoadedOnce = true;
            SetStatus(vi
                ? "✓ Đã cài xong! Đang khởi động PyTorch CUDA 12.8 lên RTX 5060 Ti (lần đầu mất ~20-40 giây)..."
                : "✓ Installed! Warming up PyTorch CUDA 12.8 on GPU (first load takes ~20-40s)...");
            bool devOk = await App.Engine.VoiceAi.RefreshDevicesAsync();
            if (devOk)
            {
                PopulateDevicesCombos();
                SetStatus(vi ? "✓ Sẵn sàng 100%! Bấm Bật Giọng AI để dùng ngay." : "✓ 100% Ready! Click Start Voice AI to begin.");
            }
            else
            {
                _devicesLoadedOnce = false;
                SetStatus($"⚠ {App.Engine.VoiceAi.LastError}", isWarning: true);
            }
        }
        RefreshState();
    }

    private async void InstallVbCable_Click(object sender, RoutedEventArgs e)
    {
        BtnInstallVbCable.IsEnabled = false;
        try
        {
            var prog = new Progress<string>(s => ActionStatusText.Text = s);
            var (ok, msg) = await App.Engine.VoiceAi.InstallVbCableAsync(prog);
            ActionStatusText.Text = ok ? $"✓ {msg}" : $"⚠ {msg}";
        }
        finally
        {
            BtnInstallVbCable.IsEnabled = true;
            RefreshState();
        }
    }

    private async void DownloadStarter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string id) return;
        var model = VoiceAiManager.StarterModels.FirstOrDefault(m => m.Id == id);
        if (model == null) return;

        btn.IsEnabled = false;
        InstallProgressPanel.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 0;

        try
        {
            var statusProg = new Progress<string>(s => InstallStatusText.Text = s);
            var pctProg = new Progress<int>(p => InstallProgressBar.Value = p);
            var (ok, msg, pth) = await App.Engine.VoiceAi.DownloadStarterModelAsync(model, statusProg, pctProg);
            ActionStatusText.Text = ok ? $"✓ {msg}" : $"⚠ {msg}";
            if (ok && pth != null)
            {
                App.Engine.Settings.VoiceAi.SelectedModelPath = pth;
                App.Engine.SaveSettings();
                RefreshModelsList();
            }
        }
        finally
        {
            btn.IsEnabled = true;
            RefreshState();
        }
    }

    private void ImportModel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32OpenFileDialog
        {
            Title = "Chọn giọng RVC v2 (.pth hoặc .zip)",
            Filter = "RVC Voice Models (*.pth;*.zip;*.index)|*.pth;*.zip;*.index|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        var (ok, msg, pth) = App.Engine.VoiceAi.ImportLocalModelFile(dlg.FileName);
        ActionStatusText.Text = ok ? $"✓ {msg}" : $"⚠ {msg}";
        if (ok)
        {
            if (pth != null)
            {
                App.Engine.Settings.VoiceAi.SelectedModelPath = pth;
                App.Engine.SaveSettings();
            }
            RefreshModelsList();
        }
    }

    private async void LoadModel_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToConfig();
        if (ModelCombo.SelectedItem is not VoiceModelEntry m)
        {
            ActionStatusText.Text = App.Engine.Settings.Language == AppLanguage.Vietnamese
                ? "⚠ Chưa có file giọng mẫu (.pth). Hãy bấm tải giọng mẫu bên dưới."
                : "⚠ No voice model (.pth) selected. Download a starter model below.";
            return;
        }

        BtnLoadModel.IsEnabled = false;
        ActionStatusText.Text = App.Engine.Settings.Language == AppLanguage.Vietnamese
            ? $"Đang nạp {m.Name} lên RTX 5060 Ti..."
            : $"Loading {m.Name} onto GPU...";
        try
        {
            var (ok, msg) = await App.Engine.VoiceAi.LoadModelAsync(m.PthPath, m.IndexPath);
            SetStatus(ok ? $"✓ {msg}" : $"⚠ {msg}", isWarning: !ok);
        }
        finally
        {
            BtnLoadModel.IsEnabled = true;
            RefreshState();
        }
    }

    private async void StartStop_Click(object sender, RoutedEventArgs e)
    {
        var mgr = App.Engine.VoiceAi;
        if (mgr.Stats.IsStreaming)
        {
            mgr.StopStreaming();
            RefreshState();
            return;
        }

        SaveUiToConfig();
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;

        if (!mgr.IsEngineReady() || !mgr.IsContentVecInstalled())
        {
            ActionStatusText.Text = vi
                ? "⚠ Bạn cần bấm 'Cài đặt AI Engine' trước."
                : "⚠ Please click 'Install AI Engine' first.";
            return;
        }

        if (mgr.InputDevices.Count == 0 || mgr.OutputDevices.Count == 0)
        {
            ActionStatusText.Text = vi ? "Đang quét thiết bị âm thanh..." : "Scanning audio devices...";
            await mgr.RefreshDevicesAsync();
            PopulateDevicesCombos();
        }

        if (InputDeviceCombo.SelectedItem is not VoiceAudioDeviceInfo inDev ||
            OutputDeviceCombo.SelectedItem is not VoiceAudioDeviceInfo outDev)
        {
            ActionStatusText.Text = vi
                ? "⚠ Hãy chọn Micro đầu vào và Đầu ra (CABLE Input)."
                : "⚠ Please select an Input Microphone and Output (CABLE Input).";
            return;
        }

        int? monIdx = ChkEnableMonitor.IsChecked == true && MonitorDeviceCombo.SelectedItem is VoiceAudioDeviceInfo monDev
            ? monDev.Index
            : null;

        BtnStartStop.IsEnabled = false;
        ActionStatusText.Text = vi ? "Đang khởi chạy đổi giọng AI trực tiếp trên GPU..." : "Starting live GPU voice conversion...";
        try
        {
            var (ok, msg) = await mgr.StartStreamingAsync(App.Engine.Settings.VoiceAi, inDev.Index, outDev.Index, monIdx);
            SetStatus(ok ? $"✓ {msg}" : $"⚠ {msg}", isWarning: !ok);
        }
        finally
        {
            BtnStartStop.IsEnabled = true;
            RefreshState();
        }
    }

    private void ToggleBypass_Click(object sender, RoutedEventArgs e)
    {
        App.Engine.VoiceAi.ToggleBypass(App.Engine.Settings.VoiceAi);
        App.Engine.SaveSettings();
        RefreshState();
    }

    private void PitchPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && int.TryParse(b.Tag?.ToString(), out int st))
        {
            PitchSlider.Value = st;
        }
    }

    private void LiveSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        UpdateSliderLabels();
        SaveUiToConfig();
        App.Engine.VoiceAi.UpdateLiveParams(App.Engine.Settings.VoiceAi);
    }

    private void ModelCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        SaveUiToConfig();
    }

    private void DeviceCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        SaveUiToConfig();
    }

    private void ChunkCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        SaveUiToConfig();
    }

    private void ConfigCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        SaveUiToConfig();
    }

    private void OpenModelsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(VoiceAiManager.ModelsDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{VoiceAiManager.ModelsDir}\"") { UseShellExecute = true });
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        RefreshModelsList();
        if (App.Engine.VoiceAi.IsEngineReady())
        {
            await App.Engine.VoiceAi.RefreshDevicesAsync();
            PopulateDevicesCombos();
        }
        RefreshState();
    }

    private void RefreshLog_Click(object sender, RoutedEventArgs e) => RefreshLogOnly();
}
