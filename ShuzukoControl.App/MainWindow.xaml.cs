using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ShuzukoControl.App.Views;
using ShuzukoControl.Core.Models;
using SkiaSharp;
using Forms = System.Windows.Forms;

namespace ShuzukoControl.App;

public partial class MainWindow : Window
{
    private readonly DashboardView _dashboardView = new();
    private readonly CoolingView _coolingView = new();
    private readonly LightingView _lightingView = new();
    private readonly KrakenLcdView _krakenLcdView = new();
    private readonly KeyboardView _keyboardView = new();
    private readonly AudioView _audioView = new();
    private readonly VoiceAiView _voiceAiView = new();
    private readonly NetworkView _networkView = new();
    private readonly SettingsView _settingsView = new();
    private int _lastFanChannelCount = -1;
    private bool _isCustomMaximized;
    private Rect _restoreBounds;

    public MainWindow()
    {
        InitializeComponent();
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        AppVersionText.Text = ver != null
            ? $"Shuzuko Control v{ver.Major}.{ver.Minor}.{ver.Build}"
            : "Shuzuko Control v1.1.1";

        MainContentHost.Content = _dashboardView;

        App.Engine.TelemetryUpdated += OnTelemetryUpdated;
        App.Engine.KrakenPreviewUpdated += OnKrakenPreviewUpdated;
    }

    private void OnTelemetryUpdated(HardwareTelemetry t)
    {
        Dispatcher.BeginInvoke(() =>
        {
            string cpuStr = t.CpuTempC > 0 ? $"CPU {t.CpuTempC:0}°C" : $"CPU {t.CpuLoadPercent:0}%";
            string liqStr = t.KrakenConnected ? $" • Liquid {t.LiquidTempC:0.0}°C" : "";

            string batStr = "";
            foreach (var p in t.Peripherals)
            {
                if (p.BatteryPercent < 0) continue;
                string shortName = p.Id switch
                {
                    "logitech_gpro" => "G Pro",
                    "xinmeng_m75_pro" => "M75",
                    "razer_hammerhead_v3x" => "Razer",
                    _ => p.Name
                };
                string bolt = p.IsCharging ? "⚡" : "";
                batStr += $" • {shortName} {p.BatteryPercent}%{bolt}";
            }

            TopTelemetryStrip.Text = $"{cpuStr} • GPU {t.GpuTempC:0}°C{liqStr} • RAM {t.RamUsedGb:0.0}/{t.RamTotalGb:0.0}GB{batStr}";
            ((App)System.Windows.Application.Current).UpdateTrayTooltip(t);

            _dashboardView.UpdateTelemetry(t);
            _audioView.UpdateLiveAudioStatus(t.UsingHeadsetAudio, t.RazerEarbudsDocked);
            if (App.Engine.Settings.FanChannels.Count != _lastFanChannelCount)
            {
                _lastFanChannelCount = App.Engine.Settings.FanChannels.Count;
                _coolingView.RefreshChannelList();
            }
            _coolingView.UpdateTelemetry(t);
        });
    }

    private void OnKrakenPreviewUpdated(SKBitmap bmp)
    {
        Dispatcher.BeginInvoke(() => _krakenLcdView.UpdatePreviewBitmap(bmp));
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (MainContentHost == null) return;
        if (NavDashboard.IsChecked == true) MainContentHost.Content = _dashboardView;
        else if (NavCooling.IsChecked == true) { _coolingView.RefreshChannelList(); MainContentHost.Content = _coolingView; }
        else if (NavLighting.IsChecked == true) MainContentHost.Content = _lightingView;
        else if (NavKrakenLcd.IsChecked == true) MainContentHost.Content = _krakenLcdView;
        else if (NavKeyboard.IsChecked == true) { MainContentHost.Content = _keyboardView; _keyboardView.RefreshStatus(); }
        else if (NavAudio.IsChecked == true) { MainContentHost.Content = _audioView; _audioView.RefreshFromHardwareAsync(); }
        else if (NavVoiceAi.IsChecked == true) { MainContentHost.Content = _voiceAiView; _voiceAiView.OnViewActivated(); }
        else if (NavNetwork.IsChecked == true) { MainContentHost.Content = _networkView; _networkView.RefreshState(); }
        else if (NavSettings.IsChecked == true) { _settingsView.RefreshStatus(); MainContentHost.Content = _settingsView; }
    }

    private void TitleBar_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleTaskbarSafeMaximize();
            return;
        }
        if (_isCustomMaximized)
        {
            // Smooth drag-out from maximized state
            var screenPos = PointToScreen(e.GetPosition(this));
            var dpi = VisualTreeHelper.GetDpi(this);
            double relX = e.GetPosition(this).X / Math.Max(1, ActualWidth);
            ToggleTaskbarSafeMaximize();
            Left = screenPos.X / dpi.DpiScaleX - Width * relX;
            Top = screenPos.Y / dpi.DpiScaleY - 18;
        }
        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleTaskbarSafeMaximize();

    private void ToggleTaskbarSafeMaximize()
    {
        if (!_isCustomMaximized)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            var hwnd = new WindowInteropHelper(this).Handle;
            var screen = Forms.Screen.FromHandle(hwnd);
            var work = screen.WorkingArea; // Strictly excludes Windows Taskbar!
            var dpi = VisualTreeHelper.GetDpi(this);

            Left = work.Left / dpi.DpiScaleX;
            Top = work.Top / dpi.DpiScaleY;
            Width = work.Width / dpi.DpiScaleX;
            Height = work.Height / dpi.DpiScaleY;

            RootWindowBorder.CornerRadius = new CornerRadius(0);
            SidebarBorder.CornerRadius = new CornerRadius(0);
            MaximizeGlyph.Data = Geometry.Parse("M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z M 2.5,2.5 L 2.5,0.5 L 9.5,0.5 L 9.5,7.5 L 7.5,7.5");
            _isCustomMaximized = true;
            UpdateRootClip();
        }
        else
        {
            Left = _restoreBounds.Left;
            Top = _restoreBounds.Top;
            Width = _restoreBounds.Width;
            Height = _restoreBounds.Height;

            RootWindowBorder.CornerRadius = new CornerRadius(16);
            SidebarBorder.CornerRadius = new CornerRadius(15, 0, 0, 15);
            MaximizeGlyph.Data = Geometry.Parse("M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
            _isCustomMaximized = false;
            UpdateRootClip();
        }
    }

    private void RootContentGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRootClip();

    private void UpdateRootClip()
    {
        if (RootContentGrid == null || RootContentGrid.ActualWidth <= 0 || RootContentGrid.ActualHeight <= 0) return;
        double r = _isCustomMaximized ? 0 : 15;
        RootContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, RootContentGrid.ActualWidth, RootContentGrid.ActualHeight), r, r);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (App.Engine.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            ((App)System.Windows.Application.Current).ExitCompletely();
        }
    }
}
