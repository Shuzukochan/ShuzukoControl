using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using SkiaSharp;

namespace ShuzukoControl.App.Views;

public partial class KrakenLcdView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;
    private bool _isDraggingPreview;
    private System.Windows.Point _dragStartPoint;
    private double _dragStartOffsetX;
    private double _dragStartOffsetY;

    public KrakenLcdView()
    {
        InitializeComponent();
        LoadFromSettings();
        RenderLocalPreview();
    }

    private void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            var cfg = App.Engine.Settings.KrakenLcd;
            SelectComboByTag(LcdModeCombo, cfg.Mode.ToString());
            SelectComboByTag(Metric1Combo, cfg.PrimaryMetric.ToString());
            SelectComboByTag(Metric2Combo, cfg.SecondaryMetric.ToString());

            LcdBrightnessSlider.Value = cfg.Brightness;
            LcdBrightnessText.Text = $"{cfg.Brightness}%";
            DimSlider.Value = cfg.BackgroundDimPercent;
            DimValueText.Text = $"{cfg.BackgroundDimPercent}%";
            ZoomSlider.Value = Math.Clamp(cfg.MediaZoom, 0.5, 3.5);
            ZoomValueText.Text = $"{Math.Round(ZoomSlider.Value * 100)}%";
            MediaPathBox.Text = string.IsNullOrWhiteSpace(cfg.CustomMediaPath)
                ? "(Solid Background — Click Upload to add Image or GIF)"
                : cfg.CustomMediaPath;

            UpdateStatusBadge();
        }
        finally
        {
            _suppress = false;
        }
    }

    public void UpdatePreviewBitmap(SKBitmap bmp)
    {
        if (_isDraggingPreview) { bmp.Dispose(); return; } // Avoid overwriting while user actively drags!
        RenderBitmapToImage(bmp);
        UpdateStatusBadge();
    }

    private void RenderBitmapToImage(SKBitmap bmp)
    {
        try
        {
            using (bmp)
            using (var img = SKImage.FromBitmap(bmp))
            using (var data = img.Encode(SKEncodedImageFormat.Png, 85))
            using (var ms = new MemoryStream(data.ToArray()))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                LcdPreviewImage.Source = bi;
            }
        }
        catch { }
    }

    private void RenderLocalPreview()
    {
        var bmp = KrakenLcdRenderer.RenderFrame(App.Engine.Settings.KrakenLcd, App.Engine.LatestTelemetry);
        RenderBitmapToImage(bmp);
    }

    private void UpdateStatusBadge()
    {
        var k = App.Engine.Kraken;
        if (!k.IsConnected)
            LcdConnectionStatus.Text = "○ Kraken Elite not connected";
        else if (k.IsLcdBulkReady)
            LcdConnectionStatus.Text = $"● Kraken LCD Ready (FW {k.FirmwareVersion} • Rot {App.Engine.Settings.KrakenLcd.OrientationDegrees}°)";
        else
            LcdConnectionStatus.Text = $"◐ HID Connected (FW {k.FirmwareVersion}) — Close NZXT CAM for WinUSB LCD";
    }

    // === Interactive Drag-Pan & Scroll-Zoom directly on the Circular Preview ===
    private void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(App.Engine.Settings.KrakenLcd.CustomMediaPath)) return;
        _isDraggingPreview = true;
        _dragStartPoint = e.GetPosition(PreviewSurface);
        _dragStartOffsetX = App.Engine.Settings.KrakenLcd.MediaOffsetX;
        _dragStartOffsetY = App.Engine.Settings.KrakenLcd.MediaOffsetY;
        PreviewSurface.CaptureMouse();
    }

    private void Preview_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingPreview) return;
        var cur = e.GetPosition(PreviewSurface);
        double radius = Math.Max(1, PreviewSurface.ActualWidth / 2.0);
        double dx = (cur.X - _dragStartPoint.X) / radius;
        double dy = (cur.Y - _dragStartPoint.Y) / radius;

        var cfg = App.Engine.Settings.KrakenLcd;
        cfg.MediaOffsetX = Math.Clamp(_dragStartOffsetX + dx, -2.0, 2.0);
        cfg.MediaOffsetY = Math.Clamp(_dragStartOffsetY + dy, -2.0, 2.0);
        RenderLocalPreview();
    }

    private void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingPreview) return;
        _isDraggingPreview = false;
        PreviewSurface.ReleaseMouseCapture();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void Preview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(App.Engine.Settings.KrakenLcd.CustomMediaPath)) return;
        double step = e.Delta > 0 ? 0.12 : -0.12;
        var cfg = App.Engine.Settings.KrakenLcd;
        cfg.MediaZoom = Math.Clamp(cfg.MediaZoom + step, 0.5, 3.5);

        _suppress = true;
        ZoomSlider.Value = cfg.MediaZoom;
        ZoomValueText.Text = $"{Math.Round(cfg.MediaZoom * 100)}%";
        _suppress = false;

        RenderLocalPreview();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
        e.Handled = true;
    }

    private void ZoomSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        App.Engine.Settings.KrakenLcd.MediaZoom = e.NewValue;
        ZoomValueText.Text = $"{Math.Round(e.NewValue * 100)}%";
        RenderLocalPreview();
    }

    private void ZoomSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void ResetTransform_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.KrakenLcd;
        cfg.MediaZoom = 1.0;
        cfg.MediaOffsetX = 0.0;
        cfg.MediaOffsetY = 0.0;
        LoadFromSettings();
        RenderLocalPreview();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && item.Tag?.ToString() == tag)
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private void Metric_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.KrakenLcd;
        if (Metric1Combo.SelectedItem is ComboBoxItem m1 && Enum.TryParse<LcdMetricKind>(m1.Tag?.ToString(), out var k1))
            cfg.PrimaryMetric = k1;
        if (Metric2Combo.SelectedItem is ComboBoxItem m2 && Enum.TryParse<LcdMetricKind>(m2.Tag?.ToString(), out var k2))
            cfg.SecondaryMetric = k2;
        RenderLocalPreview();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void LcdMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (LcdModeCombo.SelectedItem is ComboBoxItem item && Enum.TryParse<KrakenLcdDisplayMode>(item.Tag?.ToString(), out var mode))
        {
            App.Engine.Settings.KrakenLcd.Mode = mode;
            RenderLocalPreview();
            App.Engine.SaveSettings();
            App.Engine.ApplyKrakenLcdSettings();
        }
    }

    private void BrowseMedia_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Background Image or Animated GIF for Kraken Elite LCD",
            Filter = "Images & GIFs (*.png;*.jpg;*.jpeg;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.webp|All Files|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            var cfg = App.Engine.Settings.KrakenLcd;
            cfg.CustomMediaPath = dlg.FileName;
            cfg.MediaZoom = 1.0;
            cfg.MediaOffsetX = 0.0;
            cfg.MediaOffsetY = 0.0;
            LoadFromSettings();
            RenderLocalPreview();
            App.Engine.SaveSettings();
            App.Engine.ApplyKrakenLcdSettings();
        }
    }

    private void ClearMedia_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.KrakenLcd;
        cfg.CustomMediaPath = string.Empty;
        cfg.MediaZoom = 1.0;
        cfg.MediaOffsetX = 0.0;
        cfg.MediaOffsetY = 0.0;
        LoadFromSettings();
        RenderLocalPreview();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void DimSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        int val = (int)Math.Round(e.NewValue);
        App.Engine.Settings.KrakenLcd.BackgroundDimPercent = val;
        DimValueText.Text = $"{val}%";
        RenderLocalPreview();
    }

    private void DimSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void LcdBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        int val = (int)Math.Round(e.NewValue);
        App.Engine.Settings.KrakenLcd.Brightness = val;
        LcdBrightnessText.Text = $"{val}%";
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int deg))
        {
            App.Engine.Settings.KrakenLcd.OrientationDegrees = deg;
            App.Engine.SaveSettings();
            App.Engine.ApplyKrakenLcdSettings();
            UpdateStatusBadge();
        }
    }

    private void LcdThemePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        var p = tag.Split('|');
        if (p.Length < 4) return;

        var cfg = App.Engine.Settings.KrakenLcd;
        cfg.BackgroundHex = p[0];
        cfg.PrimaryAccentHex = p[1];
        cfg.SecondaryAccentHex = p[2];
        cfg.TextHex = p[3];
        LoadFromSettings();
        RenderLocalPreview();
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
    }

    private void PushToLcd_Click(object sender, RoutedEventArgs e)
    {
        App.Engine.SaveSettings();
        App.Engine.ApplyKrakenLcdSettings();
        RenderLocalPreview();
    }
}
