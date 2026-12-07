using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Vigie;

/// <summary>Graphique en anneau (camembert évidé), avec un texte au centre.</summary>
public sealed class Donut : FrameworkElement
{
    IReadOnlyList<(double Value, Brush Brush)> _segments = Array.Empty<(double, Brush)>();
    string _center = "", _sub = "";

    public void Set(IReadOnlyList<(double Value, Brush Brush)> segments, string center, string sub)
    {
        _segments = segments; _center = center; _sub = sub;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double outer = size / 2, inner = outer * 0.62;
        double total = _segments.Sum(s => s.Value), angle = -90;
        foreach (var (value, brush) in _segments)
        {
            if (total <= 0 || value <= 0) continue;
            double sweep = Math.Min(359.99, value / total * 360);
            dc.DrawGeometry(brush, null, Arc(c, inner, outer, angle, sweep));
            angle += sweep;
        }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var primary = (Brush)Application.Current.FindResource("TextFillColorPrimaryBrush");
        var secondary = (Brush)Application.Current.FindResource("TextFillColorSecondaryBrush");
        var big = new FormattedText(_center, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 26, primary, dpi);
        var small = new FormattedText(_sub, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, secondary, dpi);
        dc.DrawText(big, new Point(c.X - big.Width / 2, c.Y - big.Height / 2 - 8));
        dc.DrawText(small, new Point(c.X - small.Width / 2, c.Y + big.Height / 2 - 8));
    }

    static Geometry Arc(Point c, double r1, double r2, double start, double sweep)
    {
        Point P(double r, double a) => new(c.X + r * Math.Cos(a * Math.PI / 180), c.Y + r * Math.Sin(a * Math.PI / 180));
        bool large = sweep > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(r2, start), true, true);
            ctx.ArcTo(P(r2, start + sweep), new Size(r2, r2), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(P(r1, start + sweep), true, false);
            ctx.ArcTo(P(r1, start), new Size(r1, r1), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}
