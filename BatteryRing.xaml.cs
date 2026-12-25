using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Snowland;

public partial class BatteryRing : UserControl
{
    int _lastPercent = -1;

    public BatteryRing()
    {
        InitializeComponent();
        TrackArc.Data = BuildArcGeometry(20, 20, 15.5, -210, 240);
        SetPercent(100);
    }

    public void SetPercent(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        if (clamped == _lastPercent) return;
        _lastPercent = clamped;

        PercentText.Text = $"{clamped}%";

        double sweep = 240.0 * (clamped / 100.0);
        FillArc.Data = sweep > 0.5 ? BuildArcGeometry(20, 20, 15.5, -210, sweep) : Geometry.Empty;
    }

    public void SetAccentColor(Color color)
    {
        FillArc.Stroke = new SolidColorBrush(color);
    }

    static Geometry BuildArcGeometry(double cx, double cy, double r, double startAngleDeg, double sweepAngleDeg)
    {
        double startRad = startAngleDeg * Math.PI / 180.0;
        double endRad = (startAngleDeg + sweepAngleDeg) * Math.PI / 180.0;

        var start = new Point(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
        var end = new Point(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweepAngleDeg > 180.0,
        });

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }
}