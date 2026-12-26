using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace ShuzukoControl.App.Controls;

public partial class CircularGauge : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.Register(nameof(AccentBrush), typeof(WpfBrush), typeof(CircularGauge),
            new PropertyMetadata(WpfBrushes.MediumPurple));

    public WpfBrush AccentBrush
    {
        get => (WpfBrush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public CircularGauge()
    {
        InitializeComponent();
        UpdateGauge("CPU", 0, 100, "--", "--");
    }

    public void UpdateGauge(string label, double value, double max, string formattedValue, string subtitle)
    {
        LabelText.Text = label;
        ValueText.Text = formattedValue;
        SubText.Text = subtitle;

        double pct = Math.Clamp(value / Math.Max(1, max), 0.01, 0.999);
        double angle = pct * 360.0;
        double cx = 74, cy = 74, r = 61;

        double startRad = -Math.PI / 2;
        double endRad = startRad + angle * Math.PI / 180.0;

        var startPt = new WpfPoint(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
        var endPt = new WpfPoint(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = startPt, IsClosed = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = endPt,
            Size = new WpfSize(r, r),
            IsLargeArc = angle > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        ArcPath.Data = geom;
    }
}
