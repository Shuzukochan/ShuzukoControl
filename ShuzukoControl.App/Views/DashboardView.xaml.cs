using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShuzukoControl.Core.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;

namespace ShuzukoControl.App.Views;

public partial class DashboardView : System.Windows.Controls.UserControl
{
    private sealed class PeripheralCardVm
    {
        public string Name { get; set; } = string.Empty;
        public string StatusSubtitle { get; set; } = string.Empty;
        public string PercentLabel { get; set; } = "--";
        public double ProgressValue { get; set; }
        public WpfBrush AccentBrush { get; set; } = System.Windows.Media.Brushes.Gray;
        public Geometry IconGeometry { get; set; } = Geometry.Empty;
        public Visibility LowWarningVisibility { get; set; } = Visibility.Collapsed;
        public string LowWarningText { get; set; } = string.Empty;
    }

    private static readonly Geometry MouseIcon = Geometry.Parse(
        "M 8,1 C 4.7,1 2,3.7 2,7 L 2,13 C 2,16.3 4.7,19 8,19 C 11.3,19 14,16.3 14,13 L 14,7 C 14,3.7 11.3,1 8,1 Z M 7.2,4 L 8.8,4 L 8.8,8 L 7.2,8 Z");

    private static readonly Geometry KeyboardIcon = Geometry.Parse(
        "M 1,4 C 1,2.9 1.9,2 3,2 L 17,2 C 18.1,2 19,2.9 19,4 L 19,12 C 19,13.1 18.1,14 17,14 L 3,14 C 1.9,14 1,13.1 1,12 Z M 3,5 L 5,5 L 5,7 L 3,7 Z M 6.5,5 L 8.5,5 L 8.5,7 L 6.5,7 Z M 10,5 L 12,5 L 12,7 L 10,7 Z M 13.5,5 L 17,5 L 17,7 L 13.5,7 Z M 5,9.5 L 15,9.5 L 15,11.5 L 5,11.5 Z");

    private static readonly Geometry HeadsetIcon = Geometry.Parse(
        "M 10,2 C 5.6,2 2,5.6 2,10 L 2,15 C 2,16.7 3.3,18 5,18 L 6.5,18 L 6.5,11.5 L 4,11.5 L 4,10 C 4,6.7 6.7,4 10,4 C 13.3,4 16,6.7 16,10 L 16,11.5 L 13.5,11.5 L 13.5,18 L 15,18 C 16.7,18 18,16.7 18,15 L 18,10 C 18,5.6 14.4,2 10,2 Z");

