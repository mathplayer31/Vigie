using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Vigie;

/// <summary>Courbe température vers vitesse, points déplaçables à la souris.</summary>
public sealed class CurveEditor : FrameworkElement
{
    const double TMin = 20, TMax = 100, Pad = 28;

    public static readonly DependencyProperty ConfigProperty = DependencyProperty.Register(nameof(Config), typeof(object), typeof(CurveEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(nameof(Current), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MinPercentProperty = DependencyProperty.Register(nameof(MinPercent), typeof(double), typeof(CurveEditor),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Une FanCurve (typée object pour rester bindable depuis le XAML).</summary>
    public object? Config { get => GetValue(ConfigProperty); set => SetValue(ConfigProperty, value); }
    /// <summary>Température actuelle, affichée en trait vertical.</summary>
    public double Current { get => (double)GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }
    /// <summary>Vitesse minimale autorisée (ex. 30 % sur les GPU NVIDIA).</summary>
    public double MinPercent { get => (double)GetValue(MinPercentProperty); set => SetValue(MinPercentProperty, value); }

    public event Action? Changed;

    int _drag = -1;
    double[][]? Points => (Config as FanCurve)?.Points;

    static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF)));
    static readonly Brush Text = Frozen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)));
    static readonly Pen Grid = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(25, 255, 255, 255)), 1));
    static readonly Pen Line = Frozen(new Pen(Accent, 2));
    static readonly Pen Now = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), 1.5) { DashStyle = DashStyles.Dash });
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public CurveEditor()
    {
        MinHeight = 160;
        Cursor = Cursors.Hand;
    }

    Rect Area => new(Pad, 8, Math.Max(1, ActualWidth - Pad - 8), Math.Max(1, ActualHeight - Pad - 8));
    Point ToScreen(double t, double p) { var a = Area; return new(a.X + (t - TMin) / (TMax - TMin) * a.Width, a.Bottom - p / 100 * a.Height); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // capte la souris partout
        var a = Area;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Label(string s) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Text, dpi);
        for (int p = 0; p <= 100; p += 25)
        {
            var y = ToScreen(TMin, p).Y;
            dc.DrawLine(Grid, new Point(a.X, y), new Point(a.Right, y));
            dc.DrawText(Label($"{p}%"), new Point(0, y - 7));
        }
        for (int t = 20; t <= 100; t += 20)
        {
            var x = ToScreen(t, 0).X;
            dc.DrawLine(Grid, new Point(x, a.Y), new Point(x, a.Bottom));
            dc.DrawText(Label($"{t}°C"), new Point(x - 12, a.Bottom + 6));
        }
        if (MinPercent > 0)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(20, 255, 0, 0)), null, new Rect(ToScreen(TMin, MinPercent), ToScreen(TMax, 0)));

        if (Points is not { } pts) return;
        if (!double.IsNaN(Current))
        {
            var x = ToScreen(Math.Clamp(Current, TMin, TMax), 0).X;
            dc.DrawLine(Now, new Point(x, a.Y), new Point(x, a.Bottom));
        }
        var prev = ToScreen(TMin, pts[0][1]);
        foreach (var p in pts.Append(new[] { TMax, pts[^1][1] }))
        {
            var s = ToScreen(p[0], p[1]);
            dc.DrawLine(Line, prev, s);
            prev = s;
        }
        foreach (var p in pts) dc.DrawEllipse(Accent, null, ToScreen(p[0], p[1]), 5, 5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Points is not { } pts) return;
        var m = e.GetPosition(this);
        double best = 14;
        for (int i = 0; i < pts.Length; i++)
        {
            var d = (ToScreen(pts[i][0], pts[i][1]) - m).Length;
            if (d < best) { best = d; _drag = i; }
        }
        if (_drag >= 0) CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag < 0 || Points is not { } pts) return;
        var m = e.GetPosition(this);
        var a = Area;
        double t = TMin + (m.X - a.X) / a.Width * (TMax - TMin);
        double p = (a.Bottom - m.Y) / a.Height * 100;
        // Les points restent ordonnés en température et au-dessus du minimum autorisé
        double lo = _drag > 0 ? pts[_drag - 1][0] + 1 : TMin;
        double hi = _drag < pts.Length - 1 ? pts[_drag + 1][0] - 1 : TMax;
        pts[_drag][0] = Math.Round(Math.Clamp(t, lo, hi));
        pts[_drag][1] = Math.Round(Math.Clamp(p, MinPercent, 100));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        ReleaseMouseCapture();
        Changed?.Invoke();
    }
}
