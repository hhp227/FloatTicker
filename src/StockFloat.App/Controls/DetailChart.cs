using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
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

    private const double AxisRightWidth = 58;
    private const double AxisBottomHeight = 20;
    private const double TopPad = 8;
    private const double LabelSize = 10;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Typeface LabelFace = new("Segoe UI");

    private Point? _hover;

    public DetailChart()
    {
        // Transparent background so the whole area receives mouse moves.
        Cursor = Cursors.Cross;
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

        var points = Points;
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
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var p in points)
        {
            var v = (double)p.Price;
            min = Math.Min(min, v);
            max = Math.Max(max, v);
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

        if (Stroke is SolidColorBrush solid)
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

        var pen = new Pen(Stroke, 1.8) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);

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
            dc.DrawEllipse(Stroke, new Pen(Find("CardBrush", Brushes.Black), 2), new Point(px, py), 4, 4);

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
                var pen = new Pen(brush, 1.1) { LineJoin = PenLineJoin.Round };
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
        double plotW, double top, double bottom, double dpi)
    {
        int hiIndex = 0, loIndex = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (points[i].Price > points[hiIndex].Price)
            {
                hiIndex = i;
            }

            if (points[i].Price < points[loIndex].Price)
            {
                loIndex = i;
            }
        }

        if (points[hiIndex].Price == points[loIndex].Price)
        {
            return;
        }

        var fg = Find("ForegroundBrush", Brushes.White);
        var ring = new Pen(Find("CardBrush", Brushes.Black), 1.5);
        ring.Freeze();
        Mark(hiIndex, HighLabel, above: true);
        Mark(loIndex, LowLabel, above: false);

        void Mark(int index, string caption, bool above)
        {
            var px = x(index);
            var py = y((double)points[index].Price);
            dc.DrawEllipse(fg, ring, new Point(px, py), 3, 3);

            var text = Text(caption + " " + points[index].Price.ToString(PriceFormat, Inv), fg, dpi);
            // Right of the dot unless that runs into the price axis; above the high, below the low, kept inside the plot.
            var tx = px + 6 + text.Width <= plotW ? px + 6 : Math.Max(0, px - 6 - text.Width);
            var ty = above ? py - text.Height - 2 : py + 2;
            ty = Math.Clamp(ty, top, bottom - text.Height);
            dc.DrawText(text, new Point(tx, ty));
        }
    }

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
