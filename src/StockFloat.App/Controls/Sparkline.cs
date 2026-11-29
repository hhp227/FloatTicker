using System.Windows;
using System.Windows.Media;
using StockFloat.Domain.Models;

namespace StockFloat.App.Controls;

/// <summary>
/// Lightweight intraday line chart (US8): price path, optional gradient fill and a dashed previous-close baseline.
/// Draws directly in OnRender — no per-point visuals — so updates stay cheap (constitution III).
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<PricePoint>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineProperty = DependencyProperty.Register(
        nameof(Baseline), typeof(decimal?), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(1.25, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFillProperty = DependencyProperty.Register(
        nameof(ShowFill), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBaselineProperty = DependencyProperty.Register(
        nameof(ShowBaseline), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen BaselinePen = CreateBaselinePen();

    public IReadOnlyList<PricePoint>? Points
    {
        get => (IReadOnlyList<PricePoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public decimal? Baseline
    {
        get => (decimal?)GetValue(BaselineProperty);
        set => SetValue(BaselineProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public bool ShowFill
    {
        get => (bool)GetValue(ShowFillProperty);
        set => SetValue(ShowFillProperty, value);
    }

    public bool ShowBaseline
    {
        get => (bool)GetValue(ShowBaselineProperty);
        set => SetValue(ShowBaselineProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var points = Points;
        var w = ActualWidth;
        var h = ActualHeight;
        if (points is not { Count: >= 2 } || w < 4 || h < 4)
        {
            return;
        }

        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var p in points)
        {
            var v = (double)p.Price;
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }

        double? baseline = Baseline is { } b && b > 0m ? (double)b : null;
        if (baseline is { } bl && ShowBaseline)
        {
            min = Math.Min(min, bl);
            max = Math.Max(max, bl);
        }

        var pad = StrokeThickness;
        var range = max - min;
        if (range <= 0)
        {
            range = Math.Max(Math.Abs(max) * 0.001, 0.01);
            min -= range / 2;
        }

        // Time on X so gaps (e.g. app was closed) are not hidden.
        var t0 = points[0].Time.ToUnixTimeSeconds();
        var span = Math.Max(1, points[^1].Time.ToUnixTimeSeconds() - t0);
        double X(PricePoint p) => (p.Time.ToUnixTimeSeconds() - t0) / (double)span * w;
        double Y(double v) => pad + ((1 - ((v - min) / range)) * (h - (2 * pad)));

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(X(points[0]), Y((double)points[0].Price)), isFilled: false, isClosed: false);
            for (var i = 1; i < points.Count; i++)
            {
                ctx.LineTo(new Point(X(points[i]), Y((double)points[i].Price)), isStroked: true, isSmoothJoin: true);
            }
        }

        line.Freeze();

        if (ShowFill && Stroke is SolidColorBrush solid)
        {
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(X(points[0]), h), isFilled: true, isClosed: true);
                foreach (var p in points)
                {
                    ctx.LineTo(new Point(X(p), Y((double)p.Price)), isStroked: false, isSmoothJoin: false);
                }

                ctx.LineTo(new Point(X(points[^1]), h), isStroked: false, isSmoothJoin: false);
            }

            area.Freeze();
            var c = solid.Color;
            var fill = new LinearGradientBrush(Color.FromArgb(0x55, c.R, c.G, c.B), Color.FromArgb(0x00, c.R, c.G, c.B), 90);
            fill.Freeze();
            drawingContext.DrawGeometry(fill, null, area);
        }

        if (baseline is { } y0 && ShowBaseline)
        {
            var yy = Math.Round(Y(y0)) + 0.5;
            drawingContext.DrawLine(BaselinePen, new Point(0, yy), new Point(w, yy));
        }

        var pen = new Pen(Stroke, StrokeThickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        drawingContext.DrawGeometry(null, pen, line);
    }

    private static Pen CreateBaselinePen()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0x8E, 0x8E, 0x93)), 1) { DashStyle = new DashStyle([2, 3], 0) };
        pen.Freeze();
        return pen;
    }
}
