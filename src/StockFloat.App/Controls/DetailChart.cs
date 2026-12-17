using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using StockFloat.App.ViewModels;
using StockFloat.Domain.Models;

namespace StockFloat.App.Controls;

/// <summary>An overlay line aligned with the chart's points (e.g. a moving average); null values leave gaps.</summary>
/// <param name="ColorIndex">Picks ChartLine1Brush, ChartLine2Brush, … from the theme.</param>
public sealed record ChartLine(string Label, IReadOnlyList<decimal?> Values, int ColorIndex);

/// <summary>
/// Full-size intraday chart for the detail popup: price grid with right-hand labels, time axis in market time,
/// area fill, dashed previous-close baseline, solid average-cost line and a hover crosshair that reads out time, price and change vs. the
/// baseline. Draws in OnRender like <see cref="Sparkline"/> so live updates stay cheap.
/// </summary>
public sealed class DetailChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<PricePoint>), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineProperty = DependencyProperty.Register(
        nameof(Baseline), typeof(decimal?), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(DetailChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TimeZoneProperty = DependencyProperty.Register(
        nameof(TimeZone), typeof(TimeZoneInfo), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AverageCostProperty = DependencyProperty.Register(
        nameof(AverageCost), typeof(decimal?), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Volume bars in a band under the price line (only when the points carry volume).</summary>
    public static readonly DependencyProperty ShowVolumeProperty = DependencyProperty.Register(
        nameof(ShowVolume), typeof(bool), typeof(DetailChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VolumeLabelProperty = DependencyProperty.Register(
        nameof(VolumeLabel), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata("Vol", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Overlay lines such as moving averages, aligned with <see cref="Points"/>.</summary>
    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<ChartLine>), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Per point: true when it lies outside regular trading hours (shaded); null draws no shading.</summary>
    public static readonly DependencyProperty ExtendedHoursProperty = DependencyProperty.Register(
        nameof(ExtendedHours), typeof(IReadOnlyList<bool>), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Decimals for price tags and hover labels (0 for Korean won).</summary>
    public static readonly DependencyProperty PriceDecimalsProperty = DependencyProperty.Register(
        nameof(PriceDecimals), typeof(int), typeof(DetailChart),
        new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AverageCostLabelProperty = DependencyProperty.Register(
        nameof(AverageCostLabel), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata("Avg", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EvenSpacingProperty = DependencyProperty.Register(
        nameof(EvenSpacing), typeof(bool), typeof(DetailChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HoverTimeFormatProperty = DependencyProperty.Register(
        nameof(HoverTimeFormat), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata("HH:mm", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowExtremesProperty = DependencyProperty.Register(
        nameof(ShowExtremes), typeof(bool), typeof(DetailChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighLabelProperty = DependencyProperty.Register(
        nameof(HighLabel), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata("High", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowLabelProperty = DependencyProperty.Register(
        nameof(LowLabel), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata("Low", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Candlesticks instead of the price line (detailed view only).</summary>
    public static readonly DependencyProperty CandlesProperty = DependencyProperty.Register(
        nameof(Candles), typeof(bool), typeof(DetailChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Simple view (toss-style): no axes, grid or overlays; dotted reference lines and a haloed live marker.</summary>
    public static readonly DependencyProperty SimpleProperty = DependencyProperty.Register(
        nameof(Simple), typeof(bool), typeof(DetailChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnSimpleChanged));

    /// <summary>Start of the time span the simple view's x axis covers (e.g. the session open); null fits the points.</summary>
    public static readonly DependencyProperty DomainStartProperty = DependencyProperty.Register(
        nameof(DomainStart), typeof(DateTimeOffset?), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DomainEndProperty = DependencyProperty.Register(
        nameof(DomainEnd), typeof(DateTimeOffset?), typeof(DetailChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Currency sign before prices in the simple view's high/low captions ("$", "₩").</summary>
    public static readonly DependencyProperty PricePrefixProperty = DependencyProperty.Register(
        nameof(PricePrefix), typeof(string), typeof(DetailChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double AxisRightWidth = 58;
    private const double AxisBottomHeight = 20;
    private const double TopPad = 8;
    private const double LabelSize = 10;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Typeface LabelFace = new("Segoe UI");

    private Point? _hover;

    // Line widths and markers follow the window size: the size at the first render is 1×, a smaller window draws
    // proportionally thinner lines (a larger one thicker), within MinScale…MaxScale.
    private const double MinScale = 0.4;
    private const double MaxScale = 2;
    private Size? _referenceSize;
    private double _scale = 1;

    // Pulsing ring around the live marker; created on first use, stopped while unloaded or not in simple view.
    private AnimationClock? _pulseRadius;
    private AnimationClock? _pulseOpacity;

    public DetailChart()
    {
        // Transparent background so the whole area receives mouse moves.
        Cursor = Cursors.Cross;
        Unloaded += (_, _) => StopPulse();
    }

    public bool Candles
    {
        get => (bool)GetValue(CandlesProperty);
        set => SetValue(CandlesProperty, value);
    }

    public bool Simple
    {
        get => (bool)GetValue(SimpleProperty);
        set => SetValue(SimpleProperty, value);
    }

    public DateTimeOffset? DomainStart
    {
        get => (DateTimeOffset?)GetValue(DomainStartProperty);
        set => SetValue(DomainStartProperty, value);
    }

    public DateTimeOffset? DomainEnd
    {
        get => (DateTimeOffset?)GetValue(DomainEndProperty);
        set => SetValue(DomainEndProperty, value);
    }

    public string PricePrefix
    {
        get => (string)GetValue(PricePrefixProperty);
        set => SetValue(PricePrefixProperty, value);
    }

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

    /// <summary>Zone for time labels (market time); null shows the instant's own offset.</summary>
    public TimeZoneInfo? TimeZone
    {
        get => (TimeZoneInfo?)GetValue(TimeZoneProperty);
        set => SetValue(TimeZoneProperty, value);
    }

    /// <summary>Evenly spaced points (multi-day ranges) instead of a true time scale.</summary>
    public bool EvenSpacing
    {
        get => (bool)GetValue(EvenSpacingProperty);
        set => SetValue(EvenSpacingProperty, value);
    }

    /// <summary>Time format in the hover read-out, e.g. "HH:mm" or "yyyy-MM-dd".</summary>
    public string HoverTimeFormat
    {
        get => (string)GetValue(HoverTimeFormatProperty);
        set => SetValue(HoverTimeFormatProperty, value);
    }

    /// <summary>The user's average cost, drawn as a solid horizontal line; null hides it.</summary>
    public decimal? AverageCost
    {
        get => (decimal?)GetValue(AverageCostProperty);
        set => SetValue(AverageCostProperty, value);
    }

    public bool ShowVolume
    {
        get => (bool)GetValue(ShowVolumeProperty);
        set => SetValue(ShowVolumeProperty, value);
    }

    /// <summary>Caption for volume in the hover read-out (localized by the view).</summary>
    public string VolumeLabel
    {
        get => (string)GetValue(VolumeLabelProperty);
        set => SetValue(VolumeLabelProperty, value);
    }

    public IReadOnlyList<ChartLine>? Lines
    {
        get => (IReadOnlyList<ChartLine>?)GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    public IReadOnlyList<bool>? ExtendedHours
    {
        get => (IReadOnlyList<bool>?)GetValue(ExtendedHoursProperty);
        set => SetValue(ExtendedHoursProperty, value);
    }

    public int PriceDecimals
    {
        get => (int)GetValue(PriceDecimalsProperty);
        set => SetValue(PriceDecimalsProperty, value);
    }

    /// <summary>Short caption drawn on the average-cost line (localized by the view).</summary>
    public string AverageCostLabel
    {
        get => (string)GetValue(AverageCostLabelProperty);
        set => SetValue(AverageCostLabelProperty, value);
    }

    /// <summary>Marks the highest and lowest point of the shown range with their prices.</summary>
    public bool ShowExtremes
    {
        get => (bool)GetValue(ShowExtremesProperty);
        set => SetValue(ShowExtremesProperty, value);
    }

    /// <summary>Caption for the high marker (localized by the view).</summary>
    public string HighLabel
    {
        get => (string)GetValue(HighLabelProperty);
        set => SetValue(HighLabelProperty, value);
    }

    /// <summary>Caption for the low marker (localized by the view).</summary>
    public string LowLabel
    {
        get => (string)GetValue(LowLabelProperty);
        set => SetValue(LowLabelProperty, value);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hover = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var dc = drawingContext;
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit-testable surface
        _scale = SizeScale(w, h);

        var points = Points;
        if (Simple)
        {
            // Like the apps, the simple view keeps one line weight and marker size at every window size.
            _scale = 1;
            RenderSimple(dc, points, w, h);
            return;
        }

        var plotW = w - AxisRightWidth;
        var plotH = h - AxisBottomHeight - TopPad;
        if (points is not { Count: >= 2 } || plotW < 40 || plotH < 30)
        {
            return;
        }

        var muted = Find("MutedForegroundBrush", Brushes.Gray);
        var gridPen = new Pen(Find("SeparatorBrush", Brushes.DimGray), 1);
        gridPen.Freeze();
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // ---- value range ----
        var candles = Candles;
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var p in points)
        {
            var v = (double)p.Price;
            var withRange = candles || ShowExtremes; // candle wicks and the high/low markers reach the bar's high/low
            min = Math.Min(min, withRange ? (double)LowOf(p) : v);
            max = Math.Max(max, withRange ? (double)HighOf(p) : v);
        }

        double? baseline = Baseline is { } b && b > 0m ? (double)b : null;
        if (baseline is { } bl)
        {
            min = Math.Min(min, bl);
            max = Math.Max(max, bl);
        }

        var lines = Lines?.Where(l => l.Values.Count == points.Count).ToList() ?? [];
        foreach (var l in lines)
        {
            foreach (var v in l.Values)
            {
                if (v is { } mv)
                {
                    min = Math.Min(min, (double)mv);
                    max = Math.Max(max, (double)mv);
                }
            }
        }

        // The cost line is always kept in view, even when it is far from today's range.
        double? cost = AverageCost is { } ac && ac > 0m ? (double)ac : null;
        if (cost is { } cl)
        {
            min = Math.Min(min, cl);
            max = Math.Max(max, cl);
        }

        if (max - min <= 0)
        {
            var d = Math.Max(Math.Abs(max) * 0.001, 0.01);
            min -= d;
            max += d;
        }

        // Volume takes the bottom fifth of the plot; the price line keeps the rest.
        var hasVolume = ShowVolume && points.Any(p => p.Volume is > 0);
        var volumeH = hasVolume ? Math.Round(plotH * 0.2) : 0;

        // The moving-average legend gets its own row above the price area so it never collides with labels.
        var legendH = lines.Count > 0 ? 16 : 0;
        var priceTop = TopPad + legendH;
        var priceH = (hasVolume ? plotH - volumeH - 6 : plotH) - legendH;

        var step = NiceStep((max - min) / 4);
        var lo = Math.Floor(min / step) * step;
        var hi = Math.Ceiling(max / step) * step;
        var range = hi - lo;
        double Y(double v) => priceTop + ((1 - ((v - lo) / range)) * priceH);

        var t0 = points[0].Time.ToUnixTimeSeconds();
        var span = Math.Max(1, points[^1].Time.ToUnixTimeSeconds() - t0);
        double X(DateTimeOffset t) => (t.ToUnixTimeSeconds() - t0) / (double)span * plotW;
        var even = EvenSpacing;
        double XI(int i) => even ? i / (double)(points.Count - 1) * plotW : X(points[i].Time);

        // ---- extended-hours shading (under everything else) ----
        if (ExtendedHours is { } extended && extended.Count == points.Count)
        {
            DrawExtendedHours(dc, extended, XI, plotW, plotH);
        }

        // ---- horizontal grid + price labels ----
        var decimals = Math.Min(PriceDecimals, step >= 1 ? 0 : step >= 0.1 ? 1 : 2);
        for (var v = lo; v <= hi + (step / 2); v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(gridPen, new Point(0, y), new Point(plotW, y));
            var text = Text(v.ToString("N" + decimals, Inv), muted, dpi);
            dc.DrawText(text, new Point(plotW + 6, y - (text.Height / 2)));
        }

        // ---- time labels ----
        if (even)
        {
            DrawCalendarLabels(dc, points, XI, plotW, plotH, gridPen, muted, dpi);
        }
        else
        {
            DrawClockLabels(dc, points, X, span, plotW, plotH, gridPen, muted, dpi);
        }

        // ---- area + line ----
        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(XI(0), Y((double)points[0].Price)), false, false);
            for (var i = 1; i < points.Count; i++)
            {
                ctx.LineTo(new Point(XI(i), Y((double)points[i].Price)), true, true);
            }
        }

        line.Freeze();

        if (!candles && Stroke is SolidColorBrush solid)
        {
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(XI(0), priceTop + priceH), true, true);
                for (var i = 0; i < points.Count; i++)
                {
                    ctx.LineTo(new Point(XI(i), Y((double)points[i].Price)), false, false);
                }

                ctx.LineTo(new Point(XI(points.Count - 1), priceTop + priceH), false, false);
            }

            area.Freeze();
            var c = solid.Color;
            var fill = new LinearGradientBrush(Color.FromArgb(0x50, c.R, c.G, c.B), Color.FromArgb(0x00, c.R, c.G, c.B), 90);
            fill.Freeze();
            dc.DrawGeometry(fill, null, area);
        }

        if (hasVolume)
        {
            DrawVolume(dc, points, XI, plotW, TopPad + plotH - volumeH, volumeH);
        }

        DrawLines(dc, lines, XI, Y, dpi);

        if (baseline is { } y0)
        {
            var basePen = new Pen(muted, 1) { DashStyle = new DashStyle([3, 3], 0) };
            basePen.Freeze();
            var yy = Math.Round(Y(y0)) + 0.5;
            dc.DrawLine(basePen, new Point(0, yy), new Point(plotW, yy));
        }

        var costBrush = Find("AverageCostBrush", Brushes.LimeGreen);
        if (cost is { } yc)
        {
            var costPen = new Pen(costBrush, 1.2);
            costPen.Freeze();
            var yy = Math.Round(Y(yc)) + 0.5;
            dc.DrawLine(costPen, new Point(0, yy), new Point(plotW, yy));
            var caption = Text(AverageCostLabel, costBrush, dpi);
            var cy = yy - caption.Height - 1 < TopPad ? yy + 2 : yy - caption.Height - 1;
            dc.DrawText(caption, new Point(4, cy));
        }

        if (candles)
        {
            DrawCandles(dc, points, XI, Y, plotW);
        }
        else
        {
            var pen = new Pen(Stroke, 1.3 * _scale) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, line);
        }

        if (ShowExtremes)
        {
            DrawExtremes(dc, points, XI, Y, plotW, priceTop, priceTop + priceH, dpi);
        }

        // ---- last price tag ----
        var last = points[^1];
        if (cost is { } tc)
        {
            DrawTag(dc, Y(tc), tc.ToString(PriceFormat, Inv), costBrush, plotW, dpi);
        }

        DrawTag(dc, Y((double)last.Price), last.Price.ToString(PriceFormat, Inv), Stroke, plotW, dpi);

        // ---- hover crosshair ----
        if (_hover is { } hp && hp.X >= 0 && hp.X <= plotW)
        {
            var index = even
                ? (int)Math.Round(hp.X / plotW * (points.Count - 1))
                : Nearest(points, t0 + (long)(hp.X / plotW * span));
            var nearest = points[index];
            var px = XI(index);
            var py = Y((double)nearest.Price);
            var crossPen = new Pen(muted, 1) { DashStyle = new DashStyle([2, 2], 0) };
            crossPen.Freeze();
            dc.DrawLine(crossPen, new Point(Math.Round(px) + 0.5, TopPad), new Point(Math.Round(px) + 0.5, TopPad + plotH));
            dc.DrawLine(crossPen, new Point(0, Math.Round(py) + 0.5), new Point(plotW, Math.Round(py) + 0.5));
            dc.DrawEllipse(Stroke, new Pen(Find("CardBrush", Brushes.Black), 1.5 * _scale), new Point(px, py), 3 * _scale, 3 * _scale);

            var label = ToZone(nearest.Time).ToString(HoverTimeFormat, Inv) + "   " + nearest.Price.ToString(PriceFormat, Inv);
            if (baseline is { } bp && bp > 0)
            {
                var pct = ((double)nearest.Price - bp) / bp * 100;
                label += "   " + (pct > 0 ? "+" : string.Empty) + pct.ToString("0.00", Inv) + "%";
            }

            if (cost is { } hc)
            {
                var vsCost = ((double)nearest.Price - hc) / hc * 100;
                label += "   " + AverageCostLabel + " " + (vsCost > 0 ? "+" : string.Empty) + vsCost.ToString("0.00", Inv) + "%";
            }

            if (hasVolume && nearest.Volume is { } hv)
            {
                label += "   " + VolumeLabel + " " + QuoteFormatter.Volume(hv);
            }

            var text = Text(label, Find("ForegroundBrush", Brushes.White), dpi, 11);
            var boxW = text.Width + 14;
            var boxH = text.Height + 8;
            var bx = Math.Clamp(px - (boxW / 2), 0, plotW - boxW);
            var by = py - boxH - 10 < TopPad ? py + 10 : py - boxH - 10;
            dc.DrawRoundedRectangle(Find("PillBackgroundBrush", Brushes.Black), new Pen(Find("WindowBorderBrush", Brushes.Gray), 1),
                new Rect(bx, by, boxW, boxH), 6, 6);
            dc.DrawText(text, new Point(bx + 7, by + 4));
        }
    }

    /// <summary>
    /// Simple view, after the toss / kakaopay "simple" chart: only the price line, dotted previous-close and
    /// average-cost lines, high/low captions and a haloed live marker. With <see cref="DomainStart"/>/<see cref="DomainEnd"/>
    /// (1D: the whole session) the x axis is fixed, so the line starts at the left and grows to the right during the day.
    /// </summary>
    private void RenderSimple(DrawingContext dc, IReadOnlyList<PricePoint>? points, double w, double h)
    {
        const double LeftPad = 6;
        const double RightPad = 18; // room for the marker's halo at the right edge
        const double CaptionH = 18; // high caption above, low caption below the line
        var plotW = w - LeftPad - RightPad;
        var top = CaptionH + 4;
        var bottom = h - CaptionH - 4;
        if (points is not { Count: >= 1 } || plotW < 40 || bottom - top < 30)
        {
            StopPulse();
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var muted = Find("MutedForegroundBrush", Brushes.Gray);

        // ---- value range (no rounding to grid steps: the line uses the full height) ----
        var min = double.MaxValue;
        var max = double.MinValue;
        var extremes = ShowExtremes; // the high/low markers sit at the minute's high/low, which may lie past the closes
        foreach (var p in points)
        {
            min = Math.Min(min, (double)(extremes ? LowOf(p) : p.Price));
            max = Math.Max(max, (double)(extremes ? HighOf(p) : p.Price));
        }

        double? baseline = Baseline is { } b && b > 0m ? (double)b : null;
        double? cost = AverageCost is { } ac && ac > 0m ? (double)ac : null;
        foreach (var v in new[] { baseline, cost })
        {
            if (v is { } r)
            {
                min = Math.Min(min, r);
                max = Math.Max(max, r);
            }
        }

        if (max - min <= 0)
        {
            var d = Math.Max(Math.Abs(max) * 0.001, 0.01);
            min -= d;
            max += d;
        }

        double Y(double v) => top + ((1 - ((v - min) / (max - min))) * (bottom - top));

        // ---- time axis: the given domain (fixed session), else the points' own span ----
        // frac(i): the point's position along the axis, 0…1, independent of the window size.
        Func<int, double> frac;
        Func<double, int> indexAt;
        if (DomainStart is { } ds && DomainEnd is { } de && de > ds)
        {
            var d0 = ds.ToUnixTimeSeconds();
            var dSpan = (double)Math.Max(1, de.ToUnixTimeSeconds() - d0);
            frac = i => Math.Clamp((points[i].Time.ToUnixTimeSeconds() - d0) / dSpan, 0, 1);
            indexAt = x => Nearest(points, d0 + (long)((x - LeftPad) / plotW * dSpan));
        }
        else if (points.Count == 1)
        {
            frac = _ => 0;
            indexAt = _ => 0;
        }
        else if (EvenSpacing)
        {
            frac = i => i / (double)(points.Count - 1);
            indexAt = x => (int)Math.Clamp(Math.Round((x - LeftPad) / plotW * (points.Count - 1)), 0, points.Count - 1);
        }
        else
        {
            var t0 = points[0].Time.ToUnixTimeSeconds();
            var span = (double)Math.Max(1, points[^1].Time.ToUnixTimeSeconds() - t0);
            frac = i => (points[i].Time.ToUnixTimeSeconds() - t0) / span;
            indexAt = x => Nearest(points, t0 + (long)((x - LeftPad) / plotW * span));
        }

        Func<int, double> xi = i => LeftPad + (frac(i) * plotW);

        // ---- dotted reference lines ----
        if (baseline is { } y0)
        {
            var basePen = new Pen(muted, 1) { DashStyle = new DashStyle([1, 3], 0), DashCap = PenLineCap.Round };
            basePen.Freeze();
            var yy = Math.Round(Y(y0)) + 0.5;
            dc.DrawLine(basePen, new Point(LeftPad, yy), new Point(w - RightPad, yy));
        }

        if (cost is { } yc)
        {
            var costBrush = Find("AverageCostBrush", Brushes.LimeGreen);
            var caption = Text(AverageCostLabel, costBrush, dpi);
            var costPen = new Pen(costBrush, 1.2) { DashStyle = new DashStyle([1, 3], 0), DashCap = PenLineCap.Round };
            costPen.Freeze();
            var yy = Math.Round(Y(yc)) + 0.5;
            var lineEnd = w - caption.Width - 6;
            dc.DrawLine(costPen, new Point(LeftPad, yy), new Point(lineEnd, yy));
            dc.DrawText(caption, new Point(lineEnd + 4, yy - (caption.Height / 2)));
        }

        // ---- price line ----
        if (points.Count >= 2)
        {
            List<int> vertices;
            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                // Simplified like the apps' simple charts, but on fixed axis slots rather than pixels: the same vertices
                // are drawn at every window size, so resizing only stretches the line instead of reshaping it.
                vertices = SimpleLineVertices(points, frac);
                ctx.BeginFigure(new Point(xi(vertices[0]), Y((double)points[vertices[0]].Price)), false, false);
                for (var k = 1; k < vertices.Count; k++)
                {
                    var i = vertices[k];
                    ctx.LineTo(new Point(xi(i), Y((double)points[i].Price)), true, true);
                }
            }

            line.Freeze();

            // Soft wash under the line in its own colour, fading out towards the bottom (as in the apps).
            if (Stroke is SolidColorBrush { Color: var c })
            {
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new Point(xi(vertices[0]), bottom), true, true);
                    foreach (var i in vertices)
                    {
                        ctx.LineTo(new Point(xi(i), Y((double)points[i].Price)), false, true);
                    }

                    ctx.LineTo(new Point(xi(vertices[^1]), bottom), false, false);
                }

                area.Freeze();
                var wash = new LinearGradientBrush(
                    Color.FromArgb(0x38, c.R, c.G, c.B), Color.FromArgb(0x00, c.R, c.G, c.B), new Point(0, 0), new Point(0, 1))
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(0, top),
                    EndPoint = new Point(0, bottom),
                };
                wash.Freeze();
                dc.DrawGeometry(wash, null, area);
            }

            var pen = new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, line);

            if (ShowExtremes)
            {
                DrawExtremes(dc, points, xi, Y, w, 0, h, dpi, muted, PricePrefix);
            }
        }

        // ---- live marker: dot with a soft halo and a pulsing ring (as in the toss / kakaopay apps) ----
        var last = new Point(xi(points.Count - 1), Y((double)points[^1].Price));
        DrawHalo(dc, last, pulse: true);

        // ---- hover: vertical guide, haloed dot and a read-out at the top ----
        if (_hover is { } hp && hp.X >= LeftPad && hp.X <= LeftPad + plotW && points.Count >= 2)
        {
            var index = indexAt(hp.X);
            var px = xi(index);
            var py = Y((double)points[index].Price);
            var guide = new Pen(muted, 1) { DashStyle = new DashStyle([2, 2], 0) };
            guide.Freeze();
            dc.DrawLine(guide, new Point(Math.Round(px) + 0.5, top), new Point(Math.Round(px) + 0.5, bottom));
            DrawHalo(dc, new Point(px, py), pulse: false);

            var p = points[index];
            var label = ToZone(p.Time).ToString(HoverTimeFormat, Inv) + "   " + PricePrefix + p.Price.ToString(PriceFormat, Inv);
            if (baseline is { } bp)
            {
                var pct = ((double)p.Price - bp) / bp * 100;
                label += "   " + (pct > 0 ? "+" : string.Empty) + pct.ToString("0.00", Inv) + "%";
            }

            var text = Text(label, Find("ForegroundBrush", Brushes.White), dpi, 11);
            var boxW = text.Width + 14;
            var boxH = text.Height + 6;
            var bx = Math.Clamp(px - (boxW / 2), 0, Math.Max(0, w - boxW));
            dc.DrawRoundedRectangle(Find("PillBackgroundBrush", Brushes.Black), null, new Rect(bx, 0, boxW, boxH), 6, 6);
            dc.DrawText(text, new Point(bx + 7, 3));
        }
    }

    /// <summary>Number of equal slots the simple line's axis is cut into (a 6.5 h session → 2-minute steps, 1H → every minute).</summary>
    private const int SimpleLineSlots = 195;

    /// <summary>
    /// Indices of the points the simple line passes through: the last point of each of <see cref="SimpleLineSlots"/>
    /// equal slots along the axis, plus the first point, the last point and the highest and lowest close. The choice
    /// depends only on the points' axis positions, never on pixels, so the line keeps its shape when the window resizes.
    /// </summary>
    private static List<int> SimpleLineVertices(IReadOnlyList<PricePoint> points, Func<int, double> frac)
    {
        var keep = new SortedSet<int> { 0, points.Count - 1 };
        int hi = 0, lo = 0;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i].Price > points[hi].Price)
            {
                hi = i;
            }

            if (points[i].Price < points[lo].Price)
            {
                lo = i;
            }

            var slot = Math.Min(SimpleLineSlots - 1, (int)(frac(i) * SimpleLineSlots));
            var nextSlot = i + 1 < points.Count ? Math.Min(SimpleLineSlots - 1, (int)(frac(i + 1) * SimpleLineSlots)) : -1;
            if (nextSlot != slot)
            {
                keep.Add(i); // last point of its slot
            }
        }

        keep.Add(hi);
        keep.Add(lo);
        return [.. keep];
    }

    /// <summary>Marker dot in the line colour; the live one also sends out a fading ring.</summary>
    private void DrawHalo(DrawingContext dc, Point center, bool pulse)
    {
        // Scaled as a whole around its centre (pulse ring and dot) so it shrinks with the line.
        dc.PushTransform(new ScaleTransform(_scale, _scale, center.X, center.Y));
        if (pulse)
        {
            var (radius, opacity) = EnsurePulse();
            var ring = new Pen(Stroke, 1);
            ring.Freeze();
            dc.PushOpacity(1, opacity);
            dc.DrawEllipse(null, ring, center, null, 3, radius, 3, radius);
            dc.Pop();
        }

        dc.DrawEllipse(Stroke, null, center, 2.8, 2.8);
        dc.Pop();
    }

    /// <summary>Line-width factor for the current size relative to the size at the first render.</summary>
    private double SizeScale(double w, double h)
    {
        if (w <= 0 || h <= 0)
        {
            return 1;
        }

        _referenceSize ??= new Size(w, h);
        var reference = _referenceSize.Value;
        return Math.Clamp(Math.Min(w / reference.Width, h / reference.Height), MinScale, MaxScale);
    }

    private (AnimationClock Radius, AnimationClock Opacity) EnsurePulse()
    {
        if (_pulseRadius is null || _pulseOpacity is null)
        {
            var duration = new Duration(TimeSpan.FromSeconds(1.8));
            var grow = new DoubleAnimation(3, 10, duration) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            var fade = new DoubleAnimation(0.8, 0, duration) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(grow, 30); // a slow pulse needs no 60 fps
            Timeline.SetDesiredFrameRate(fade, 30);
            _pulseRadius = grow.CreateClock();
            _pulseOpacity = fade.CreateClock();
        }
        else if (_pulseRadius.CurrentState == ClockState.Stopped)
        {
            _pulseRadius.Controller!.Begin();
            _pulseOpacity.Controller!.Begin();
        }

        return (_pulseRadius, _pulseOpacity);
    }

    private void StopPulse()
    {
        _pulseRadius?.Controller?.Stop();
        _pulseOpacity?.Controller?.Stop();
    }

    private static void OnSimpleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            ((DetailChart)d).StopPulse();
        }
    }

    /// <summary>
    /// Candlesticks in the theme's up/down colours. Points closer than a few pixels are merged into one candle (open of
    /// the first, close of the last, highest high, lowest low), so a day of minute bars still gives readable candles and
    /// daily ranges get one candle per day. Without open/high/low from the source the closes alone build each candle.
    /// </summary>
    private void DrawCandles(DrawingContext dc, IReadOnlyList<PricePoint> points, Func<int, double> x, Func<double, double> y, double plotW)
    {
        var minSlot = Math.Max(3, 6 * _scale);
        var groups = new List<(int First, int Last)>();
        var start = 0;
        for (var i = 1; i <= points.Count; i++)
        {
            if (i == points.Count || x(i) - x(start) >= minSlot)
            {
                groups.Add((start, i - 1));
                start = i;
            }
        }

        var up = Find("UpBrush", Brushes.Red);
        var down = Find("DownBrush", Brushes.Blue);
        var flat = Find("FlatBrush", Brushes.Gray);
        var body = Math.Clamp(plotW / groups.Count * 0.65, 1, 14);
        decimal? previousClose = null;
        foreach (var (first, last) in groups)
        {
            var open = points[first].Open ?? previousClose ?? points[first].Price;
            var close = points[last].Price;
            var high = Math.Max(open, close);
            var low = Math.Min(open, close);
            for (var i = first; i <= last; i++)
            {
                high = Math.Max(high, points[i].High ?? points[i].Price);
                low = Math.Min(low, points[i].Low ?? points[i].Price);
            }

            previousClose = close;
            var brush = close > open ? up : close < open ? down : flat;
            var cx = Math.Round((x(first) + x(last)) / 2) + 0.5;
            var wick = new Pen(brush, 1);
            wick.Freeze();
            dc.DrawLine(wick, new Point(cx, y((double)high)), new Point(cx, y((double)low)));
            var top = y((double)Math.Max(open, close));
            var bottom = y((double)Math.Min(open, close));
            var left = Math.Clamp(cx - (body / 2), 0, Math.Max(0, plotW - body));
            dc.DrawRectangle(brush, null, new Rect(left, top, body, Math.Max(1, bottom - top)));
        }
    }

    /// <summary>Faint bands behind pre-market / after-hours points so the regular session stands out.</summary>
    private void DrawExtendedHours(DrawingContext dc, IReadOnlyList<bool> extended, Func<int, double> x, double plotW, double plotH)
    {
        var fill = Find("ExtendedHoursBrush", new SolidColorBrush(Color.FromArgb(0x14, 0x80, 0x80, 0x80)));
        var count = extended.Count;
        double Edge(int i) => i <= 0 ? 0 : i >= count ? plotW : (x(i - 1) + x(i)) / 2; // midway between neighbours
        for (var i = 0; i < count; i++)
        {
            if (!extended[i])
            {
                continue;
            }

            var start = i;
            while (i + 1 < count && extended[i + 1])
            {
                i++;
            }

            var left = Edge(start);
            var right = Edge(i + 1);
            if (right > left)
            {
                dc.DrawRectangle(fill, null, new Rect(left, TopPad, right - left, plotH));
            }
        }
    }

    /// <summary>Volume bars in the bottom band, coloured by whether the price rose or fell from the previous point.</summary>
    private void DrawVolume(DrawingContext dc, IReadOnlyList<PricePoint> points, Func<int, double> x, double plotW, double top, double height)
    {
        long maxVolume = 0;
        foreach (var p in points)
        {
            maxVolume = Math.Max(maxVolume, p.Volume ?? 0);
        }

        if (maxVolume <= 0)
        {
            return;
        }

        var up = Faded(Find("UpBrush", Brushes.Red));
        var down = Faded(Find("DownBrush", Brushes.Blue));
        var flat = Faded(Find("FlatBrush", Brushes.Gray));
        var width = Math.Clamp(plotW / points.Count * 0.7, 1, 12);
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i].Volume is not > 0 || points[i].Volume is not { } volume)
            {
                continue;
            }

            var h = Math.Max(1, volume / (double)maxVolume * height);
            var change = i == 0 ? 0 : points[i].Price.CompareTo(points[i - 1].Price);
            var brush = change > 0 ? up : change < 0 ? down : flat;
            var left = Math.Clamp(x(i) - (width / 2), 0, plotW - width);
            dc.DrawRectangle(brush, null, new Rect(left, top + height - h, width, h));
        }

        static Brush Faded(Brush brush)
        {
            if (brush is not SolidColorBrush s)
            {
                return brush;
            }

            var faded = new SolidColorBrush(Color.FromArgb(0x90, s.Color.R, s.Color.G, s.Color.B));
            faded.Freeze();
            return faded;
        }
    }

    /// <summary>Overlay lines (moving averages) plus a small legend in their colours at the top left.</summary>
    private void DrawLines(DrawingContext dc, IReadOnlyList<ChartLine> lines, Func<int, double> x, Func<double, double> y, double dpi)
    {
        var legendX = 4.0;
        foreach (var line in lines)
        {
            var brush = Find("ChartLine" + ((line.ColorIndex % 3) + 1) + "Brush", Brushes.Orange);
            var geometry = new StreamGeometry();
            var drawn = false;
            using (var ctx = geometry.Open())
            {
                var open = false;
                for (var i = 0; i < line.Values.Count; i++)
                {
                    if (line.Values[i] is not { } v)
                    {
                        open = false;
                        continue;
                    }

                    var pt = new Point(x(i), y((double)v));
                    if (!open)
                    {
                        ctx.BeginFigure(pt, false, false);
                        open = true;
                    }
                    else
                    {
                        ctx.LineTo(pt, true, true);
                        drawn = true;
                    }
                }
            }

            if (drawn)
            {
                geometry.Freeze();
                var pen = new Pen(brush, 0.8 * _scale) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                dc.DrawGeometry(null, pen, geometry);
            }

            var label = Text(line.Label, brush, dpi);
            dc.DrawText(label, new Point(legendX, TopPad));
            legendX += label.Width + 8;
        }
    }

    /// <summary>Dots on the range's high and low with a "High 123.45" / "Low 120.10" caption beside each.</summary>
    private void DrawExtremes(
        DrawingContext dc, IReadOnlyList<PricePoint> points, Func<int, double> x, Func<double, double> y,
        double plotW, double top, double bottom, double dpi, Brush? color = null, string? prefix = null)
    {
        int hiIndex = 0, loIndex = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (HighOf(points[i]) > HighOf(points[hiIndex]))
            {
                hiIndex = i;
            }

            if (LowOf(points[i]) < LowOf(points[loIndex]))
            {
                loIndex = i;
            }
        }

        if (HighOf(points[hiIndex]) == LowOf(points[loIndex]))
        {
            return;
        }

        var fg = color ?? Find("ForegroundBrush", Brushes.White);
        var ring = new Pen(Find("CardBrush", Brushes.Black), 1.5);
        ring.Freeze();
        Mark(hiIndex, HighOf(points[hiIndex]), HighLabel, above: true);
        Mark(loIndex, LowOf(points[loIndex]), LowLabel, above: false);

        void Mark(int index, decimal price, string caption, bool above)
        {
            var px = x(index);
            var py = y((double)price);
            dc.DrawEllipse(fg, ring, new Point(px, py), 2 * _scale, 2 * _scale);

            var text = Text(caption + " " + prefix + price.ToString(PriceFormat, Inv), fg, dpi);
            // Right of the dot unless that runs into the price axis; above the high, below the low, kept inside the plot.
            var tx = px + 6 + text.Width <= plotW ? px + 6 : Math.Max(0, px - 6 - text.Width);
            var ty = above ? py - text.Height - 2 : py + 2;
            ty = Math.Clamp(ty, top, bottom - text.Height);
            dc.DrawText(text, new Point(tx, ty));
        }
    }

    /// <summary>The point's high: the bar's (or observed minute's) high when known, else its price.</summary>
    private static decimal HighOf(PricePoint p) => p.High is { } h && h > p.Price ? h : p.Price;

    /// <summary>The point's low: the bar's (or observed minute's) low when known, else its price.</summary>
    private static decimal LowOf(PricePoint p) => p.Low is { } l && l > 0m && l < p.Price ? l : p.Price;

    /// <summary>Intraday axis: a label every few minutes on a true time scale.</summary>
    private void DrawClockLabels(
        DrawingContext dc, IReadOnlyList<PricePoint> points, Func<DateTimeOffset, double> x, long span,
        double plotW, double plotH, Pen gridPen, Brush muted, double dpi)
    {
        var tickMinutes = PickTimeStep(span / 60.0, plotW);
        var first = ToZone(points[0].Time);
        var end = ToZone(points[^1].Time);
        var start = new DateTimeOffset(first.Year, first.Month, first.Day, first.Hour, 0, 0, first.Offset);
        for (var t = start; t <= end; t = t.AddMinutes(tickMinutes))
        {
            if (t < first)
            {
                continue;
            }

            var gx = Math.Round(x(t)) + 0.5;
            dc.DrawLine(gridPen, new Point(gx, TopPad), new Point(gx, TopPad + plotH));
            var text = Text(t.ToString("HH:mm", Inv), muted, dpi);
            dc.DrawText(text, new Point(Math.Clamp(gx - (text.Width / 2), 0, plotW - text.Width), TopPad + plotH + 4));
        }
    }

    /// <summary>
    /// Multi-day axis (points evenly spaced, so nights and weekends leave no gaps): a label where the day, month or
    /// year changes, thinned so labels do not overlap.
    /// </summary>
    private void DrawCalendarLabels(
        DrawingContext dc, IReadOnlyList<PricePoint> points, Func<int, double> x,
        double plotW, double plotH, Pen gridPen, Brush muted, double dpi)
    {
        var days = (points[^1].Time - points[0].Time).TotalDays;
        Func<DateTimeOffset, int> unit;
        string format;
        if (days <= 45)
        {
            unit = t => (t.Year * 400) + t.DayOfYear;
            format = "MM/dd";
        }
        else if (days <= 800)
        {
            unit = t => (t.Year * 12) + t.Month;
            format = "yy/MM";
        }
        else
        {
            unit = t => t.Year;
            format = "yyyy";
        }

        var lastX = double.NegativeInfinity;
        var previous = unit(ToZone(points[0].Time));
        for (var i = 1; i < points.Count; i++)
        {
            var t = ToZone(points[i].Time);
            var key = unit(t);
            if (key == previous)
            {
                continue;
            }

            previous = key;
            var gx = Math.Round(x(i)) + 0.5;
            var text = Text(t.ToString(format, Inv), muted, dpi);
            if (gx - lastX < text.Width + 16 || gx + (text.Width / 2) > plotW)
            {
                continue;
            }

            lastX = gx;
            dc.DrawLine(gridPen, new Point(gx, TopPad), new Point(gx, TopPad + plotH));
            dc.DrawText(text, new Point(Math.Max(0, gx - (text.Width / 2)), TopPad + plotH + 4));
        }
    }

    private static int Nearest(IReadOnlyList<PricePoint> points, long unix)
    {
        // Binary search: history can hold hundreds of minute bars.
        int lo = 0, hi = points.Count - 1;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (points[mid].Time.ToUnixTimeSeconds() < unix)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Abs(points[lo].Time.ToUnixTimeSeconds() - unix) <= Math.Abs(points[hi].Time.ToUnixTimeSeconds() - unix) ? lo : hi;
    }

    private static void DrawTag(DrawingContext dc, double y, string value, Brush background, double plotW, double dpi)
    {
        var text = Text(value, Brushes.White, dpi);
        var rect = new Rect(plotW + 2, y - (text.Height / 2) - 2, Math.Min(AxisRightWidth - 2, text.Width + 8), text.Height + 4);
        dc.DrawRoundedRectangle(background, null, rect, 3, 3);
        dc.DrawText(text, new Point(rect.X + 4, rect.Y + 2));
    }

    private DateTimeOffset ToZone(DateTimeOffset t) => TimeZone is { } z ? TimeZoneInfo.ConvertTime(t, z) : t;

    private static double NiceStep(double raw)
    {
        if (raw <= 0)
        {
            return 1;
        }

        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var norm = raw / mag;
        var nice = norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10;
        return nice * mag;
    }

    private static int PickTimeStep(double spanMinutes, double width)
    {
        var maxLabels = Math.Max(2, width / 70);
        foreach (var m in new[] { 5, 10, 15, 30, 60, 120, 240 })
        {
            if (spanMinutes / m <= maxLabels)
            {
                return m;
            }
        }

        return 480;
    }

    private static FormattedText Text(string s, Brush brush, double dpi, double size = LabelSize) =>
        new(s, Inv, FlowDirection.LeftToRight, LabelFace, size, brush, dpi);

    private string PriceFormat => "N" + PriceDecimals;

    private Brush Find(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
}
