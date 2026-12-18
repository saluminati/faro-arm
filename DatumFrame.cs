namespace FaroArmReader;

internal readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator *(double s, Vec3 a) => a * s;
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Normalized()
    {
        var L = Length;
        if (L < 1e-12) return new Vec3(0, 0, 0);
        return new Vec3(X / L, Y / L, Z / L);
    }
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}

/// <summary>Plane n·p = D with unit normal n.</summary>
internal readonly record struct FittedPlane(Vec3 Normal, double D, Vec3 Centroid, double RmsMm)
{
    public double SignedDistance(Vec3 p) => Vec3.Dot(Normal, p) - D;
}

/// <summary>
/// Part coordinate frame from three measured planes (min 3 points each).
/// "X plane" = face that becomes X=0 (normal → +X), same for Y and Z.
/// </summary>
internal sealed class DatumFrame
{
    public Vec3 Origin { get; }
    public Vec3 Ex { get; }
    public Vec3 Ey { get; }
    public Vec3 Ez { get; }
    public FittedPlane PlaneX { get; }
    public FittedPlane PlaneY { get; }
    public FittedPlane PlaneZ { get; }

    private DatumFrame(Vec3 origin, Vec3 ex, Vec3 ey, Vec3 ez, FittedPlane px, FittedPlane py, FittedPlane pz)
    {
        Origin = origin;
        Ex = ex; Ey = ey; Ez = ez;
        PlaneX = px; PlaneY = py; PlaneZ = pz;
    }

    public Vec3 ToDatum(Vec3 armPoint)
    {
        var d = armPoint - Origin;
        return new Vec3(Vec3.Dot(d, Ex), Vec3.Dot(d, Ey), Vec3.Dot(d, Ez));
    }

    public Vec3 ToArm(Vec3 datumPoint) =>
        Origin + Ex * datumPoint.X + Ey * datumPoint.Y + Ez * datumPoint.Z;

    public static bool TryFitPlane(IReadOnlyList<Vec3> points, out FittedPlane plane, out string? error)
    {
        plane = default;
        error = null;
        if (points.Count < 3)
        {
            error = "Need at least 3 points.";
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

        // Smallest eigenvector of covariance via analytic 3×3 (Jacobi-lite / characteristic).
        if (!TrySmallestEigenvector(xx, xy, xz, yy, yz, zz, out var n) || n.Length < 1e-12)
        {
            error = "Points are nearly collinear; spread them on the face.";
            return false;
        }

        n = n.Normalized();
        var d0 = Vec3.Dot(n, c);
        double sumSq = 0;
        foreach (var p in points)
        {
            var e = Vec3.Dot(n, p) - d0;
            sumSq += e * e;
        }
        plane = new FittedPlane(n, d0, c, Math.Sqrt(sumSq / points.Count));
        return true;
    }

    public static bool TryBuild(
        IReadOnlyList<Vec3> xPts,
        IReadOnlyList<Vec3> yPts,
        IReadOnlyList<Vec3> zPts,
        out DatumFrame? frame,
        out string? error)
    {
        frame = null;
        if (!TryFitPlane(xPts, out var px, out error)) return false;
        if (!TryFitPlane(yPts, out var py, out error)) return false;
        if (!TryFitPlane(zPts, out var pz, out error)) return false;

        var ex = px.Normal.Normalized();
        var eyRaw = py.Normal.Normalized();
        var ezHint = pz.Normal.Normalized();

        // Orthonormalize: X from X-plane, Y from Y-plane projected off X, Z = X×Y.
        var ey = (eyRaw - ex * Vec3.Dot(eyRaw, ex)).Normalized();
        if (ey.Length < 1e-6)
        {
            error = "X and Y planes are nearly parallel.";
            return false;
        }
        var ez = Vec3.Cross(ex, ey).Normalized();
        if (Vec3.Dot(ez, ezHint) < 0)
        {
            ey = ey * -1;
            ez = ez * -1;
        }

        // Flip axis signs so each axis points roughly the same way as its plane normal.
        if (Vec3.Dot(ex, px.Normal) < 0) { ex = ex * -1; ey = ey * -1; }
        if (Vec3.Dot(ey, py.Normal) < 0) { ey = ey * -1; ez = ez * -1; }
        if (Vec3.Dot(ez, pz.Normal) < 0) { ez = ez * -1; ey = ey * -1; }

        // Origin = intersection of the three fitted planes.
        if (!TryIntersect(px, py, pz, out var origin))
        {
            error = "Could not find a unique origin (planes nearly parallel).";
            return false;
        }

        // Re-fit D so each plane equation uses the final axis normals through the origin? 
        // Keep measured planes; origin is their intersection.
        frame = new DatumFrame(origin, ex, ey, ez, px, py, pz);
        error = null;
        return true;
    }

    private static bool TryIntersect(FittedPlane a, FittedPlane b, FittedPlane c, out Vec3 p)
    {
        // Solve N * p = D for rows = normals.
        var n1 = a.Normal; var n2 = b.Normal; var n3 = c.Normal;
        var det =
            n1.X * (n2.Y * n3.Z - n2.Z * n3.Y) -
            n1.Y * (n2.X * n3.Z - n2.Z * n3.X) +
            n1.Z * (n2.X * n3.Y - n2.Y * n3.X);
        if (Math.Abs(det) < 1e-10)
        {
            p = default;
            return false;
        }

        var d1 = a.D; var d2 = b.D; var d3 = c.D;
        p = new Vec3(
            (d1 * (n2.Y * n3.Z - n2.Z * n3.Y) - n1.Y * (d2 * n3.Z - n2.Z * d3) + n1.Z * (d2 * n3.Y - n2.Y * d3)) / det,
            (n1.X * (d2 * n3.Z - n2.Z * d3) - d1 * (n2.X * n3.Z - n2.Z * n3.X) + n1.Z * (n2.X * d3 - d2 * n3.X)) / det,
            (n1.X * (n2.Y * d3 - d2 * n3.Y) - n1.Y * (n2.X * d3 - d2 * n3.X) + d1 * (n2.X * n3.Y - n2.Y * n3.X)) / det);
        return true;
    }

    /// <summary>Smallest eigenvector of symmetric 3×3 covariance via cubic characteristic equation.</summary>
    private static bool TrySmallestEigenvector(
        double xx, double xy, double xz, double yy, double yz, double zz,
        out Vec3 v)
    {
        // Power iteration on (λmax I − A) is awkward; use inverse iteration on A with shift 0.
        // Start from several seeds and keep the vector with smallest Rayleigh quotient.
        Vec3 best = default;
        var bestRay = double.PositiveInfinity;
        var seeds = new[]
        {
            new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1),
            new Vec3(1, 1, 0), new Vec3(1, 0, 1), new Vec3(0, 1, 1), new Vec3(1, 1, 1)
        };

        foreach (var seed in seeds)
        {
            var x = seed.Normalized();
            for (var i = 0; i < 24; i++)
            {
                // Solve A y = x (Gaussian elimination on 3×3).
                if (!SolveSymmetric(xx, xy, xz, yy, yz, zz, x, out var y))
                {
                    // Singular — x already near nullspace.
                    v = x.Normalized();
                    return v.Length > 1e-12;
                }
                x = y.Normalized();
                if (x.Length < 1e-12) break;
            }

            var ax = new Vec3(
                xx * x.X + xy * x.Y + xz * x.Z,
                xy * x.X + yy * x.Y + yz * x.Z,
                xz * x.X + yz * x.Y + zz * x.Z);
            var ray = Math.Abs(Vec3.Dot(x, ax));
            if (ray < bestRay)
            {
                bestRay = ray;
                best = x;
            }
        }

        v = best;
        return best.Length > 1e-12;
    }

