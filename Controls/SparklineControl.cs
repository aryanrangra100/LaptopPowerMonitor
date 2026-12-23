using System.Windows;
using System.Windows.Media;

namespace LaptopPowerMonitor.Controls;

public sealed class SparklineControl : FrameworkElement
{
    private IReadOnlyList<double> _values = Array.Empty<double>();
    private Color _color = Color.FromRgb(76, 194, 255);
    private double _minMax = 20.0;

    public SparklineControl()
    {
        ClipToBounds = true;
    }

    public void Update(IReadOnlyList<double> values, Color color, double floorMax = 20.0)
    {
        _values = values;
        _color = color;
        _minMax = floorMax;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 8 || h < 8) return;

        var bgCol = Application.Current?.Resources["GraphBgColor"] is Color bc ? bc : Color.FromRgb(20, 20, 20);
        var brCol = Application.Current?.Resources["GraphBorderColor"] is Color rc ? rc : Color.FromRgb(58, 58, 58);

        var rect = new Rect(0.5, 0.5, Math.Max(1, w - 1), Math.Max(1, h - 1));
        var penBorder = new Pen(new SolidColorBrush(brCol), 1);
        penBorder.Freeze();
        dc.DrawRectangle(new SolidColorBrush(bgCol), penBorder, rect);

        if (_values.Count < 2) return;

        double max = _minMax;
        foreach (var v in _values) if (v > max) max = v;
        max *= 1.1;

        var pts = new List<Point>(_values.Count);
        for (int i = 0; i < _values.Count; i++)
        {
            double fx = (double)i / (_values.Count - 1);
            double fy = Math.Clamp(_values[i] / max, 0, 1);
            pts.Add(new Point(rect.Left + fx * rect.Width, rect.Bottom - fy * rect.Height));
        }

        var fillGeo = new StreamGeometry();
        using (var ctx = fillGeo.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, rect.Bottom), true, true);
            ctx.LineTo(pts[0], true, false);
            for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], true, false);
            ctx.LineTo(new Point(pts[^1].X, rect.Bottom), true, false);
        }
        fillGeo.Freeze();
        var fillBrush = new SolidColorBrush(Color.FromArgb(45, _color.R, _color.G, _color.B));
        fillBrush.Freeze();
        dc.DrawGeometry(fillBrush, null, fillGeo);

        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], true, false);
        }
        lineGeo.Freeze();
        var linePen = new Pen(new SolidColorBrush(_color), 1.4);
        linePen.Freeze();
        dc.DrawGeometry(null, linePen, lineGeo);
    }
}
