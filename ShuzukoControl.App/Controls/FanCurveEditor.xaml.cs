using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShuzukoControl.Core.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfPoint = System.Windows.Point;
using WpfColor = System.Windows.Media.Color;

namespace ShuzukoControl.App.Controls;

public partial class FanCurveEditor : System.Windows.Controls.UserControl
{
    private const double MinTemp = 20;
    private const double MaxTemp = 95;
    private const double PadLeft = 36;
    private const double PadRight = 16;
    private const double PadTop = 20;
    private const double PadBottom = 26;

    private List<CurvePoint> _points = new();
    private int _dragIndex = -1;
    private float _currentTemp = 40;
    private int _minDuty = 0;

    public event Action? CurveChanged;

    public FanCurveEditor()
    {
        InitializeComponent();
    }

    public void SetCurve(List<CurvePoint> points, int minDuty, float currentTemp)
    {
        _points = points;
        _minDuty = minDuty;
        _currentTemp = currentTemp;
        Redraw();
    }

    public void UpdateCurrentTemp(float currentTemp)
    {
        _currentTemp = currentTemp;
        Redraw();
    }

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private WpfPoint ToScreen(double temp, double duty)
    {
        double w = Math.Max(10, PlotCanvas.ActualWidth - PadLeft - PadRight);
        double h = Math.Max(10, PlotCanvas.ActualHeight - PadTop - PadBottom);
        double x = PadLeft + (Math.Clamp(temp, MinTemp, MaxTemp) - MinTemp) / (MaxTemp - MinTemp) * w;
        double y = PadTop + (1.0 - Math.Clamp(duty, 0, 100) / 100.0) * h;
        return new WpfPoint(x, y);
    }

    private (float temp, float duty) FromScreen(WpfPoint pt)
    {
        double w = Math.Max(10, PlotCanvas.ActualWidth - PadLeft - PadRight);
        double h = Math.Max(10, PlotCanvas.ActualHeight - PadTop - PadBottom);
        double t = MinTemp + Math.Clamp((pt.X - PadLeft) / w, 0, 1) * (MaxTemp - MinTemp);
        double d = (1.0 - Math.Clamp((pt.Y - PadTop) / h, 0, 1)) * 100.0;
        return ((float)Math.Round(t), (float)Math.Clamp(Math.Round(d), _minDuty, 100));
    }

    private void Redraw()
    {
        PlotCanvas.Children.Clear();
        double w = PlotCanvas.ActualWidth;
        double h = PlotCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        var gridBrush = TryFindResource("BorderSubtleBrush") as WpfBrush ?? WpfBrushes.Gray;
        var mutedBrush = TryFindResource("TextMutedBrush") as WpfBrush ?? WpfBrushes.Gray;
        var accentBrush = TryFindResource("AccentPrimaryBrush") as WpfBrush ?? WpfBrushes.MediumPurple;
        var secBrush = TryFindResource("AccentSecondaryBrush") as WpfBrush ?? WpfBrushes.Cyan;

        // Horizontal grid (0%, 25%, 50%, 75%, 100%)
        for (int pct = 0; pct <= 100; pct += 25)
        {
            var p1 = ToScreen(MinTemp, pct);
            var p2 = ToScreen(MaxTemp, pct);
            PlotCanvas.Children.Add(new Line
            {
                X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }, Opacity = 0.65
            });
            var lbl = new TextBlock { Text = $"{pct}%", FontSize = 10, Foreground = mutedBrush };
            Canvas.SetLeft(lbl, 2);
            Canvas.SetTop(lbl, p1.Y - 7);
            PlotCanvas.Children.Add(lbl);
        }

        // Vertical grid (30..90°C)
        for (int t = 30; t <= 90; t += 15)
        {
            var p1 = ToScreen(t, 0);
            var p2 = ToScreen(t, 100);
            PlotCanvas.Children.Add(new Line
            {
                X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y,
                Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }, Opacity = 0.5
            });
            var lbl = new TextBlock { Text = $"{t}°", FontSize = 10, Foreground = mutedBrush };
            Canvas.SetLeft(lbl, p1.X - 10);
            Canvas.SetTop(lbl, p1.Y + 5);
            PlotCanvas.Children.Add(lbl);
        }

        // Current temperature vertical marker
        if (_currentTemp >= MinTemp && _currentTemp <= MaxTemp)
        {
            var tp1 = ToScreen(_currentTemp, 0);
            var tp2 = ToScreen(_currentTemp, 100);
            PlotCanvas.Children.Add(new Line
            {
                X1 = tp1.X, Y1 = tp1.Y, X2 = tp2.X, Y2 = tp2.Y,
                Stroke = secBrush, StrokeThickness = 2, Opacity = 0.75
            });
        }

        if (_points.Count == 0) return;

        var sorted = _points.OrderBy(p => p.TempC).ToList();
        var poly = new Polyline
        {
            Stroke = accentBrush,
            StrokeThickness = 3,
            StrokeLineJoin = PenLineJoin.Round
        };

        // Extend flat from MinTemp to first point and last point to MaxTemp
        poly.Points.Add(ToScreen(MinTemp, sorted[0].DutyPercent));
        foreach (var pt in sorted)
            poly.Points.Add(ToScreen(pt.TempC, pt.DutyPercent));
        poly.Points.Add(ToScreen(MaxTemp, sorted[^1].DutyPercent));

        // Shaded fill under curve
        var area = new Polygon { Fill = accentBrush, Opacity = 0.14 };
        foreach (var sp in poly.Points) area.Points.Add(sp);
        area.Points.Add(ToScreen(MaxTemp, 0));
        area.Points.Add(ToScreen(MinTemp, 0));
        PlotCanvas.Children.Add(area);
        PlotCanvas.Children.Add(poly);

        // Draggable nodes
        for (int i = 0; i < _points.Count; i++)
        {
            int idx = i;
            var sp = ToScreen(_points[i].TempC, _points[i].DutyPercent);
            var dot = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = WpfBrushes.White,
                Stroke = accentBrush,
                StrokeThickness = 3,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"{_points[i].TempC:0}°C → {_points[i].DutyPercent:0}%"
            };
            dot.MouseLeftButtonDown += (_, e) =>
            {
                _dragIndex = idx;
                PlotCanvas.CaptureMouse();
                e.Handled = true;
            };
            Canvas.SetLeft(dot, sp.X - 7);
            Canvas.SetTop(dot, sp.Y - 7);
            PlotCanvas.Children.Add(dot);
        }
    }

    private void PlotCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragIndex < 0 || _dragIndex >= _points.Count) return;
        var (temp, duty) = FromScreen(e.GetPosition(PlotCanvas));
        _points[_dragIndex].TempC = temp;
        _points[_dragIndex].DutyPercent = duty;
        HintText.Text = $"Point: {temp:0}°C → {duty:0}%";
        Redraw();
    }

    private void PlotCanvas_MouseLeftButtonUp(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            PlotCanvas.ReleaseMouseCapture();
            _points.Sort((a, b) => a.TempC.CompareTo(b.TempC));
            Redraw();
            CurveChanged?.Invoke();
        }
    }
}
