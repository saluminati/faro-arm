namespace FaroArmReader;

internal readonly record struct DistanceResult(Vec3 A, Vec3 B, double LengthMm);

internal readonly record struct AngleResult(Vec3 A, Vec3 B, Vec3 C, double Degrees);

internal readonly record struct FittedSphere(Vec3 Center, double RadiusMm, double DiameterMm, double RmsMm, int PointCount);

internal readonly record struct FittedCylinder(
    Vec3 AxisPoint,
    Vec3 AxisDirection,
    double RadiusMm,
    double DiameterMm,
    double HeightMm,
    double RmsMm,
    int PointCount);

internal static class FeatureFits
{
    public static DistanceResult Distance(Vec3 a, Vec3 b) => new(a, b, (b - a).Length);

    /// <summary>Angle at B between points A–B–C, in degrees.</summary>
    public static bool TryAngle(Vec3 a, Vec3 b, Vec3 c, out AngleResult result, out string? error)
    {
        result = default;
        error = null;
        var ba = (a - b).Normalized();
        var bc = (c - b).Normalized();
        if (ba.Length < 1e-9 || bc.Length < 1e-9)
        {
            error = "Points are too close to form an angle.";
            return false;
        }

        var cos = Math.Clamp(Vec3.Dot(ba, bc), -1, 1);
        result = new AngleResult(a, b, c, Math.Acos(cos) * 180.0 / Math.PI);
        return true;
    }

    public static bool TryFitSphere(IReadOnlyList<Vec3> points, out FittedSphere sphere, out string? error)
    {
        sphere = default;
        error = null;
        if (points.Count < 4)
        {
            error = "Need at least 4 points for a sphere.";
            return false;
        }

        // Algebraic: x²+y²+z² + D x + E y + F z + G = 0
        double sxx = 0, syy = 0, szz = 0, sxy = 0, sxz = 0, syz = 0;
        double sx = 0, sy = 0, sz = 0, sn = 0;
        double sx3 = 0, sy3 = 0, sz3 = 0; // actually sum(x*(x²+y²+z²)) etc.
        foreach (var p in points)
        {
            var p2 = p.X * p.X + p.Y * p.Y + p.Z * p.Z;
            sx += p.X; sy += p.Y; sz += p.Z; sn += 1;
            sxx += p.X * p.X; syy += p.Y * p.Y; szz += p.Z * p.Z;
            sxy += p.X * p.Y; sxz += p.X * p.Z; syz += p.Y * p.Z;
            sx3 += p.X * p2; sy3 += p.Y * p2; sz3 += p.Z * p2;
        }

        // | sxx sxy sxz sx | |D|   | -sx3 |
        // | sxy syy syz sy | |E| = | -sy3 |
        // | sxz syz szz sz | |F|   | -sz3 |
        // | sx  sy  sz  n  | |G|   | -srr |  where srr = sum(r²)
        double srr = sxx + syy + szz;
        if (!Solve4(
                sxx, sxy, sxz, sx,
                sxy, syy, syz, sy,
                sxz, syz, szz, sz,
                sx, sy, sz, sn,
                -sx3, -sy3, -sz3, -srr,
                out var D, out var E, out var F, out var G))
        {
            error = "Could not fit a sphere (points nearly coplanar or collinear).";
            return false;
        }

        var cx = -D / 2;
        var cy = -E / 2;
        var cz = -F / 2;
        var rad2 = cx * cx + cy * cy + cz * cz - G;
        if (rad2 <= 1e-12)
        {
            error = "Sphere radius came out near zero.";
            return false;
        }

        var r = Math.Sqrt(rad2);
        var center = new Vec3(cx, cy, cz);
        double sumSq = 0;
        foreach (var p in points)
        {
            var e = (p - center).Length - r;
            sumSq += e * e;
        }

        sphere = new FittedSphere(center, r, 2 * r, Math.Sqrt(sumSq / points.Count), points.Count);
        return true;
    }

