using System.Windows;
using System.Windows.Media;

namespace FaroArmReader;

/// <summary>Top view of the arm base plane: X right, Y up. Current tip plus captured points.</summary>
internal sealed class TopView : FrameworkElement
{
    private readonly List<Point> _trail = new();
    private readonly List<Point> _shots = new();
    private Point _tip;
    private bool _hasTip;
    private bool _inches;

    public void Set(IReadOnlyList<Point> trailMm, IReadOnlyList<Point> shotsMm, Point tipMm, bool inches)
    {
        _trail.Clear();
        _trail.AddRange(trailMm);
        _shots.Clear();
        _shots.AddRange(shotsMm);
        _tip = tipMm;
        _hasTip = true;
        _inches = inches;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10 || h < 10) return;

        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x14, 0x1C, 0x25)), null, new Rect(0, 0, w, h));

        var pts = new List<Point>();
        pts.Add(new Point(0, 0));
        if (_hasTip) pts.Add(_tip);
        pts.AddRange(_trail);
        pts.AddRange(_shots);

        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
        double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        var span = Math.Max(maxX - minX, maxY - minY);
        if (span < 20) span = 20;
        var pad = span * 0.18;
        minX -= pad; maxX += pad; minY -= pad; maxY += pad;
        // Keep aspect
        var worldW = maxX - minX;
        var worldH = maxY - minY;
        var scale = Math.Min((w - 36) / worldW, (h - 28) / worldH);
        var ox = 18 + ((w - 36) - worldW * scale) / 2;
        var oy = 8 + ((h - 28) - worldH * scale) / 2;

        Point Map(Point p) => new(ox + (p.X - minX) * scale, oy + (maxY - p.Y) * scale);

        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x3A, 0x48)), 1);
        var origin = Map(new Point(0, 0));
        dc.DrawLine(gridPen, new Point(18, origin.Y), new Point(w - 12, origin.Y));
        dc.DrawLine(gridPen, new Point(origin.X, 8), new Point(origin.X, h - 22));

        var typeface = new Typeface("Segoe UI");
        var unit = _inches ? "in" : "mm";
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawText(new FormattedText($"X →   Y up   ({unit})", System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, typeface, 11, new SolidColorBrush(Color.FromRgb(0x8F, 0xA0, 0xB3)), dpi),
            new Point(12, h - 18));

        if (_trail.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var first = Map(_trail[0]);
                ctx.BeginFigure(first, false, false);
                for (var i = 1; i < _trail.Count; i++) ctx.LineTo(Map(_trail[i]), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(160, 0x6C, 0xB6, 0xFF)), 1.5), geo);
        }

        var shotBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xB4, 0x29));
        foreach (var s in _shots)
        {
            var p = Map(s);
            dc.DrawEllipse(shotBrush, null, p, 4, 4);
        }

        if (_hasTip)
        {
            var t = Map(_tip);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3E, 0xE0, 0xB0)), null, t, 6, 6);
        }

        var o = Map(new Point(0, 0));
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0xF2, 0xF6, 0xFA)), 1.2), o, 3, 3);
    }
}