    private static readonly WpfBrush BrushOk = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129));
    private static readonly WpfBrush BrushWarn = new SolidColorBrush(WpfColor.FromRgb(245, 158, 11));
    private static readonly WpfBrush BrushCritical = new SolidColorBrush(WpfColor.FromRgb(239, 68, 68));
    private static readonly WpfBrush BrushCharging = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248));
    private static readonly WpfBrush BrushOffline = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));

    public DashboardView()
    {
        InitializeComponent();
        UpdateTelemetry(App.Engine.LatestTelemetry);
    }

    public void UpdateTelemetry(HardwareTelemetry t)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;

        CpuGauge.UpdateGauge("CPU", t.CpuTempC, 95,
            t.CpuTempC > 0 ? $"{t.CpuTempC:0}°C" : $"{t.CpuLoadPercent:0}%",
            $"{t.CpuLoadPercent:0}% • {t.CpuPowerWatts:0}W");
        CpuTitleText.Text = t.CpuName;

        GpuGauge.UpdateGauge("GPU", t.GpuTempC, 90,
            $"{t.GpuTempC:0}°C",
            $"{t.GpuLoadPercent:0}% • {t.GpuPowerWatts:0}W");
        GpuTitleText.Text = t.GpuName;

        LiquidGauge.UpdateGauge("LIQUID", t.LiquidTempC, 60,
            t.KrakenConnected ? $"{t.LiquidTempC:0.0}°C" : "--",
            t.KrakenConnected
                ? (vi ? $"Bơm {t.KrakenPumpRpm} RPM" : $"Pump {t.KrakenPumpRpm} RPM")
                : (vi ? "Chưa kết nối" : "Disconnected"));

        RamGauge.UpdateGauge("RAM", t.RamLoadPercent, 100,
            $"{t.RamLoadPercent:0}%",
            $"{t.RamUsedGb:0.0} / {t.RamTotalGb:0.0} GB");

        SetBadge(KrakenStatusBadge, t.KrakenConnected,
            vi ? $"Đã kết nối (FW {t.KrakenFirmware})" : $"Connected (FW {t.KrakenFirmware})",
            vi ? "Chưa kết nối" : "Not Connected");
        SetBadge(NzxtRgbStatusBadge, t.NzxtRgbConnected,
            vi ? "Đã kết nối (3× 8-LED)" : "Connected (3x 8-LED)",
            vi ? "Chưa kết nối" : "Not Connected");
        SetBadge(MsiStatusBadge, t.MsiMysticConnected,
            vi ? $"Đã kết nối ({App.Engine.MsiMystic.ProtocolName})" : $"Connected ({App.Engine.MsiMystic.ProtocolName})",
            vi ? "Chưa kết nối" : "Not Connected");
        SetBadge(ColorfulStatusBadge, t.ColorfulRgbConnected,
            vi ? $"Đã kết nối ({App.Engine.ColorfulGpu.ActiveBackend})" : $"Connected ({App.Engine.ColorfulGpu.ActiveBackend})",
            vi ? "Chờ / Dừng iGameSvc" : "Standby / Stop iGameSvc");

        UpdatePeripheralsCards(t.Peripherals, vi);

        QuickAudioSwitchBtn.Content = t.UsingHeadsetAudio
            ? (vi ? "🎧 Đang dùng: Tai nghe Razer" : "🎧 Active: Razer Headset")
            : (vi ? "🔊 Đang dùng: Loa ngoài" : "🔊 Active: Speakers");

        // Filter out unplugged 0-RPM motherboard headers so Dashboard only shows real active fans & GPU
        FansItemsControl.ItemsSource = t.Fans
            .Where(f => !f.Id.StartsWith("mb_fan_") || f.Rpm > 0)
            .ToList();
    }

    private void UpdatePeripheralsCards(List<PeripheralBatteryInfo> peripherals, bool vi)
    {
        int threshold = Math.Clamp(App.Engine.Settings.LowBatteryThreshold, 5, 50);
        var cards = new List<PeripheralCardVm>();

        foreach (var p in peripherals)
        {
            bool hasBat = p.BatteryPercent >= 0;
            bool isLow = hasBat && !p.IsCharging && p.BatteryPercent <= threshold;
            bool isCrit = isLow && p.BatteryPercent <= 10;

            WpfBrush accent;
            if (!hasBat) accent = BrushOffline;
            else if (p.IsCharging) accent = BrushCharging;
            else if (p.BatteryPercent <= threshold) accent = BrushCritical;
            else if (p.BatteryPercent <= 40) accent = BrushWarn;
            else accent = BrushOk;

            string modeText = LocalizeConnectionMode(p, vi);
            string detailSuffix = !string.IsNullOrWhiteSpace(p.DetailText)
                ? $" • {p.DetailText}"
                : (p.VoltageMv > 0 ? $" • {p.VoltageMv / 1000.0:0.00}V" : "");
            string stateTag = p.ConnectionMode == "Docked / Charging"
                ? ""
                : (p.IsFull
                    ? (vi ? "Pin đầy" : "Fully Charged")
                    : (p.IsCharging ? (vi ? "⚡ Đang sạc" : "⚡ Charging") : ""));

            string subtitle = string.IsNullOrEmpty(stateTag)
                ? $"{modeText}{detailSuffix}"
                : $"{stateTag} • {modeText}{detailSuffix}";

            string warnText = isCrit
                ? (vi ? "🔴 Pin quá yếu — Cắm sạc ngay!" : "🔴 Critical Battery — Charge Now!")
                : (vi ? $"⚠️ Sắp hết pin (≤{threshold}%) — Cần cắm sạc!" : $"⚠️ Low Battery (≤{threshold}%) — Charge Needed!");

            cards.Add(new PeripheralCardVm
            {
                Name = p.Name,
                StatusSubtitle = subtitle,
                PercentLabel = hasBat ? $"{p.BatteryPercent}%" : "--",
                ProgressValue = hasBat ? p.BatteryPercent : 0,
                AccentBrush = accent,
                IconGeometry = p.DeviceKind switch
                {
                    "Keyboard" => KeyboardIcon,
                    "Headset" => HeadsetIcon,
                    _ => MouseIcon
                },
                LowWarningVisibility = isLow ? Visibility.Visible : Visibility.Collapsed,
                LowWarningText = warnText
            });
        }

        PeripheralsItemsControl.ItemsSource = cards;
    }

    private static string LocalizeConnectionMode(PeripheralBatteryInfo p, bool vi)
    {
        if (!p.IsConnected && p.BatteryPercent < 0)
            return vi ? "Chưa kết nối / Đang ngủ" : "Offline / Sleeping";

        return p.ConnectionMode switch
        {
            "USB Wired" => vi ? "Cắm dây USB" : "USB Wired",
            "2.4GHz Lightspeed" => vi ? "Không dây Lightspeed 2.4GHz" : "Lightspeed 2.4GHz Wireless",
            "2.4GHz Wireless" => vi ? "Không dây 2.4GHz Dongle" : "2.4GHz Wireless Dongle",
            "2.4GHz HyperSpeed" => vi ? "2.4GHz HyperSpeed" : "2.4GHz HyperSpeed",
            "Docked / Charging" => vi ? "⚡ Đang sạc trong dock (mở nắp để cập nhật %)" : "⚡ Charging in Dock (open lid to refresh %)",
            "2.4GHz (In Case / Sleep)" => vi ? "Đang trong hộp sạc" : "In Charging Case",
            "2.4GHz (Sleep)" => vi ? "Đang ngủ (lưu mức pin gần nhất)" : "Sleeping (last known level)",
            "2.4GHz (Wake key to read)" => vi ? "Bấm 1 phím bất kỳ để đọc pin" : "Press any key to wake & read",
            "Offline" => vi ? "Chưa kết nối" : "Offline",
            _ => p.ConnectionMode
        };
    }

    private async void RefreshBattery_Click(object sender, RoutedEventArgs e)
    {
        RefreshBatteryBtn.IsEnabled = false;
        try
        {
            await Task.Run(() => App.Engine.ForceRefreshPeripherals());
        }
        finally
        {
            RefreshBatteryBtn.IsEnabled = true;
        }
    }

    private void QuickAudioSwitch_Click(object sender, RoutedEventArgs e)
    {
        App.Engine.ToggleAudioOutput();
        UpdateTelemetry(App.Engine.LatestTelemetry);
    }

    private void SetBadge(TextBlock tb, bool ok, string okText, string failText)
    {
        tb.Text = ok ? $"● {okText}" : $"○ {failText}";
        tb.Foreground = (WpfBrush)(TryFindResource(ok ? "StatusOkBrush" : "StatusWarnBrush") ?? System.Windows.Media.Brushes.Gray);
    }

    private void PresetSilent_Click(object sender, RoutedEventArgs e) => App.Engine.ApplyPreset("Silent");
    private void PresetBalanced_Click(object sender, RoutedEventArgs e) => App.Engine.ApplyPreset("Balanced");
    private void PresetPerf_Click(object sender, RoutedEventArgs e) => App.Engine.ApplyPreset("Performance");
    private void PresetStealth_Click(object sender, RoutedEventArgs e) => App.Engine.ApplyPreset("Stealth");
}