    public static bool TryFitCylinder(IReadOnlyList<Vec3> points, out FittedCylinder cyl, out string? error)
    {
        cyl = default;
        error = null;
        if (points.Count < 6)
        {
            error = "Need at least 6 points for a cylinder (spread around and along the bore).";
            return false;
        }

        var c = new Vec3(0, 0, 0);
        foreach (var p in points) c += p;
        c *= 1.0 / points.Count;

        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var p in points)
        {
            var d = p - c;
            xx += d.X * d.X; xy += d.X * d.Y; xz += d.X * d.Z;
            yy += d.Y * d.Y; yz += d.Y * d.Z; zz += d.Z * d.Z;
        }

        // Axis ≈ largest eigenvector of covariance.
        if (!TryLargestEigenvector(xx, xy, xz, yy, yz, zz, out var axis) || axis.Length < 1e-12)
        {
            error = "Could not estimate cylinder axis.";
            return false;
        }

        axis = axis.Normalized();
        var u = BuildInPlaneAxis(axis);
        var v = Vec3.Cross(axis, u).Normalized();

        var pts2 = new (double X, double Y)[points.Count];
        double tMin = double.PositiveInfinity, tMax = double.NegativeInfinity;
        for (var i = 0; i < points.Count; i++)
        {
            var d = points[i] - c;
            var t = Vec3.Dot(d, axis);
            if (t < tMin) tMin = t;
            if (t > tMax) tMax = t;
            pts2[i] = (Vec3.Dot(d, u), Vec3.Dot(d, v));
        }

        if (!CircleFit.TryFitCircle2DPublic(pts2, out var cx, out var cy, out var r, out error))
            return false;

        var axisPoint = c + u * cx + v * cy;
        double sumSq = 0;
        foreach (var p in points)
        {
            var d = p - axisPoint;
            var along = Vec3.Dot(d, axis);
            var radial = (d - axis * along).Length;
            var e = radial - r;
            sumSq += e * e;
        }

        cyl = new FittedCylinder(
            axisPoint, axis, r, 2 * r, Math.Max(0, tMax - tMin),
            Math.Sqrt(sumSq / points.Count), points.Count);
        return true;
    }

    private static Vec3 BuildInPlaneAxis(Vec3 n)
    {
        var a = Math.Abs(n.X) < 0.9 ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
        return (a - n * Vec3.Dot(a, n)).Normalized();
    }

    private static bool TryLargestEigenvector(
        double xx, double xy, double xz, double yy, double yz, double zz,
        out Vec3 v)
    {
        // Power iteration on A.
        v = new Vec3(1, 1, 1).Normalized();
        for (var i = 0; i < 40; i++)
        {
            var Av = new Vec3(
                xx * v.X + xy * v.Y + xz * v.Z,
                xy * v.X + yy * v.Y + yz * v.Z,
                xz * v.X + yz * v.Y + zz * v.Z);
            v = Av.Normalized();
            if (v.Length < 1e-12) return false;
        }
        return true;
    }

    private static bool Solve4(
        double a00, double a01, double a02, double a03,
        double a10, double a11, double a12, double a13,
        double a20, double a21, double a22, double a23,
        double a30, double a31, double a32, double a33,
        double b0, double b1, double b2, double b3,
        out double x0, out double x1, out double x2, out double x3)
    {
        x0 = x1 = x2 = x3 = 0;
        var m = new double[4, 5]
        {
            { a00, a01, a02, a03, b0 },
            { a10, a11, a12, a13, b1 },
            { a20, a21, a22, a23, b2 },
            { a30, a31, a32, a33, b3 }
        };

        for (var col = 0; col < 4; col++)
        {
            var pivot = col;
            for (var r = col + 1; r < 4; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) < 1e-14) return false;
            if (pivot != col)
            {
                for (var c = 0; c < 5; c++)
                    (m[col, c], m[pivot, c]) = (m[pivot, c], m[col, c]);
            }

            var div = m[col, col];
            for (var c = col; c < 5; c++) m[col, c] /= div;
            for (var r = 0; r < 4; r++)
            {
                if (r == col) continue;
                var f = m[r, col];
                for (var c = col; c < 5; c++) m[r, c] -= f * m[col, c];
            }
        }

        x0 = m[0, 4]; x1 = m[1, 4]; x2 = m[2, 4]; x3 = m[3, 4];
        return true;
    }
}
