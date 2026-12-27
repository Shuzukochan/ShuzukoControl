using System.Windows;
using System.Windows.Controls;
using ShuzukoControl.Core.Models;

namespace ShuzukoControl.App.Views;

public partial class LightingView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;

    public LightingView()
    {
        InitializeComponent();

        // Update config live while dragging and apply cleanly on release!
        VisualColorPicker.ColorChanged += hex =>
        {
            if (_suppress) return;
            var zone = GetCurrentZone();
            zone.PrimaryColorHex = hex;
            zone.SecondaryColorHex = hex;
            if (zone.Effect == RgbEffectMode.Off)
                zone.Effect = RgbEffectMode.Static;
        };

        VisualColorPicker.ColorCommitted += hex =>
        {
            if (_suppress) return;
            var zone = GetCurrentZone();
            zone.PrimaryColorHex = hex;
            zone.SecondaryColorHex = hex;
            if (zone.Effect == RgbEffectMode.Off)
            {
                zone.Effect = RgbEffectMode.Static;
                LoadFromSettings();
            }
            ApplyCurrentRgb();
        };

        LoadFromSettings();
    }

    private RgbZoneConfig GetCurrentZone()
    {
        var rgb = App.Engine.Settings.Rgb;
        if (rgb.SyncAllZones) return rgb.MasterZone;
        if (ZoneMsiBtn.IsChecked == true) return rgb.MsiCaseFansZone;
        if (ZoneGpuBtn.IsChecked == true) return rgb.ColorfulGpuZone;
        return rgb.NzxtFansZone;
    }

    private void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            var rgb = App.Engine.Settings.Rgb;
            SyncAllCheckBox.IsChecked = rgb.SyncAllZones;
            ZoneSelectorBar.Visibility = rgb.SyncAllZones ? Visibility.Collapsed : Visibility.Visible;

            var zone = GetCurrentZone();
            ActiveZoneHeading.Text = rgb.SyncAllZones
                ? "Master Sync — All 9 Fans + RTX 5060 Ti"
                : $"Zone: {zone.Name}";

            for (int i = 0; i < EffectCombo.Items.Count; i++)
            {
                if (EffectCombo.Items[i] is ComboBoxItem item && item.Tag?.ToString() == zone.Effect.ToString())
                {
                    EffectCombo.SelectedIndex = i;
                    break;
                }
            }

            VisualColorPicker.SetHex(zone.PrimaryColorHex);
            BrightnessSlider.Value = zone.Brightness;
            BrightnessValueText.Text = $"{zone.Brightness}%";
        }
        finally
        {
            _suppress = false;
        }
    }

    private void SyncAll_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.Rgb.SyncAllZones = SyncAllCheckBox.IsChecked == true;
        LoadFromSettings();
    }

    private void ZoneTab_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        LoadFromSettings();
    }

    private void RgbSetting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        var zone = GetCurrentZone();
        if (EffectCombo.SelectedItem is ComboBoxItem item && Enum.TryParse<RgbEffectMode>(item.Tag?.ToString(), out var mode))
        {
            zone.Effect = mode;
            ApplyCurrentRgb();
        }
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        var zone = GetCurrentZone();
        zone.Brightness = (int)Math.Round(BrightnessSlider.Value);
        BrightnessValueText.Text = $"{zone.Brightness}%";
    }

    private void BrightnessSlider_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_suppress) return;
        ApplyCurrentRgb();
    }

    private void QuickSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string hex) return;
        var zone = GetCurrentZone();
        zone.PrimaryColorHex = hex;
        zone.SecondaryColorHex = hex;
        zone.Effect = RgbEffectMode.Static;
        LoadFromSettings();
        ApplyCurrentRgb();
    }

    private void AllOff_Click(object sender, RoutedEventArgs e)
    {
        var zone = GetCurrentZone();
        zone.Effect = RgbEffectMode.Off;
        LoadFromSettings();
        ApplyCurrentRgb();
    }

    private void ApplyRgb_Click(object sender, RoutedEventArgs e) => ApplyCurrentRgb();

    private void ApplyCurrentRgb()
    {
        App.Engine.SaveSettings();
        App.Engine.ApplyRgbProfile();
        string kbStr = App.Engine.Settings.XinmengKeyboard.SyncWithCaseRgb
            ? $" | M75 Pro:{(App.Engine.XinmengKeyboard.IsConnected ? "OK" : "OFF")}"
            : "";
        StatusText.Text = $"✓ Applied {GetCurrentZone().PrimaryColorHex} ({GetCurrentZone().Effect}) at {DateTime.Now:HH:mm:ss} — NZXT:{(App.Engine.NzxtRgb.IsConnected ? "OK" : "OFF")} | MSI:{(App.Engine.MsiMystic.IsConnected ? "OK" : "OFF")} | RTX 5060 Ti:{(App.Engine.ColorfulGpu.IsConnected ? "OK" : "OFF")}{kbStr}";
    }
}