    private static bool SolveSymmetric(
        double xx, double xy, double xz, double yy, double yz, double zz,
        Vec3 b, out Vec3 x)
    {
        // Augmented matrix for A x = b
        double a00 = xx, a01 = xy, a02 = xz, r0 = b.X;
        double a10 = xy, a11 = yy, a12 = yz, r1 = b.Y;
        double a20 = xz, a21 = yz, a22 = zz, r2 = b.Z;

        // Partial pivot Gaussian elimination
        for (var col = 0; col < 3; col++)
        {
            var pivotRow = col;
            var pivotVal = col switch { 0 => Math.Abs(a00), 1 => Math.Abs(a11), _ => Math.Abs(a22) };
            if (col == 0)
            {
                if (Math.Abs(a10) > pivotVal) { pivotRow = 1; pivotVal = Math.Abs(a10); }
                if (Math.Abs(a20) > pivotVal) { pivotRow = 2; pivotVal = Math.Abs(a20); }
            }
            else if (col == 1)
            {
                if (Math.Abs(a21) > Math.Abs(a11)) { pivotRow = 2; pivotVal = Math.Abs(a21); }
            }

            if (pivotVal < 1e-14)
            {
                x = default;
                return false;
            }

            if (pivotRow != col)
            {
                void Swap(ref double u, ref double v) { (u, v) = (v, u); }
                if (col == 0 && pivotRow == 1)
                {
                    Swap(ref a00, ref a10); Swap(ref a01, ref a11); Swap(ref a02, ref a12); Swap(ref r0, ref r1);
                }
                else if (col == 0 && pivotRow == 2)
                {
                    Swap(ref a00, ref a20); Swap(ref a01, ref a21); Swap(ref a02, ref a22); Swap(ref r0, ref r2);
                }
                else if (col == 1 && pivotRow == 2)
                {
                    Swap(ref a10, ref a20); Swap(ref a11, ref a21); Swap(ref a12, ref a22); Swap(ref r1, ref r2);
                }
            }

            if (col == 0)
            {
                var f1 = a10 / a00; a11 -= f1 * a01; a12 -= f1 * a02; r1 -= f1 * r0; a10 = 0;
                var f2 = a20 / a00; a21 -= f2 * a01; a22 -= f2 * a02; r2 -= f2 * r0; a20 = 0;
            }
            else if (col == 1)
            {
                var f2 = a21 / a11; a22 -= f2 * a12; r2 -= f2 * r1; a21 = 0;
            }
        }

        if (Math.Abs(a22) < 1e-14) { x = default; return false; }
        var z = r2 / a22;
        var y = (r1 - a12 * z) / a11;
        var xxv = (r0 - a01 * y - a02 * z) / a00;
        x = new Vec3(xxv, y, z);
        return true;
    }
}
