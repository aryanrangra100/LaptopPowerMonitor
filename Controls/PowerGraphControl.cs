using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LaptopPowerMonitor.Models;

namespace LaptopPowerMonitor.Controls;

public sealed class PowerGraphControl : FrameworkElement
{
    private IReadOnlyList<HistorySample> _samples = Array.Empty<HistorySample>();
    private IReadOnlyList<SensorSamplePoint> _singleSeries = Array.Empty<SensorSamplePoint>();
    private string _singleSeriesLabel = "";
    private string _singleSeriesUnit = "W";
    private bool _singleSeriesMode;
    private int _windowSeconds = 60;
    private double _limitWatts = 135.0;
    private bool _showWall = true;
    private bool _showCharger = true;
    private bool _showSystem = true;
    private bool _showCpuGpu;
    private Point? _hoverPoint;

    private readonly Typeface _typeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _typefaceSemi = new(new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public PowerGraphControl()
    {
        ClipToBounds = true;
        MouseMove += (_, e) => { _hoverPoint = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hoverPoint = null; InvalidateVisual(); };
    }

    public void UpdateMulti(
        IReadOnlyList<HistorySample> samples,
        int windowSeconds,
        double limitWatts,
        bool showWall,
        bool showCharger,
        bool showSystem,
        bool showCpuGpu)
    {
        _singleSeriesMode = false;
        _samples = samples;
        _windowSeconds = Math.Max(10, windowSeconds);
        _limitWatts = limitWatts;
        _showWall = showWall;
        _showCharger = showCharger;
        _showSystem = showSystem;
        _showCpuGpu = showCpuGpu;
        InvalidateVisual();
    }

    public void UpdateSingle(
        IReadOnlyList<SensorSamplePoint> points,
        int windowSeconds,
        string label,
        string unit = "W")
    {
        _singleSeriesMode = true;
        _singleSeries = points;
        _windowSeconds = Math.Max(10, windowSeconds);
        _singleSeriesLabel = label;
        _singleSeriesUnit = unit;
        InvalidateVisual();
    }

    private static Color ResColor(string key, Color fallback)
    {
        if (Application.Current?.Resources[key] is Color c) return c;
        return fallback;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 60 || h < 50) return;

        double padLeft = 48;
        double padRight = 14;
        double padTop = 14;
        double padBottom = 26;
        var plot = new Rect(padLeft, padTop, Math.Max(10, w - padLeft - padRight), Math.Max(10, h - padTop - padBottom));

        var bgCol = ResColor("GraphBgColor", Color.FromRgb(20, 20, 20));
        var gridCol = ResColor("GraphGridColor", Color.FromRgb(42, 42, 42));
        var axisCol = ResColor("GraphAxisTextColor", Color.FromRgb(154, 154, 154));
        var borderCol = ResColor("GraphBorderColor", Color.FromRgb(58, 58, 58));

        var wallCol = ResColor("SeriesWallColor", Color.FromRgb(76, 194, 255));
        var chgCol = ResColor("SeriesChargerColor", Color.FromRgb(61, 220, 132));
        var sysCol = ResColor("SeriesSystemColor", Color.FromRgb(180, 142, 255));
        var cgCol = ResColor("SeriesCpuGpuColor", Color.FromRgb(255, 183, 77));
        var limCol = ResColor("SeriesLimitColor", Color.FromRgb(255, 107, 107));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var axisBrush = new SolidColorBrush(axisCol);
        var gridPen = new Pen(new SolidColorBrush(gridCol), 1.0);
        gridPen.Freeze();
        var borderPen = new Pen(new SolidColorBrush(borderCol), 1.0);
        borderPen.Freeze();

        // Background
        dc.DrawRectangle(new SolidColorBrush(bgCol), borderPen, plot);

        DateTime now = _singleSeriesMode
            ? (_singleSeries.Count > 0 ? _singleSeries[^1].Timestamp : DateTime.Now)
            : (_samples.Count > 0 ? _samples[^1].Timestamp : DateTime.Now);
        DateTime start = now.AddSeconds(-_windowSeconds);

        // Compute Y scale
        double maxVal = _singleSeriesMode ? 10.0 : 40.0;
        if (_singleSeriesMode)
        {
            foreach (var p in _singleSeries)
            {
                if (p.Timestamp < start) continue;
                if (p.Value > maxVal) maxVal = p.Value;
            }
            if (_singleSeriesUnit == "%") maxVal = 100.0;
            else maxVal = NiceCeil(maxVal * 1.15);
        }
        else
        {
            foreach (var s in _samples)
            {
                if (s.Timestamp < start) continue;
                if (_showWall && s.WallAcWatts > maxVal) maxVal = s.WallAcWatts;
                if (_showCharger && s.ChargerDcInWatts > maxVal) maxVal = s.ChargerDcInWatts;
                if (_showSystem && s.SystemDcWatts > maxVal) maxVal = s.SystemDcWatts;
                if (_showCpuGpu && s.CpuPlusGpuWatts > maxVal) maxVal = s.CpuPlusGpuWatts;
            }
            if (_limitWatts > maxVal && _limitWatts <= 200 && maxVal >= _limitWatts * 0.6)
                maxVal = _limitWatts * 1.12;
            maxVal = NiceCeil(maxVal * 1.1);
        }
        if (maxVal <= 0) maxVal = 20;

        // Horizontal gridlines & Y-axis labels (4 divisions)
        int yDivs = 4;
        for (int i = 0; i <= yDivs; i++)
        {
            double frac = (double)i / yDivs;
            double y = plot.Bottom - frac * plot.Height;
            double val = frac * maxVal;
            if (i > 0 && i < yDivs)
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            string lbl = _singleSeriesUnit == "V" ? $"{val:F1} V" : $"{val:F0} {_singleSeriesUnit}";
            var ft = new FormattedText(lbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                _typeface, 10.5, axisBrush, dpi);
            dc.DrawText(ft, new Point(Math.Max(2, plot.Left - ft.Width - 6), y - ft.Height / 2));
        }

        // Vertical gridlines & X-axis real timestamps
        int xDivs = Math.Min(6, Math.Max(3, (int)(plot.Width / 120)));
        for (int i = 0; i <= xDivs; i++)
        {
            double frac = (double)i / xDivs;
            double x = plot.Left + frac * plot.Width;
            if (i > 0 && i < xDivs)
                dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

            var t = start.AddSeconds(frac * _windowSeconds);
            string tsLbl = t.ToString("HH:mm:ss");
            var ft = new FormattedText(tsLbl, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                _typeface, 10.5, axisBrush, dpi);
            double lx = x - ft.Width / 2;
            if (i == 0) lx = plot.Left;
            else if (i == xDivs) lx = plot.Right - ft.Width;
            dc.DrawText(ft, new Point(lx, plot.Bottom + 6));
        }

        // Charger limit dashed line (multi mode)
        if (!_singleSeriesMode && _limitWatts > 0 && _limitWatts < maxVal)
        {
            double ly = plot.Bottom - (_limitWatts / maxVal) * plot.Height;
            var limPen = new Pen(new SolidColorBrush(Color.FromArgb(180, limCol.R, limCol.G, limCol.B)), 1.2)
            {
                DashStyle = new DashStyle(new double[] { 5, 4 }, 0)
            };
            limPen.Freeze();
            dc.DrawLine(limPen, new Point(plot.Left, ly), new Point(plot.Right, ly));
            var limFt = new FormattedText($"{_limitWatts:F0} W brick", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, _typefaceSemi, 10, new SolidColorBrush(limCol), dpi);
            dc.DrawText(limFt, new Point(plot.Left + 6, Math.Max(plot.Top + 2, ly - limFt.Height - 2)));
        }

        // Clip curves inside plot area
        dc.PushClip(new RectangleGeometry(plot));

        if (_singleSeriesMode)
        {
            var pts = _singleSeries
                .Where(p => p.Timestamp >= start)
                .Select(p => MapPoint(plot, start, _windowSeconds, maxVal, p.Timestamp, p.Value))
                .ToList();
            DrawSeries(dc, plot, pts, wallCol, 2.0, fill: true);
        }
        else
        {
            var vis = _samples.Where(s => s.Timestamp >= start).ToList();
            if (vis.Count > 1)
            {
                if (_showCpuGpu)
                    DrawSeries(dc, plot, vis.Select(s => MapPoint(plot, start, _windowSeconds, maxVal, s.Timestamp, s.CpuPlusGpuWatts)).ToList(), cgCol, 1.5, fill: false);
                if (_showSystem)
                    DrawSeries(dc, plot, vis.Select(s => MapPoint(plot, start, _windowSeconds, maxVal, s.Timestamp, s.SystemDcWatts)).ToList(), sysCol, 1.7, fill: true, fillAlpha: 28);
                if (_showCharger)
                    DrawSeries(dc, plot, vis.Select(s => MapPoint(plot, start, _windowSeconds, maxVal, s.Timestamp, s.ChargerDcInWatts)).ToList(), chgCol, 1.8, fill: true, fillAlpha: 34);
                if (_showWall)
                    DrawSeries(dc, plot, vis.Select(s => MapPoint(plot, start, _windowSeconds, maxVal, s.Timestamp, s.WallAcWatts)).ToList(), wallCol, 2.2, fill: true, fillAlpha: 45);
            }
        }

        // Hover crosshair
        if (_hoverPoint.HasValue && plot.Contains(_hoverPoint.Value))
        {
            var hp = _hoverPoint.Value;
            var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(140, axisCol.R, axisCol.G, axisCol.B)), 1.0)
            {
                DashStyle = new DashStyle(new double[] { 3, 3 }, 0)
            };
            dc.DrawLine(crossPen, new Point(hp.X, plot.Top), new Point(hp.X, plot.Bottom));
        }

        dc.Pop(); // end plot clip

        // Hover Tooltip Box (rendered outside plot clip so it never gets cut)
        if (_hoverPoint.HasValue && plot.Contains(_hoverPoint.Value))
        {
            DrawHoverTooltip(dc, plot, _hoverPoint.Value, start, maxVal, dpi, wallCol, chgCol, sysCol, cgCol, bgCol, borderCol);
        }
    }

    private void DrawHoverTooltip(
        DrawingContext dc, Rect plot, Point hp, DateTime start, double maxVal, double dpi,
        Color wallCol, Color chgCol, Color sysCol, Color cgCol, Color bgCol, Color borderCol)
    {
        double frac = (hp.X - plot.Left) / plot.Width;
        DateTime target = start.AddSeconds(frac * _windowSeconds);

        var lines = new List<(string Text, Color Color)>();
        if (_singleSeriesMode)
        {
            if (_singleSeries.Count == 0) return;
            var nearest = _singleSeries.MinBy(p => Math.Abs((p.Timestamp - target).TotalMilliseconds));
            if (nearest == null) return;
            lines.Add((nearest.Timestamp.ToString("HH:mm:ss"), ResColor("GraphAxisTextColor", Colors.Gray)));
            lines.Add(($"{_singleSeriesLabel}: {nearest.Value:F2} {_singleSeriesUnit}", wallCol));
        }
        else
        {
            if (_samples.Count == 0) return;
            var nearest = _samples.MinBy(p => Math.Abs((p.Timestamp - target).TotalMilliseconds));
            if (nearest == null) return;
            lines.Add((nearest.Timestamp.ToString("HH:mm:ss"), ResColor("GraphAxisTextColor", Colors.Gray)));
            if (_showWall) lines.Add(($"Wall AC: {nearest.WallAcWatts:F1} W", wallCol));
            if (_showCharger) lines.Add(($"Charger DC-In: {nearest.ChargerDcInWatts:F1} W", chgCol));
            if (_showSystem) lines.Add(($"System DC: {nearest.SystemDcWatts:F1} W", sysCol));
            if (_showCpuGpu) lines.Add(($"CPU + GPU: {nearest.CpuPlusGpuWatts:F1} W", cgCol));
        }

        var fts = lines.Select(l => new FormattedText(l.Text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, _typefaceSemi, 11, new SolidColorBrush(l.Color), dpi)).ToList();

        double boxW = fts.Max(f => f.Width) + 18;
        double boxH = fts.Sum(f => f.Height + 2) + 12;
        double bx = hp.X + 12;
        if (bx + boxW > plot.Right) bx = hp.X - boxW - 12;
        double by = Math.Max(plot.Top + 6, Math.Min(plot.Bottom - boxH - 6, hp.Y - boxH / 2));

        var rect = new Rect(bx, by, boxW, boxH);
        var tipBg = new SolidColorBrush(Color.FromArgb(240, bgCol.R, bgCol.G, bgCol.B));
        var tipPen = new Pen(new SolidColorBrush(borderCol), 1.0);
        dc.DrawRoundedRectangle(tipBg, tipPen, rect, 5, 5);

        double ty = by + 6;
        foreach (var ft in fts)
        {
            dc.DrawText(ft, new Point(bx + 9, ty));
            ty += ft.Height + 2;
        }
    }

    private static Point MapPoint(Rect plot, DateTime start, int windowSeconds, double maxVal, DateTime ts, double val)
    {
        double fx = (ts - start).TotalSeconds / windowSeconds;
        double fy = Math.Clamp(val / maxVal, 0, 1.05);
        return new Point(plot.Left + fx * plot.Width, plot.Bottom - fy * plot.Height);
    }

    private static void DrawSeries(DrawingContext dc, Rect plot, List<Point> pts, Color color, double thickness, bool fill, byte fillAlpha = 45)
    {
        if (pts.Count < 2) return;

        if (fill)
        {
            var fillGeo = new StreamGeometry();
            using (var ctx = fillGeo.Open())
            {
                ctx.BeginFigure(new Point(pts[0].X, plot.Bottom), true, true);
                ctx.LineTo(pts[0], true, false);
                for (int i = 1; i < pts.Count; i++)
                    ctx.LineTo(pts[i], true, false);
                ctx.LineTo(new Point(pts[^1].X, plot.Bottom), true, false);
            }
            fillGeo.Freeze();
            var fillBrush = new SolidColorBrush(Color.FromArgb(fillAlpha, color.R, color.G, color.B));
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, fillGeo);
        }

        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++)
                ctx.LineTo(pts[i], true, false);
        }
        lineGeo.Freeze();
        var pen = new Pen(new SolidColorBrush(color), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, lineGeo);
    }

    private static double NiceCeil(double v)
    {
        if (v <= 10) return 10;
        if (v <= 20) return 20;
        if (v <= 40) return 40;
        if (v <= 60) return 60;
        if (v <= 100) return 100;
        if (v <= 150) return 150;
        if (v <= 200) return 200;
        if (v <= 250) return 250;
        return Math.Ceiling(v / 50.0) * 50.0;
    }
}
