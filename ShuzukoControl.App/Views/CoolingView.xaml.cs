using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.App.Views;

public sealed class FanChannelRowVm : INotifyPropertyChanged
{
    public FanChannelConfig Config { get; }
    private string _rpmText = "-- RPM";
    private string _dutyText = "--%";
    private string _modeLabel = "Auto";
    private int _liveRpm;

    public string FriendlyName { get; }
    public string GroupTag { get; }

    public int LiveRpm
    {
        get => _liveRpm;
        set { _liveRpm = value; RpmText = $"{value} RPM"; }
    }

    public string RpmText { get => _rpmText; set { _rpmText = value; OnChanged(nameof(RpmText)); } }
    public string DutyText { get => _dutyText; set { _dutyText = value; OnChanged(nameof(DutyText)); } }
    public string ModeLabel { get => _modeLabel; set { _modeLabel = value; OnChanged(nameof(ModeLabel)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public FanChannelRowVm(FanChannelConfig cfg)
    {
        Config = cfg;
        FriendlyName = MakeFriendlyName(cfg);
        GroupTag = cfg.ChannelId.StartsWith("mb_fan_") ? "MSI_CASE"
                 : cfg.ChannelId.StartsWith("gpu_fan_") ? "GPU"
                 : "NZXT";
        RefreshModeLabel();
    }

    public void RefreshModeLabel()
    {
        ModeLabel = Config.Mode switch
        {
            FanControlMode.Auto => "Tự động (BIOS)",
            FanControlMode.Fixed => $"Cố định {Config.FixedDuty}%",
            _ => $"Đồ thị ({SourceShort(Config.Source)})"
        };
    }

    private static string SourceShort(TempSource s) => s switch
    {
        TempSource.Cpu => "CPU",
        TempSource.Gpu => "GPU",
        TempSource.Liquid => "Nước AIO",
        _ => "CPU/GPU"
    };

    private static string MakeFriendlyName(FanChannelConfig cfg)
    {
        if (cfg.ChannelId == "nzxt_pump") return "Bơm NZXT Kraken Elite";
        if (cfg.ChannelId == "nzxt_fan") return "3x Fan Tản Nhiệt NZXT";
        if (cfg.ChannelId.StartsWith("gpu_fan_"))
        {
            string idx = cfg.ChannelId.Replace("gpu_fan_", "");
            return $"Quạt Card RTX 5060 Ti #{idx}";
        }
        if (cfg.ChannelId.StartsWith("mb_fan_"))
        {
            return cfg.DisplayName
                .Replace("MSI ", "Quạt Case MSI — ")
                .Replace(" (Fan Control", " (Cổng");
        }
        return cfg.DisplayName;
    }
}

public partial class CoolingView : System.Windows.Controls.UserControl
{
    private readonly ObservableCollection<FanChannelRowVm> _rows = new();
    private FanChannelRowVm? _selected;
    private bool _suppress = true;

    public CoolingView()
    {
        InitializeComponent();
        ChannelListBox.ItemsSource = _rows;
        _suppress = false;
        CurveEditor.CurveChanged += () =>
        {
            App.Engine.SaveSettings();
            _selected?.RefreshModeLabel();
        };
        RefreshChannelList();
    }

    public void RefreshChannelList()
    {
        App.Engine.EnsureDefaultFanChannels();
        var prevId = _selected?.Config.ChannelId;
        var telemetry = App.Engine.LatestTelemetry;
        bool showEmpty = ShowEmptyHeadersCheck?.IsChecked == true;

        _rows.Clear();
        foreach (var cfg in App.Engine.Settings.FanChannels)
        {
            var live = telemetry.Fans.FirstOrDefault(f => f.Id == cfg.ChannelId);
            // Hide unplugged 0-RPM motherboard headers by default so the list stays super clean!
            bool isMbHeader = cfg.ChannelId.StartsWith("mb_fan_");
            if (isMbHeader && !showEmpty && live != null && live.Rpm == 0 && cfg.Mode == FanControlMode.Auto)
                continue;

            var vm = new FanChannelRowVm(cfg);
            if (live != null)
            {
                vm.LiveRpm = live.Rpm;
                vm.DutyText = $"{live.DutyPercent:0}%";
            }
            _rows.Add(vm);
        }

        if (_rows.Count > 0)
        {
            var match = _rows.FirstOrDefault(r => r.Config.ChannelId == prevId) ?? _rows[0];
            ChannelListBox.SelectedItem = match;
        }
    }

    public void UpdateTelemetry(HardwareTelemetry t)
    {
        foreach (var row in _rows)
        {
            var live = t.Fans.FirstOrDefault(f => f.Id == row.Config.ChannelId);
            if (live != null)
            {
                row.LiveRpm = live.Rpm;
                row.DutyText = $"{live.DutyPercent:0}%";
            }
        }

        if (_selected == null) return;
        var cfg = _selected.Config;
        float temp = GetSourceTemp(cfg.Source, t);
        var selLive = t.Fans.FirstOrDefault(f => f.Id == cfg.ChannelId);

        string srcName = cfg.Source switch
        {
            TempSource.Cpu => $"CPU ({t.CpuTempC:0}°C)",
            TempSource.Gpu => $"GPU ({t.GpuTempC:0}°C)",
            TempSource.Liquid => $"Nước AIO ({t.LiquidTempC:0.0}°C)",
            _ => $"Max CPU/GPU ({Math.Max(t.CpuTempC, t.GpuTempC):0}°C)"
        };

        SelectedChannelSummary.Text = selLive != null
            ? $"Hiện tại: {selLive.Rpm} RPM ({selLive.DutyPercent:0}%)  •  Cảm biến: {srcName}"
            : $"Cảm biến: {srcName}";

        CurveEditor.UpdateCurrentTemp(temp);
    }

    private static float GetSourceTemp(TempSource src, HardwareTelemetry t) => src switch
    {
        TempSource.Cpu => t.CpuTempC,
        TempSource.Gpu => t.GpuTempC,
        TempSource.Liquid => t.LiquidTempC > 0 ? t.LiquidTempC : t.CpuTempC,
        _ => Math.Max(t.CpuTempC, t.GpuTempC)
    };

    private void ChannelListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = ChannelListBox.SelectedItem as FanChannelRowVm;
        if (_selected == null) return;

        var cfg = _selected.Config;
        _suppress = true;
        try
        {
            SelectedChannelTitle.Text = _selected.FriendlyName;
            ModeAutoBtn.IsChecked = cfg.Mode == FanControlMode.Auto;
            ModeFixedBtn.IsChecked = cfg.Mode == FanControlMode.Fixed;
            ModeCurveBtn.IsChecked = cfg.Mode == FanControlMode.Curve;

            SourceCombo.SelectedIndex = cfg.Source switch
            {
                TempSource.Cpu => 0,
                TempSource.Gpu => 1,
                TempSource.Liquid => 2,
                _ => 3
            };

            int minDuty = cfg.ChannelId == "nzxt_pump" ? 20 : 0;
            FixedDutySlider.Minimum = minDuty;
            FixedDutySlider.Value = Math.Clamp(cfg.FixedDuty, minDuty, 100);
            FixedDutyText.Text = $"{(int)FixedDutySlider.Value}%";

            SyncGroupBtn.Visibility = _selected.GroupTag is "MSI_CASE" or "GPU"
                ? Visibility.Visible : Visibility.Collapsed;
            SyncGroupBtn.Content = _selected.GroupTag == "GPU"
                ? "Áp dụng cho cả 3 quạt GPU"
                : "Áp dụng cho tất cả quạt Case MSI";

            CurveEditor.SetCurve(cfg.CurvePoints, minDuty, GetSourceTemp(cfg.Source, App.Engine.LatestTelemetry));
            UpdatePanelVisibility();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void UpdatePanelVisibility()
    {
        if (_selected == null) return;
        var mode = _selected.Config.Mode;
        AutoInfoPanel.Visibility = mode == FanControlMode.Auto ? Visibility.Visible : Visibility.Collapsed;
        FixedPanel.Visibility = mode == FanControlMode.Fixed ? Visibility.Visible : Visibility.Collapsed;
        CurvePanel.Visibility = mode == FanControlMode.Curve ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || _selected == null) return;
        if (ModeAutoBtn.IsChecked == true) _selected.Config.Mode = FanControlMode.Auto;
        else if (ModeFixedBtn.IsChecked == true) _selected.Config.Mode = FanControlMode.Fixed;
        else if (ModeCurveBtn.IsChecked == true) _selected.Config.Mode = FanControlMode.Curve;

        _selected.RefreshModeLabel();
        UpdatePanelVisibility();
        App.Engine.SaveSettings();
    }

    private void SourceCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _selected == null) return;
        if (SourceCombo.SelectedItem is ComboBoxItem si && Enum.TryParse<TempSource>(si.Tag?.ToString(), out var src))
        {
            _selected.Config.Source = src;
            _selected.RefreshModeLabel();
            App.Engine.SaveSettings();
        }
    }

    private void FixedDutySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress || _selected == null) return;
        _selected.Config.FixedDuty = (int)Math.Round(e.NewValue);
        FixedDutyText.Text = $"{_selected.Config.FixedDuty}%";
        _selected.RefreshModeLabel();
    }

    private void FixedSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppress || _selected == null) return;
        App.Engine.SaveSettings();
        ActionFeedbackText.Text = $"✓ Đã đặt {_selected.FriendlyName} chạy cố định {_selected.Config.FixedDuty}%";
    }

    private void QuickFixed_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || sender is not System.Windows.Controls.Button btn) return;
        if (int.TryParse(btn.Tag?.ToString(), out int pct))
        {
            int min = _selected.Config.ChannelId == "nzxt_pump" ? 20 : 0;
            pct = Math.Clamp(pct, min, 100);
            _selected.Config.FixedDuty = pct;
            FixedDutySlider.Value = pct;
            FixedDutyText.Text = $"{pct}%";
            _selected.RefreshModeLabel();
            App.Engine.SaveSettings();
            ActionFeedbackText.Text = $"✓ Đã đặt {_selected.FriendlyName} = {pct}%";
        }
    }

    private void SyncGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        string prefix = _selected.GroupTag == "GPU" ? "gpu_fan_" : "mb_fan_";
        var src = _selected.Config;
        int count = 0;
        foreach (var ch in App.Engine.Settings.FanChannels.Where(c => c.ChannelId.StartsWith(prefix)))
        {
            ch.Mode = src.Mode;
            ch.Source = src.Source;
            ch.FixedDuty = src.FixedDuty;
            ch.CurvePoints = src.CurvePoints.Select(p => new CurvePoint(p.TempC, p.DutyPercent)).ToList();
            count++;
        }
        foreach (var r in _rows) r.RefreshModeLabel();
        App.Engine.SaveSettings();
        ActionFeedbackText.Text = $"✓ Đã đồng bộ cùng cấu hình cho {count} quạt trong nhóm!";
    }

    private void WholeSilent_Click(object sender, MouseButtonEventArgs e) => ApplyWholePreset("Silent", "Yên tĩnh (Silent)");
    private void WholeBalanced_Click(object sender, MouseButtonEventArgs e) => ApplyWholePreset("Balanced", "Cân bằng (Balanced)");
    private void WholeGaming_Click(object sender, MouseButtonEventArgs e) => ApplyWholePreset("Performance", "Chơi Game (Max Cool)");

    private void WholeAuto_Click(object sender, MouseButtonEventArgs e)
    {
        foreach (var ch in App.Engine.Settings.FanChannels)
        {
            if (ch.ChannelId.StartsWith("mb_fan_") || ch.ChannelId.StartsWith("gpu_fan_"))
                ch.Mode = FanControlMode.Auto;
        }
        App.Engine.SaveSettings();
        RefreshChannelList();
        ActionFeedbackText.Text = "✓ Đã trả quạt Main MSI & GPU về tự động theo BIOS/Firmware.";
    }

    private void ApplyWholePreset(string preset, string label)
    {
        App.Engine.ApplyPreset(preset);
        RefreshChannelList();
        ActionFeedbackText.Text = $"✓ Đã áp dụng chế độ {label} cho toàn bộ hệ thống!";
    }

    private void QuietCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        int min = _selected.Config.ChannelId == "nzxt_pump" ? 50 : 25;
        _selected.Config.CurvePoints = new() { new(30, min), new(50, min + 10), new(70, 55), new(85, 85) };
        CurveEditor.SetCurve(_selected.Config.CurvePoints, _selected.Config.ChannelId == "nzxt_pump" ? 20 : 0, GetSourceTemp(_selected.Config.Source, App.Engine.LatestTelemetry));
        App.Engine.SaveSettings();
    }

    private void BalancedCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        int min = _selected.Config.ChannelId == "nzxt_pump" ? 65 : 35;
        _selected.Config.CurvePoints = new() { new(30, min), new(50, 55), new(68, 75), new(82, 100) };
        CurveEditor.SetCurve(_selected.Config.CurvePoints, _selected.Config.ChannelId == "nzxt_pump" ? 20 : 0, GetSourceTemp(_selected.Config.Source, App.Engine.LatestTelemetry));
        App.Engine.SaveSettings();
    }

    private void AggressiveCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        int min = _selected.Config.ChannelId == "nzxt_pump" ? 80 : 50;
        _selected.Config.CurvePoints = new() { new(30, min), new(50, 70), new(65, 90), new(75, 100) };
        CurveEditor.SetCurve(_selected.Config.CurvePoints, _selected.Config.ChannelId == "nzxt_pump" ? 20 : 0, GetSourceTemp(_selected.Config.Source, App.Engine.LatestTelemetry));
        App.Engine.SaveSettings();
    }

    private void FilterHeaders_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppress) RefreshChannelList();
    }

    private void SaveProfiles_Click(object sender, RoutedEventArgs e)
    {
        App.Engine.SaveSettings();
        ActionFeedbackText.Text = $"✓ Đã lưu toàn bộ cấu hình quạt lúc {DateTime.Now:HH:mm:ss}.";
    }
}
