using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Vigie;

/// <summary>Graphique défilant de 60 points. Chaque nouveau point glisse en 1 s au lieu de sauter.</summary>
public sealed class Chart : FrameworkElement
{
    const int Count = 60;
    readonly double[] _values = new double[Count + 1];

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Chart),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShiftProperty = DependencyProperty.Register(nameof(Shift), typeof(double), typeof(Chart),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    double Shift { get => (double)GetValue(ShiftProperty); set => SetValue(ShiftProperty, value); }

    /// <summary>Échelle fixe (ex. 100 pour des %), ou 0 pour s'adapter au maximum visible.</summary>
    public double Max { get; set; } = 100;
    public bool ShowGrid { get; set; } = true;

    static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1));
    static readonly Brush Back = Freeze(new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)));

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public void Push(double v)
    {
        Array.Copy(_values, 1, _values, 0, Count);
        _values[Count] = double.IsFinite(v) ? Math.Max(0, v) : 0;
        if (!IsVisible) return; // pas d'animation hors écran
        BeginAnimation(ShiftProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(950)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 4, 4));
        dc.DrawRectangle(Back, null, new Rect(0, 0, w, h));
        if (ShowGrid)
            for (int i = 1; i < 4; i++) dc.DrawLine(GridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));

        double max = Max > 0 ? Max : Math.Max(1, _values.Max() * 1.15);
        double step = w / (Count - 1);
        double x0 = Shift * step - step; // le point le plus ancien sort par la gauche pendant l'animation
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(x0, h), true, true);
            for (int i = 0; i <= Count; i++)
                g.LineTo(new Point(x0 + i * step, h - Math.Min(1, _values[i] / max) * (h - 2)), true, true);
            g.LineTo(new Point(x0 + Count * step, h), false, false);
        }
        geo.Freeze();

        var color = (Stroke as SolidColorBrush)?.Color ?? Colors.DeepSkyBlue;
        var fill = new LinearGradientBrush(Color.FromArgb(110, color.R, color.G, color.B), Color.FromArgb(10, color.R, color.G, color.B), 90);
        fill.Freeze();
        dc.DrawGeometry(fill, new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round }, geo);
        dc.Pop();
    }
}
