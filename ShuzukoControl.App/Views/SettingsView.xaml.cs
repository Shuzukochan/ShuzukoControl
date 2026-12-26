using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShuzukoControl.Core.Models;
using WpfBrush = System.Windows.Media.Brush;

namespace ShuzukoControl.App.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;
    public event Action? ThemeChanged;

    public SettingsView()
    {
        InitializeComponent();
        LoadPrefs();
        UpdateActiveSelectionHighlight();
    }

    private void LoadPrefs()
    {
        _suppress = true;
        try
        {
            MinimizeTrayCheck.IsChecked = App.Engine.Settings.MinimizeToTrayOnClose;
            AutoApplyCheck.IsChecked = App.Engine.Settings.AutoApplyOnStartup;
            BatteryAlertCheck.IsChecked = App.Engine.Settings.EnableBatteryAlerts;

            int th = App.Engine.Settings.LowBatteryThreshold;
            int idx = th switch { <= 10 => 0, <= 15 => 1, <= 20 => 2, <= 25 => 3, _ => 4 };
            BatteryThresholdCombo.SelectedIndex = idx;
        }
        finally { _suppress = false; }
    }

    public void RefreshStatus()
    {
        UpdateActiveSelectionHighlight();
    }

    private void UpdateActiveSelectionHighlight()
    {
        var accent = (WpfBrush)(TryFindResource("AccentPrimaryBrush") ?? System.Windows.Media.Brushes.MediumPurple);
        var subtle = (WpfBrush)(TryFindResource("BorderSubtleBrush") ?? System.Windows.Media.Brushes.Gray);

        bool isDark = App.Engine.Settings.Theme == AppThemeKind.CamDark;
        DarkThemeCard.BorderBrush = isDark ? accent : subtle;
        DarkThemeCard.BorderThickness = new Thickness(isDark ? 1.8 : 1);
        WhiteThemeCard.BorderBrush = !isDark ? accent : subtle;
        WhiteThemeCard.BorderThickness = new Thickness(!isDark ? 1.8 : 1);

        bool isVi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        LangViCard.BorderBrush = isVi ? accent : subtle;
        LangViCard.BorderThickness = new Thickness(isVi ? 1.8 : 1);
        LangEnCard.BorderBrush = !isVi ? accent : subtle;
        LangEnCard.BorderThickness = new Thickness(!isVi ? 1.8 : 1);
    }

    private void SelectCamDark_Click(object sender, MouseButtonEventArgs e)
    {
        App.ApplyTheme(AppThemeKind.CamDark);
        App.Engine.SaveSettings();
        UpdateActiveSelectionHighlight();
        ThemeChanged?.Invoke();
    }

    private void SelectUltraWhite_Click(object sender, MouseButtonEventArgs e)
    {
        App.ApplyTheme(AppThemeKind.UltraWhite);
        App.Engine.SaveSettings();
        UpdateActiveSelectionHighlight();
        ThemeChanged?.Invoke();
    }

    private void SelectLangVi_Click(object sender, MouseButtonEventArgs e)
    {
        App.ApplyLanguage(AppLanguage.Vietnamese);
        App.Engine.SaveSettings();
        UpdateActiveSelectionHighlight();
    }

    private void SelectLangEn_Click(object sender, MouseButtonEventArgs e)
    {
        App.ApplyLanguage(AppLanguage.English);
        App.Engine.SaveSettings();
        UpdateActiveSelectionHighlight();
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        SystemStatusText.Text = vi ? "Đang kết nối lại toàn bộ phần cứng..." : "Reconnecting all hardware...";
        await Task.Run(() =>
        {
            App.Engine.ReconnectAll();
            App.Engine.ForceRefreshPeripherals();
        });
        SystemStatusText.Text = vi
            ? $"✓ Đã kết nối lại lúc {DateTime.Now:HH:mm:ss} — Kraken:{(App.Engine.Kraken.IsConnected ? "OK" : "--")} | NZXT RGB:{(App.Engine.NzxtRgb.IsConnected ? "OK" : "--")} | MSI:{(App.Engine.MsiMystic.IsConnected ? "OK" : "--")} | GPU:{(App.Engine.ColorfulGpu.IsConnected ? "OK" : "--")}"
            : $"✓ Reconnected at {DateTime.Now:HH:mm:ss} — Kraken:{(App.Engine.Kraken.IsConnected ? "OK" : "--")} | NZXT RGB:{(App.Engine.NzxtRgb.IsConnected ? "OK" : "--")} | MSI:{(App.Engine.MsiMystic.IsConnected ? "OK" : "--")} | GPU:{(App.Engine.ColorfulGpu.IsConnected ? "OK" : "--")}";
    }

    private void Pref_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.MinimizeToTrayOnClose = MinimizeTrayCheck.IsChecked == true;
        App.Engine.Settings.AutoApplyOnStartup = AutoApplyCheck.IsChecked == true;
        App.Engine.SaveSettings();
    }

    private void BatteryAlert_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.EnableBatteryAlerts = BatteryAlertCheck.IsChecked == true;
        App.Engine.SaveSettings();
    }

    private void BatteryThreshold_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (BatteryThresholdCombo.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int pct))
        {
            App.Engine.Settings.LowBatteryThreshold = pct;
            App.Engine.SaveSettings();
        }
    }

    private void TestBatteryAlert_Click(object sender, RoutedEventArgs e)
    {
        ((App)System.Windows.Application.Current).ShowBatteryTestNotification();
    }

    private void EnableAutostart_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        try
        {
            string exe = Environment.ProcessPath ?? "";
            var psi = new ProcessStartInfo("schtasks", $"/Create /TN \"ShuzukoControlAutostart\" /TR \"\\\"{exe}\\\"\" /SC ONLOGON /RL HIGHEST /F")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            SystemStatusText.Text = p?.ExitCode == 0
                ? (vi ? "✓ Đã bật tự khởi động cùng Windows (quyền Quản trị viên)." : "✓ Enabled Windows autostart task (ShuzukoControlAutostart).")
                : (vi ? "Không thể tạo tác vụ tự khởi động (hãy chạy app bằng quyền Admin)." : "Could not create task (ensure Shuzuko Control is running as Administrator).");
        }
        catch (Exception ex) { SystemStatusText.Text = ex.Message; }
    }

    private void DisableAutostart_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        try
        {
            var psi = new ProcessStartInfo("schtasks", "/Delete /TN \"ShuzukoControlAutostart\" /F")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            SystemStatusText.Text = vi ? "✓ Đã tắt tự khởi động cùng Windows." : "✓ Removed Windows autostart task.";
        }
        catch (Exception ex) { SystemStatusText.Text = ex.Message; }
    }
}
