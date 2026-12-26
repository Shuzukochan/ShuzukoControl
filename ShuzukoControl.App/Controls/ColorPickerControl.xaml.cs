using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShuzukoControl.Core.Models;
using WpfColor = System.Windows.Media.Color;

namespace ShuzukoControl.App.Controls;

public partial class ColorPickerControl : System.Windows.Controls.UserControl
{
    private double _hue = 330; // 0..360
    private double _sat = 0.7; // 0..1
    private double _val = 0.92; // 0..1
    private bool _draggingSv;
    private bool _draggingHue;
    private bool _suppressHex;

    public event Action<string>? ColorChanged;
    public event Action<string>? ColorCommitted;

    public string SelectedHex => FormatHex(HsvToRgb(_hue, _sat, _val));

    public ColorPickerControl()
    {
        InitializeComponent();
        UpdateVisuals(updateHexBox: true);
    }

    public void SetHex(string hex)
    {
        var (r, g, b) = RgbZoneConfig.ParseHex(hex);
        (_hue, _sat, _val) = RgbToHsv(r, g, b);
        UpdateVisuals(updateHexBox: true);
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisuals(updateHexBox: false);

    private void SvSurface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = true;
        SvSurface.CaptureMouse();
        UpdateSvFromPoint(e.GetPosition(SvSurface));
    }

    private void SvSurface_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_draggingSv) UpdateSvFromPoint(e.GetPosition(SvSurface));
    }

    private void SvSurface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSv) return;
        _draggingSv = false;
        SvSurface.ReleaseMouseCapture();
        ColorCommitted?.Invoke(SelectedHex);
    }

    private void HueBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingHue = true;
        HueBar.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(HueBar));
    }

    private void HueBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_draggingHue) UpdateHueFromPoint(e.GetPosition(HueBar));
    }

    private void HueBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingHue) return;
        _draggingHue = false;
        HueBar.ReleaseMouseCapture();
        ColorCommitted?.Invoke(SelectedHex);
    }

    private void UpdateSvFromPoint(System.Windows.Point pt)
    {
        double w = Math.Max(1, SvSurface.ActualWidth);
        double h = Math.Max(1, SvSurface.ActualHeight);
        _sat = Math.Clamp(pt.X / w, 0, 1);
        _val = 1.0 - Math.Clamp(pt.Y / h, 0, 1);
        UpdateVisuals(updateHexBox: true);
        ColorChanged?.Invoke(SelectedHex);
    }

    private void UpdateHueFromPoint(System.Windows.Point pt)
    {
        double w = Math.Max(1, HueBar.ActualWidth);
        _hue = Math.Clamp(pt.X / w, 0, 0.9999) * 360.0;
        UpdateVisuals(updateHexBox: true);
        ColorChanged?.Invoke(SelectedHex);
    }

    private void HexInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressHex) return;
        string txt = HexInputBox.Text.Trim().TrimStart('#');
        if (txt.Length != 6) return;
        try
        {
            byte r = Convert.ToByte(txt[0..2], 16);
            byte g = Convert.ToByte(txt[2..4], 16);
            byte b = Convert.ToByte(txt[4..6], 16);
            (_hue, _sat, _val) = RgbToHsv(r, g, b);
            UpdateVisuals(updateHexBox: false);
            ColorChanged?.Invoke(SelectedHex);
            ColorCommitted?.Invoke(SelectedHex);
        }
        catch { }
    }

    private void UpdateVisuals(bool updateHexBox)
    {
        var pureHue = HsvToRgb(_hue, 1, 1);
        SvSurface.Background = new SolidColorBrush(WpfColor.FromRgb(pureHue.r, pureHue.g, pureHue.b));

        var current = HsvToRgb(_hue, _sat, _val);
        string hex = FormatHex(current);
        PreviewSwatch.Background = new SolidColorBrush(WpfColor.FromRgb(current.r, current.g, current.b));
        RgbReadoutText.Text = $"RGB({current.r}, {current.g}, {current.b})";

        if (updateHexBox)
        {
            _suppressHex = true;
            HexInputBox.Text = hex;
            _suppressHex = false;
        }

        if (SvSurface.ActualWidth > 0 && SvSurface.ActualHeight > 0)
        {
            Canvas.SetLeft(SvThumb, _sat * SvSurface.ActualWidth - 9);
            Canvas.SetTop(SvThumb, (1.0 - _val) * SvSurface.ActualHeight - 9);
        }

        if (HueBar.ActualWidth > 0)
        {
            Canvas.SetLeft(HueThumb, Math.Clamp(_hue / 360.0 * HueBar.ActualWidth - 6, 0, HueBar.ActualWidth - 12));
        }
    }

    private static string FormatHex((byte r, byte g, byte b) c) => $"#{c.r:X2}{c.g:X2}{c.b:X2}";

    private static (byte r, byte g, byte b) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }
        return (
            (byte)Math.Clamp(Math.Round((r1 + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255), 0, 255)
        );
    }

    private static (double h, double s, double v) RgbToHsv(byte r, byte g, byte b)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double d = max - min;
        double h = 0;
        if (d > 0.0001)
        {
            if (max == rd) h = 60 * (((gd - bd) / d) % 6);
            else if (max == gd) h = 60 * (((bd - rd) / d) + 2);
            else h = 60 * (((rd - gd) / d) + 4);
            if (h < 0) h += 360;
        }
        double s = max <= 0.0001 ? 0 : d / max;
        return (h, s, max);
    }
}
