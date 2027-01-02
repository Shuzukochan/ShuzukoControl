using System.Drawing;
using System.Windows;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using Forms = System.Windows.Forms;

namespace ShuzukoControl.App;

public partial class App : System.Windows.Application
{
    public static ShuzukoEngine Engine { get; } = new();
    private Forms.NotifyIcon? _trayIcon;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogCrash(exArgs.Exception);
            System.Windows.MessageBox.Show(
                $"Shuzuko Control encountered an error:\n{exArgs.Exception.Message}\n\nDetails saved to %APPDATA%\\ShuzukoControl\\crash.log",
                "Shuzuko Control", MessageBoxButton.OK, MessageBoxImage.Error);
            exArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex) LogCrash(ex);
        };

        base.OnStartup(e);

        ApplyTheme(Engine.Settings.Theme);
        ApplyLanguage(Engine.Settings.Language);
        SetupTrayIcon();

        Engine.LowBatteryAlertTriggered += OnLowBatteryAlert;

        _mainWindow = new MainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();

        // Initialize hardware asynchronously so the window opens immediately
        Task.Run(() =>
        {
            Engine.InitializeHardware();
            Engine.StartLoops();
        });
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShuzukoControl");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }

    public static void ApplyTheme(AppThemeKind theme)
    {
        Engine.Settings.Theme = theme;
        string uri = theme == AppThemeKind.UltraWhite
            ? "Themes/UltraWhite.xaml"
            : "Themes/CamDark.xaml";

        var merged = Current.Resources.MergedDictionaries;
        if (merged.Count > 0)
            merged[0] = new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) };
        else
            merged.Insert(0, new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) });
    }

    public static void ApplyLanguage(AppLanguage lang)
    {
        Engine.Settings.Language = lang;
        string uri = lang == AppLanguage.English
            ? "Themes/Lang_en.xaml"
            : "Themes/Lang_vi.xaml";

        var merged = Current.Resources.MergedDictionaries;
        if (merged.Count > 1)
            merged[1] = new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) };
        else
            merged.Add(new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) });
    }

    private void SetupTrayIcon()
    {
        Icon appIcon = SystemIcons.Application;
        try
        {
            string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "shuzuko.ico");
            if (System.IO.File.Exists(icoPath))
                appIcon = new Icon(icoPath);
        }
        catch { }

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Shuzuko Control — All-in-One PC Hub",
            Icon = appIcon,
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Shuzuko Control", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Preset: Silent", null, (_, _) => Engine.ApplyPreset("Silent"));
        menu.Items.Add("Preset: Balanced", null, (_, _) => Engine.ApplyPreset("Balanced"));
        menu.Items.Add("Preset: Performance", null, (_, _) => Engine.ApplyPreset("Performance"));
        menu.Items.Add("Preset: Stealth (LED Off)", null, (_, _) => Engine.ApplyPreset("Stealth"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Audio: Speakers + External Mic", null, (_, _) => Engine.SwitchAudioToDesktop());
        menu.Items.Add("Audio: Razer Hammerhead", null, (_, _) => Engine.SwitchAudioToHeadset());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("GoodbyeDPI: Start", null, (_, _) => Engine.GoodbyeDpi.Start(Engine.Settings.GoodbyeDpi));
        menu.Items.Add("GoodbyeDPI: Stop", null, (_, _) => Engine.GoodbyeDpi.Stop(unloadDriver: true));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Voice AI: Toggle Female / Real Voice", null, (_, _) => { Engine.VoiceAi.ToggleBypass(Engine.Settings.VoiceAi); Engine.SaveSettings(); });
        menu.Items.Add("Voice AI: Stop", null, (_, _) => Engine.VoiceAi.StopStreaming());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit Shuzuko Control", null, (_, _) => ExitCompletely());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.BalloonTipClicked += (_, _) => ShowMainWindow();
    }

    private void OnLowBatteryAlert(LowBatteryAlertEventArgs args)
    {
        Dispatcher.BeginInvoke(() => ShowLowBatteryNotification(args));
    }

    public void ShowLowBatteryNotification(LowBatteryAlertEventArgs args)
    {
        if (_trayIcon == null) return;
        bool vi = Engine.Settings.Language == AppLanguage.Vietnamese;

        string title = args.IsCritical
            ? (vi ? "Pin yếu khẩn cấp — Cần sạc ngay!" : "Critical Battery — Charge Now!")
            : (vi ? "Sắp hết pin — Cần cắm sạc" : "Low Battery — Charge Needed");

        string body = args.IsCritical
            ? (vi
                ? $"{args.DeviceName} chỉ còn {args.BatteryPercent}% pin. Hãy cắm sạc ngay để tránh ngắt kết nối!"
                : $"{args.DeviceName} is down to {args.BatteryPercent}% battery. Plug in to charge immediately!")
            : (vi
                ? $"{args.DeviceName} hiện còn {args.BatteryPercent}% pin. Nhớ cắm sạc sớm nhé!"
                : $"{args.DeviceName} is at {args.BatteryPercent}% battery. Please charge soon!");

        _trayIcon.ShowBalloonTip(
            8000,
            title,
            body,
            args.IsCritical ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Warning);
    }

    public void ShowBatteryTestNotification()
    {
        var sample = Engine.LatestTelemetry.Peripherals.FirstOrDefault(p => p.BatteryPercent >= 0);
        string name = sample?.Name ?? "Xinmeng M75 Pro";
        int pct = sample != null && sample.BatteryPercent <= Engine.Settings.LowBatteryThreshold
            ? sample.BatteryPercent
            : Engine.Settings.LowBatteryThreshold;

        ShowLowBatteryNotification(new LowBatteryAlertEventArgs
        {
            DeviceId = sample?.Id ?? "test",
            DeviceName = name,
            BatteryPercent = pct,
            IsCritical = pct <= 10
        });
    }

    public void UpdateTrayTooltip(HardwareTelemetry t)
    {
        if (_trayIcon == null) return;
        try
        {
            var parts = new List<string> { "Shuzuko" };
            foreach (var p in t.Peripherals)
            {
                if (p.BatteryPercent < 0) continue;
                string shortName = p.Id switch
                {
                    "logitech_gpro" => "GPro",
                    "xinmeng_m75_pro" => "M75",
                    "razer_hammerhead_v3x" => "V3X",
                    _ => "Dev"
                };
                string chg = p.IsCharging ? "+" : "";
                parts.Add($"{shortName} {p.BatteryPercent}%{chg}");
            }
            string text = parts.Count > 1
                ? string.Join(" | ", parts)
                : "Shuzuko Control — All-in-One PC Hub";
            if (text.Length > 63) text = text[..63];
            _trayIcon.Text = text;
        }
        catch { }
    }

    public void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ExitCompletely()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        Engine.Dispose();
        Shutdown();
    }
}
