namespace FaroArmReader;

internal readonly record struct FittedCircle(
    Vec3 Center,
    Vec3 Normal,
    double RadiusMm,
    double DiameterMm,
    double RmsMm,
    int PointCount);

internal static class CircleFit
{
    /// <summary>
    /// Fit a 3D circle: plane through the hits, then least-squares circle in that plane.
    /// Needs ≥3 non-collinear points; ≥4–6 around the hole is better.
    /// </summary>
    public static bool TryFit(IReadOnlyList<Vec3> points, out FittedCircle circle, out string? error)
    {
        circle = default;
        error = null;
        if (points.Count < 3)
        {
            error = "Need at least 3 points around the hole.";
            return false;
        }

        if (!DatumFrame.TryFitPlane(points, out var plane, out error))
            return false;

        var n = plane.Normal.Normalized();
        var u = BuildInPlaneAxis(n);
        var v = Vec3.Cross(n, u).Normalized();

        var pts2 = new (double X, double Y)[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var d = points[i] - plane.Centroid;
            pts2[i] = (Vec3.Dot(d, u), Vec3.Dot(d, v));
        }

        if (!TryFitCircle2D(pts2, out var cx, out var cy, out var r, out error))
            return false;

        double sumSq = 0;
        foreach (var (x, y) in pts2)
        {
            var e = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
            sumSq += e * e;
        }

        var center = plane.Centroid + u * cx + v * cy;
        circle = new FittedCircle(center, n, r, 2 * r, Math.Sqrt(sumSq / points.Count), points.Count);
        return true;
    }

    private static Vec3 BuildInPlaneAxis(Vec3 n)
    {
        var a = Math.Abs(n.X) < 0.9 ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
        return (a - n * Vec3.Dot(a, n)).Normalized();
    }

    /// <summary>Algebraic circle fit: x²+y² + D x + E y + F = 0.</summary>
    internal static bool TryFitCircle2DPublic(
        (double X, double Y)[] pts,
        out double cx, out double cy, out double r,
        out string? error) =>
        TryFitCircle2D(pts, out cx, out cy, out r, out error);

    private static bool TryFitCircle2D(
        (double X, double Y)[] pts,
        out double cx, out double cy, out double r,
        out string? error)
    {
        cx = cy = r = 0;
        error = null;
        var n = pts.Length;
        double sx = 0, sy = 0, sx2 = 0, sy2 = 0, sxy = 0, sx3 = 0, sy3 = 0, sx2y = 0, sxy2 = 0;
        foreach (var (x, y) in pts)
        {
            var x2 = x * x;
            var y2 = y * y;
            sx += x; sy += y;
            sx2 += x2; sy2 += y2; sxy += x * y;
            sx3 += x2 * x; sy3 += y2 * y;
            sx2y += x2 * y; sxy2 += x * y2;
        }

        // Normal equations for [D E F]
        // | sum(x²)  sum(xy)  sum(x) |   |D|   | -sum(x³+xy²) |
        // | sum(xy)  sum(y²)  sum(y) | * |E| = | -sum(x²y+y³) |
        // | sum(x)   sum(y)   n      |   |F|   | -sum(x²+y²)  |
        double a00 = sx2, a01 = sxy, a02 = sx;
        double a10 = sxy, a11 = sy2, a12 = sy;
        double a20 = sx, a21 = sy, a22 = n;
        double b0 = -(sx3 + sxy2);
        double b1 = -(sx2y + sy3);
        double b2 = -(sx2 + sy2);

        if (!Solve3(a00, a01, a02, a10, a11, a12, a20, a21, a22, b0, b1, b2, out var D, out var E, out var F))
        {
            error = "Could not fit a circle (points nearly collinear).";
            return false;
        }

        cx = -D / 2;
        cy = -E / 2;
        var r2 = cx * cx + cy * cy - F;
        if (r2 <= 1e-12)
        {
            error = "Circle radius came out near zero.";
            return false;
        }

        r = Math.Sqrt(r2);
        return true;
    }

    private static bool Solve3(
        double a00, double a01, double a02,
        double a10, double a11, double a12,
        double a20, double a21, double a22,
        double b0, double b1, double b2,
        out double x0, out double x1, out double x2)
    {
        x0 = x1 = x2 = 0;
        var det =
            a00 * (a11 * a22 - a12 * a21) -
            a01 * (a10 * a22 - a12 * a20) +
            a02 * (a10 * a21 - a11 * a20);
        if (Math.Abs(det) < 1e-14) return false;

        x0 = (b0 * (a11 * a22 - a12 * a21) - a01 * (b1 * a22 - a12 * b2) + a02 * (b1 * a21 - a11 * b2)) / det;
        x1 = (a00 * (b1 * a22 - a12 * b2) - b0 * (a10 * a22 - a12 * a20) + a02 * (a10 * b2 - b1 * a20)) / det;
        x2 = (a00 * (a11 * b2 - b1 * a21) - a01 * (a10 * b2 - b1 * a20) + b0 * (a10 * a21 - a11 * a20)) / det;
        return true;
    }
}
