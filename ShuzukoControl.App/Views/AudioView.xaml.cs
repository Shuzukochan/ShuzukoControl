using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace ShuzukoControl.App.Views;

public partial class AudioView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;
    private readonly Slider[] _eqSliders = new Slider[10];
    private readonly TextBlock[] _eqValueLabels = new TextBlock[10];

    private static readonly WpfBrush BrushOk = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129));
    private static readonly WpfBrush BrushWarn = new SolidColorBrush(WpfColor.FromRgb(245, 158, 11));
    private static readonly WpfBrush BrushCritical = new SolidColorBrush(WpfColor.FromRgb(239, 68, 68));
    private static readonly WpfBrush BrushCharging = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248));
    private static readonly WpfBrush BrushOffline = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));

    public AudioView()
    {
        InitializeComponent();
        BuildEqSliders();
        _suppress = false;
    }

    private void BuildEqSliders()
    {
        EqSlidersGrid.Children.Clear();
        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            var col = new Grid();
            col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var valTxt = new TextBlock
            {
                Text = "0 dB",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            valTxt.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimaryBrush");
            Grid.SetRow(valTxt, 0);

            var slider = new Slider
            {
                Orientation = WpfOrientation.Vertical,
                Minimum = -12,
                Maximum = 12,
                Value = 0,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 6)
            };
            slider.ValueChanged += (_, _) =>
            {
                int db = (int)Math.Round(slider.Value);
                valTxt.Text = db > 0 ? $"+{db}" : $"{db}";
                if (!_suppress) HighlightPresetButton(31); // Custom
            };
            Grid.SetRow(slider, 1);

            var freqTxt = new TextBlock
            {
                Text = RazerHeadsetController.BandLabels[i],
                FontSize = 11,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            freqTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetRow(freqTxt, 2);

            col.Children.Add(valTxt);
            col.Children.Add(slider);
            col.Children.Add(freqTxt);

            _eqSliders[idx] = slider;
            _eqValueLabels[idx] = valTxt;
            EqSlidersGrid.Children.Add(col);
        }
    }

    public async void RefreshFromHardwareAsync()
    {
        RefreshAudioBtn.IsEnabled = false;
        try
        {
            LoadAudioRoutingUi();
            var st = await Task.Run(() => App.Engine.RazerHeadset.ReadFullState());
            ApplyStateToUi(st);
        }
        finally
        {
            RefreshAudioBtn.IsEnabled = true;
        }
    }

    private void LoadAudioRoutingUi()
    {
        _suppress = true;
        try
        {
            var cfg = App.Engine.Settings.AudioRouting;
            App.Engine.AudioSwitcher.EnsureDefaultSelections(cfg);

            var playbacks = App.Engine.AudioSwitcher.GetPlaybackDevices();
            var captures = App.Engine.AudioSwitcher.GetCaptureDevices();

            DesktopSpeakerCombo.ItemsSource = playbacks;
            DesktopSpeakerCombo.SelectedItem = playbacks.FirstOrDefault(d => d.Id == cfg.DesktopPlaybackId)
                                            ?? playbacks.FirstOrDefault();

            DesktopMicCombo.ItemsSource = captures;
            DesktopMicCombo.SelectedItem = captures.FirstOrDefault(d => d.Id == cfg.DesktopCaptureId)
                                        ?? captures.FirstOrDefault();

            AutoDockSwitchCheck.IsChecked = cfg.AutoSwitchOnRazerDock;
            AutoGameSwitchCheck.IsChecked = cfg.AutoSwitchOnGame;
            GameProcessBox.Text = cfg.GameProcessNames;

            UpdateAudioModeButtons();
        }
        finally
        {
            _suppress = false;
        }
    }

    public void UpdateLiveAudioStatus(bool usingHeadset, bool isDocked)
    {
        var accent = (Style)FindResource("AccentButtonStyle");
        var ghost = (Style)FindResource("GhostButtonStyle");
        BtnAudioHeadset.Style = usingHeadset ? accent : ghost;
        BtnAudioDesktop.Style = !usingHeadset ? accent : ghost;

        if (App.Engine.RazerHeadset.IsConnected)
        {
            bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
            var st = App.Engine.RazerHeadset.LatestState;
            string sn = string.IsNullOrWhiteSpace(st.SerialNumber) ? "" : $" • SN: {st.SerialNumber}";
            if (isDocked)
            {
                ConnectionStatusText.Text = vi ? $"⚡ Đang sạc trong dock{sn}" : $"⚡ Charging in Dock{sn}";
                ConnectionStatusText.Foreground = BrushCharging;
            }
            else
            {
                ConnectionStatusText.Text = vi ? $"● Đang đeo (2.4GHz){sn}" : $"● Active (2.4GHz){sn}";
                ConnectionStatusText.Foreground = BrushOk;
            }
        }
    }

    private void UpdateAudioModeButtons()
    {
        bool usingHeadset = App.Engine.AudioSwitcher.IsCurrentlyUsingHeadset(App.Engine.Settings.AudioRouting);
        var accent = (Style)FindResource("AccentButtonStyle");
        var ghost = (Style)FindResource("GhostButtonStyle");
        BtnAudioHeadset.Style = usingHeadset ? accent : ghost;
        BtnAudioDesktop.Style = !usingHeadset ? accent : ghost;
    }

    private void SwitchToDesktop_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        bool ok = App.Engine.SwitchAudioToDesktop();
        UpdateAudioModeButtons();
        AudioActionStatusText.Text = ok
            ? (vi ? "✓ Đã chuyển sang Loa ngoài + Mic rời" : "✓ Switched to Desktop Speakers + External Mic")
            : (vi ? "Không chuyển được thiết bị âm thanh." : "Could not switch audio device.");
    }

    private void SwitchToHeadset_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        bool ok = App.Engine.SwitchAudioToHeadset();
        UpdateAudioModeButtons();
        AudioActionStatusText.Text = ok
            ? (vi ? "✓ Đã chuyển sang Tai nghe + Mic Razer Hammerhead" : "✓ Switched to Razer Hammerhead Headset + Mic")
            : (vi ? "Không tìm thấy tai nghe Razer trong Windows Audio." : "Razer headset audio endpoint not found.");
    }

    private void AudioRouting_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.AudioRouting;
        cfg.AutoSwitchOnRazerDock = AutoDockSwitchCheck.IsChecked == true;
        cfg.AutoSwitchOnGame = AutoGameSwitchCheck.IsChecked == true;
        cfg.GameProcessNames = GameProcessBox.Text.Trim();
        App.Engine.SaveSettings();
    }

    private void GameProcessBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.AudioRouting.GameProcessNames = GameProcessBox.Text.Trim();
        App.Engine.SaveSettings();
    }

    private void DesktopDevice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.AudioRouting;
        if (DesktopSpeakerCombo.SelectedItem is AudioEndpointInfo spk)
            cfg.DesktopPlaybackId = spk.Id;
        if (DesktopMicCombo.SelectedItem is AudioEndpointInfo mic)
            cfg.DesktopCaptureId = mic.Id;
        App.Engine.SaveSettings();
    }

    private void ApplyStateToUi(RazerHeadsetState st)
    {
        _suppress = true;
        try
        {
            bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
            if (st.IsDocked)
            {
                string sn = string.IsNullOrWhiteSpace(st.SerialNumber) ? "" : $" • SN: {st.SerialNumber}";
                ConnectionStatusText.Text = vi ? $"⚡ Đang sạc trong dock{sn}" : $"⚡ Charging in Dock{sn}";
                ConnectionStatusText.Foreground = BrushCharging;
            }
            else if (st.IsConnected)
            {
                string sn = string.IsNullOrWhiteSpace(st.SerialNumber) ? "" : $" • SN: {st.SerialNumber}";
                ConnectionStatusText.Text = vi ? $"● Đang đeo (2.4GHz){sn}" : $"● Active (2.4GHz){sn}";
                ConnectionStatusText.Foreground = BrushOk;
            }
            else
            {
                ConnectionStatusText.Text = vi ? "○ Chưa phát hiện dongle Razer" : "○ Razer dongle not detected";
                ConnectionStatusText.Foreground = BrushWarn;
            }

            UpdateEarbudUi(LeftBatText, LeftBatBar, st.LeftBatteryPercent);
            UpdateEarbudUi(RightBatText, RightBatBar, st.RightBatteryPercent);

            HighlightPresetButton(st.EqPreset);
            for (int i = 0; i < 10 && i < st.EqBands.Length; i++)
            {
                _eqSliders[i].Value = Math.Clamp(st.EqBands[i], -12, 12);
                int db = st.EqBands[i];
                _eqValueLabels[i].Text = db > 0 ? $"+{db}" : $"{db}";
            }

            DndCheck.IsChecked = st.DoNotDisturb;
            GestureCheck.IsChecked = st.TouchGesturesEnabled;

            int idle = st.IdleTimeoutSeconds;
            int idx = idle switch { <= 300 => 0, <= 600 => 1, <= 900 => 2, <= 1800 => 3, _ => 4 };
            AutoOffCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppress = false;
        }
    }

    private void UpdateEarbudUi(TextBlock label, System.Windows.Controls.ProgressBar bar, int pct)
    {
        int threshold = Math.Clamp(App.Engine.Settings.LowBatteryThreshold, 5, 50);
        if (pct < 0)
        {
            label.Text = "--";
            label.Foreground = BrushOffline;
            bar.Value = 0;
            bar.Foreground = BrushOffline;
            return;
        }

        WpfBrush brush = pct <= threshold ? BrushCritical : (pct <= 40 ? BrushWarn : BrushOk);
        label.Text = $"{pct}%";
        label.Foreground = brush;
        bar.Value = pct;
        bar.Foreground = brush;
    }

    private void HighlightPresetButton(byte presetId)
    {
        var accentStyle = (Style)FindResource("AccentButtonStyle");
        var ghostStyle = (Style)FindResource("GhostButtonStyle");
        BtnPresetGame.Style = presetId == 1 ? accentStyle : ghostStyle;
        BtnPresetMusic.Style = presetId == 2 ? accentStyle : ghostStyle;
        BtnPresetMovie.Style = presetId == 3 ? accentStyle : ghostStyle;
        BtnPresetCustom.Style = presetId == 31 ? accentStyle : ghostStyle;
    }

    private async Task ApplyPresetAsync(byte presetId, string labelVi, string labelEn)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        AudioActionStatusText.Text = vi ? "Đang gửi cấu hình xuống tai nghe..." : "Applying EQ to headset...";
        var (ok, bands) = await Task.Run(() =>
        {
            bool res = App.Engine.RazerHeadset.SetEqPreset(presetId, out var b);
            return (res, b);
        });

        if (ok)
        {
            _suppress = true;
            try
            {
                HighlightPresetButton(presetId);
                for (int i = 0; i < 10 && i < bands.Length; i++)
                {
                    _eqSliders[i].Value = Math.Clamp(bands[i], -12, 12);
                    _eqValueLabels[i].Text = bands[i] > 0 ? $"+{bands[i]}" : $"{bands[i]}";
                }
            }
            finally { _suppress = false; }
            AudioActionStatusText.Text = vi ? $"✓ Đã chuyển sang EQ {labelVi}" : $"✓ Switched to {labelEn} EQ";
        }
        else
        {
            AudioActionStatusText.Text = vi ? "Không gửi được (hãy lấy tai nghe ra khỏi hộp sạc)." : "Failed (ensure earbuds are awake & out of case).";
        }
    }

    private void RefreshAudio_Click(object sender, RoutedEventArgs e) => RefreshFromHardwareAsync();
    private async void PresetGame_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(1, "Chơi Game", "Game");
    private async void PresetMusic_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(2, "Nghe Nhạc", "Music");
    private async void PresetMovie_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(3, "Xem Phim", "Movie");
    private async void PresetCustom_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(31, "Tùy chỉnh", "Custom");

    private void EqFlat_Click(object sender, RoutedEventArgs e)
    {
        _suppress = true;
        try
        {
            for (int i = 0; i < 10; i++)
            {
                _eqSliders[i].Value = 0;
                _eqValueLabels[i].Text = "0";
            }
            HighlightPresetButton(31);
        }
        finally { _suppress = false; }
    }

    private async void EqApply_Click(object sender, RoutedEventArgs e)
    {
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        int[] bands = _eqSliders.Select(s => (int)Math.Round(s.Value)).ToArray();
        AudioActionStatusText.Text = vi ? "Đang lưu 10 cần EQ vào tai nghe..." : "Saving custom 10-band EQ to headset...";
        bool ok = await Task.Run(() => App.Engine.RazerHeadset.SetCustomEqBands(bands));
        if (ok) HighlightPresetButton(31);
        AudioActionStatusText.Text = ok
            ? (vi ? "✓ Đã lưu EQ tùy chỉnh trực tiếp vào chip tai nghe!" : "✓ Saved custom EQ directly to earbuds!")
            : (vi ? "Không lưu được EQ (kiểm tra kết nối tai nghe)." : "Could not save EQ (check headset connection).");
    }

    private async void Dnd_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        bool on = DndCheck.IsChecked == true;
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        bool ok = await Task.Run(() => App.Engine.RazerHeadset.SetDoNotDisturb(on));
        AudioActionStatusText.Text = ok
            ? (vi ? $"✓ Không làm phiền (DND): {(on ? "Bật" : "Tắt")}" : $"✓ Do Not Disturb: {(on ? "Enabled" : "Disabled")}")
            : (vi ? "Không cập nhật được DND." : "Failed to update DND.");
    }

    private async void Gesture_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        bool on = GestureCheck.IsChecked == true;
        bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
        bool ok = await Task.Run(() => App.Engine.RazerHeadset.SetTouchGestures(on));
        AudioActionStatusText.Text = ok
            ? (vi ? $"✓ Cảm ứng chạm: {(on ? "Bật" : "Tắt")}" : $"✓ Touch Gestures: {(on ? "Enabled" : "Disabled")}")
            : (vi ? "Không cập nhật được cảm ứng." : "Failed to update touch gestures.");
    }

    private async void AutoOff_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (AutoOffCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int secs))
        {
            bool vi = App.Engine.Settings.Language == AppLanguage.Vietnamese;
            bool ok = await Task.Run(() => App.Engine.RazerHeadset.SetIdleTimeoutSeconds(secs));
            AudioActionStatusText.Text = ok
                ? (vi ? $"✓ Tự tắt sau {secs / 60} phút không sử dụng" : $"✓ Auto Power Off set to {secs / 60} min")
                : (vi ? "Không lưu được thời gian tự tắt." : "Failed to set Auto Power Off.");
        }
    }
}
