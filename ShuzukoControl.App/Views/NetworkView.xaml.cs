using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace ShuzukoControl.App.Views;

public partial class NetworkView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;

    public NetworkView()
    {
        InitializeComponent();
        App.Engine.GoodbyeDpi.StateChanged += () => Dispatcher.BeginInvoke(RefreshState);
        LoadFromSettings();
    }

    public void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            var cfg = App.Engine.Settings.GoodbyeDpi;
            for (int i = 0; i < PresetCombo.Items.Count; i++)
            {
                if (PresetCombo.Items[i] is ComboBoxItem item && item.Tag?.ToString() == cfg.Preset.ToString())
                {
                    PresetCombo.SelectedIndex = i;
                    break;
                }
            }
            CustomArgsBox.Text = cfg.CustomArguments;
            CustomArgsPanel.Visibility = cfg.Preset == GoodbyeDpiPreset.Custom ? Visibility.Visible : Visibility.Collapsed;
            ChkAutoStartDpi.IsChecked = cfg.AutoStartWithApp;
            ChkCloudflareDns.IsChecked = cfg.UseCloudflareDns;
            ChkDomainListOnly.IsChecked = cfg.UseDomainListOnly;
            DomainsTextBox.Text = cfg.DomainsText;
            ChkAutoPauseRiot.IsChecked = cfg.AutoPauseOnRiotVanguard;
            RiotProcessBox.Text = cfg.RiotProcessNames;
            RefreshState();
        }
        finally
        {
            _suppress = false;
        }
    }

    public void RefreshState()
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        var cfg = App.Engine.Settings.GoodbyeDpi;
        var mgr = App.Engine.GoodbyeDpi;

        bool installed = mgr.IsInstalled(cfg);
        string exePath = mgr.ResolveExePath(cfg);
        ExePathText.Text = exePath;

        InstallBadgeText.Text = installed
            ? (vi ? "✓ Đã sẵn sàng (WinDivert64.sys OK)" : "✓ Ready (WinDivert64.sys OK)")
            : (vi ? "⚠ Chưa tải goodbyedpi.exe" : "⚠ goodbyedpi.exe not installed");
        InstallBadgeText.Foreground = installed
            ? (System.Windows.Media.Brush)FindResource("StatusOkBrush")
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));

        if (mgr.IsPausedForRiot)
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
            StatusPillText.Text = vi ? "Tạm dừng (Riot Vanguard)" : "Paused (Riot Vanguard)";
            BtnToggleDpi.Content = vi ? "Dừng hẳn" : "Stop";
        }
        else if (mgr.IsRunning)
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("StatusOkBrush");
            StatusPillText.Text = vi ? "Đang chạy ngầm" : "Running (Hidden)";
            BtnToggleDpi.Content = vi ? "Tắt GoodbyeDPI" : "Stop GoodbyeDPI";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            StatusPillText.Text = vi ? "Đã tắt" : "Stopped";
            BtnToggleDpi.Content = vi ? "Bật GoodbyeDPI" : "Start GoodbyeDPI";
        }

        LogTextBox.Text = mgr.GetRecentLogs();
        LogTextBox.ScrollToEnd();
    }

    private void SaveUiToConfig()
    {
        var cfg = App.Engine.Settings.GoodbyeDpi;
        if (PresetCombo.SelectedItem is ComboBoxItem ci && Enum.TryParse<GoodbyeDpiPreset>(ci.Tag?.ToString(), out var preset))
            cfg.Preset = preset;
        cfg.CustomArguments = CustomArgsBox.Text.Trim();
        cfg.AutoStartWithApp = ChkAutoStartDpi.IsChecked == true;
        cfg.UseCloudflareDns = ChkCloudflareDns.IsChecked == true;
        cfg.UseDomainListOnly = ChkDomainListOnly.IsChecked == true;
        cfg.DomainsText = DomainsTextBox.Text;
        cfg.AutoPauseOnRiotVanguard = ChkAutoPauseRiot.IsChecked == true;
        cfg.RiotProcessNames = RiotProcessBox.Text.Trim();
        App.Engine.SaveSettings();
    }

    private void PresetCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (PresetCombo.SelectedItem is ComboBoxItem ci && ci.Tag?.ToString() == "Custom")
            CustomArgsPanel.Visibility = Visibility.Visible;
        else
            CustomArgsPanel.Visibility = Visibility.Collapsed;
        SaveUiToConfig();
    }

    private void ConfigCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        SaveUiToConfig();
    }

    private void ToggleDpi_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToConfig();
        var mgr = App.Engine.GoodbyeDpi;
        if (mgr.IsRunning || mgr.IsPausedForRiot)
        {
            mgr.Stop(unloadDriver: true);
        }
        else
        {
            bool ok = mgr.Start(App.Engine.Settings.GoodbyeDpi);
            if (!ok)
                DownloadStatusText.Text = $"⚠ {mgr.LastError}";
            else
                DownloadStatusText.Text = string.Empty;
        }
        RefreshState();
    }

    private void SaveAndRestart_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToConfig();
        bool wasActive = App.Engine.GoodbyeDpi.IsRunning || App.Engine.GoodbyeDpi.IsPausedForRiot;
        if (wasActive)
        {
            App.Engine.GoodbyeDpi.Stop(unloadDriver: false, clearDesired: false);
            App.Engine.GoodbyeDpi.Start(App.Engine.Settings.GoodbyeDpi);
        }
        DownloadStatusText.Text = App.Engine.Settings.Language == AppLanguage.Vietnamese
            ? (wasActive ? "✓ Đã lưu và áp dụng lại GoodbyeDPI!" : "✓ Đã lưu cấu hình GoodbyeDPI.")
            : (wasActive ? "✓ Saved and restarted GoodbyeDPI!" : "✓ Saved GoodbyeDPI settings.");
        RefreshState();
    }

    private async void DownloadOfficial_Click(object sender, RoutedEventArgs e)
    {
        BtnDownloadDpi.IsEnabled = false;
        DownloadStatusText.Text = "Đang tải GoodbyeDPI 0.2.3rc3 chính chủ từ GitHub...";
        try
        {
            var progress = new Progress<string>(msg => DownloadStatusText.Text = msg);
            var (ok, msg) = await App.Engine.GoodbyeDpi.DownloadOfficialReleaseAsync(progress);
            if (ok)
            {
                App.Engine.Settings.GoodbyeDpi.CustomExePath = string.Empty;
                App.Engine.SaveSettings();
                DownloadStatusText.Text = $"✓ {msg}";
            }
            else
            {
                DownloadStatusText.Text = $"⚠ {msg}";
            }
        }
        finally
        {
            BtnDownloadDpi.IsEnabled = true;
            RefreshState();
        }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32OpenFileDialog
        {
            Title = "Chọn file goodbyedpi.exe (x86_64)",
            Filter = "GoodbyeDPI Executable (goodbyedpi.exe)|goodbyedpi.exe|All Executables (*.exe)|*.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            App.Engine.Settings.GoodbyeDpi.CustomExePath = dlg.FileName;
            App.Engine.SaveSettings();
            DownloadStatusText.Text = $"✓ Đã chọn: {dlg.FileName}";
            RefreshState();
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string exe = App.Engine.GoodbyeDpi.ResolveExePath(App.Engine.Settings.GoodbyeDpi);
        string dir = Path.GetDirectoryName(exe) ?? GoodbyeDpiManager.DefaultToolsDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void AddDomains(IEnumerable<string> toAdd)
    {
        var existing = DomainsTextBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        foreach (var d in toAdd)
        {
            if (!existing.Contains(d, StringComparer.OrdinalIgnoreCase))
                existing.Add(d);
        }
        DomainsTextBox.Text = string.Join(Environment.NewLine, existing);
        SaveUiToConfig();
    }

    private void AddSteamDomains_Click(object sender, RoutedEventArgs e) => AddDomains(new[]
    {
        "steampowered.com", "steamcommunity.com", "store.steampowered.com",
        "steamstatic.com", "steamcontent.com", "steamcdn-a.akamaihd.net",
        "steam-chat.com", "steamgames.com", "steamusercontent.com"
    });

    private void AddDiscordDomains_Click(object sender, RoutedEventArgs e) => AddDomains(new[]
    {
        "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media"
    });

    private void RefreshLog_Click(object sender, RoutedEventArgs e) => RefreshState();
}
