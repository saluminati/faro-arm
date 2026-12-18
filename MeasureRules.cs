namespace FaroArmReader;

internal enum CompMethod
{
    Auto,
    SampledEndClick,
    Inside,
    Outside,
    None
}

internal enum CompEffect
{
    None,
    Diameter,
    Radius
}

internal enum DatumRole
{
    None,
    Planar,
    Linear
}

/// <summary>
/// Point counts, shortcuts, compensation, and datum eligibility from REVAMP-SPEC.
/// Written for this app. Not taken from CAM2 source.
/// </summary>
internal sealed record FeatureRule(
    string Id,
    string Name,
    int? Minimum,
    int? Recommended,
    bool NeedsProjection,
    DatumRole Datum,
    CompEffect Compensation,
    string? Key);

internal static class MeasureCatalog
{
    public static readonly FeatureRule[] All =
    [
        new("M-01", "Point", 1, 1, false, DatumRole.None, CompEffect.None, "F2"),
        new("M-02", "Plane", 3, 7, false, DatumRole.Planar, CompEffect.Radius, "F3"),
        new("M-03", "2D Line", 2, 5, true, DatumRole.Linear, CompEffect.None, "F4"),
        new("M-04", "Inspect Surface Point", 1, 1, false, DatumRole.None, CompEffect.Radius, "F5"),
        new("M-05", "Circle", 3, 7, true, DatumRole.Linear, CompEffect.Diameter, "F10"),
        new("M-06", "Cylinder", 6, 13, false, DatumRole.Linear, CompEffect.Diameter, "F11"),
        new("M-07", "Sphere", 4, 9, false, DatumRole.None, CompEffect.Diameter, "F12"),
        new("M-08", "Round Slot", 6, 13, true, DatumRole.Linear, CompEffect.Diameter, null),
        new("M-09", "Rectangular Slot", 6, 13, true, DatumRole.Linear, CompEffect.Diameter, null),
        new("M-10", "Ellipse", 5, 11, true, DatumRole.Linear, CompEffect.Diameter, null),
        new("M-11", "Cone", 6, 13, false, DatumRole.Linear, CompEffect.Diameter, null),
        new("M-12", "Torus", 8, 17, false, DatumRole.Planar, CompEffect.Diameter, null),
        new("M-13", "Paraboloid", 8, 17, false, DatumRole.None, CompEffect.Diameter, null),
        new("M-14", "3D Line", null, null, false, DatumRole.Linear, CompEffect.None, null),
        new("M-15", "Surface Edge", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-16", "Vector Point", null, null, false, DatumRole.None, CompEffect.Radius, null),
        new("M-17", "Home-in Point", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-18", "Single Point Circle", 1, 1, true, DatumRole.Linear, CompEffect.None, null),
        new("M-19", "Polyline", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-20", "Point Cloud", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-21", "Inspect Surface", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-22", "Length From Features", null, null, false, DatumRole.None, CompEffect.None, null),
        new("M-23", "Tube", null, null, false, DatumRole.None, CompEffect.Diameter, null),
        new("M-24", "Cross Section Scan", null, null, false, DatumRole.None, CompEffect.None, null),
    ];

    public static readonly string[] HomeMeasure =
    [
        "Plane", "Circle", "Point Cloud", "Inspect Surface", "Length From Features"
    ];

    public static FeatureRule? Find(string name) =>
        All.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static FeatureRule? ByKey(string key) =>
        All.FirstOrDefault(f => f.Key != null && f.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static bool CanSolve(FeatureRule rule, int count, bool hasProjection)
    {
        if (rule.NeedsProjection && !hasProjection) return false;
        if (rule.Minimum is null) return count > 0;
        return count >= rule.Minimum.Value;
    }

    public static string CountLabel(FeatureRule rule, int count)
    {
        if (rule.Minimum is null) return $"{count} point(s) taken";
        return $"{count} / {rule.Recommended} point(s), minimum {rule.Minimum}";
    }
}

internal static class ProbeCompensation
{
    public static double Apply(double raw, double probeDiameterMm, CompMethod method, CompEffect effect)
    {
        if (method == CompMethod.None || effect == CompEffect.None || probeDiameterMm <= 0)
            return raw;
        return effect switch
        {
            CompEffect.Diameter when method == CompMethod.Outside => raw - probeDiameterMm,
            CompEffect.Diameter => raw + probeDiameterMm,
            CompEffect.Radius when method == CompMethod.Outside => raw - probeDiameterMm / 2.0,
            CompEffect.Radius => raw + probeDiameterMm / 2.0,
            _ => raw
        };
    }

    /// <summary>Inside adds one selected diameter. Outside subtracts one. No card selected uses the driver diameter.</summary>
    public static double Apply(double raw, ProbeManager probes, double driverDiameterMm, CompMethod method, CompEffect effect) =>
        Apply(raw, probes.ActiveDiameter(driverDiameterMm), method, effect);
}

internal static class DatumRules
{
    public static bool CanBeDatum(FeatureRule rule) => rule.Datum != DatumRole.None;

    public static string Describe(FeatureRule rule) => rule.Datum switch
    {
        DatumRole.Planar => "planar datum",
        DatumRole.Linear => "linear datum",
        _ => "not a datum"
    };
}

internal sealed class FeatureCapture
{
    public FeatureRule? Active { get; private set; }
    public List<Vec3> Points { get; } = new();
    public bool Ended { get; private set; }
    public bool HasProjection { get; set; } = true;
    public CompMethod Method { get; set; } = CompMethod.Inside;

    public void Start(FeatureRule rule)
    {
        Active = rule;
        Points.Clear();
        Ended = false;
    }

    public bool Store(Vec3 ballCenter)
    {
        if (Active is null || Ended) return false;
        Points.Add(ballCenter);
        return true;
    }

    public bool DropLast()
    {
        if (Points.Count == 0) return false;
        Points.RemoveAt(Points.Count - 1);
        Ended = false;
        return true;
    }

    public void End() => Ended = true;

    public bool ApplyShortcut(string input, Vec3 ballCenter)
    {
        switch (input.Trim().ToLowerInvariant())
        {
            case "g":
            case "green":
                return Store(ballCenter);
            case "h":
            case "red":
                End();
                return true;
            case "backspace":
                return DropLast();
            default:
                return false;
        }
    }

    public bool Solved =>
        Active is not null && MeasureCatalog.CanSolve(Active, Points.Count, HasProjection);

    public double Compensated(double raw, double probeDiameterMm)
    {
        if (Active is null) return raw;
        var method = Method;
        if (method == CompMethod.Auto)
            method = CompMethod.Inside;
        if (method == CompMethod.SampledEndClick)
            method = Ended ? CompMethod.Inside : CompMethod.None;
        return ProbeCompensation.Apply(raw, probeDiameterMm, method, Active.Compensation);
    }
}

internal static class FeatureGeometry
{
    public static bool UsesFirstTwoAsAxis(FeatureRule rule) =>
        rule.Name is "2D Line" or "3D Line" or "Round Slot" or "Rectangular Slot" or "Cylinder";

    public static bool TryAxis(IReadOnlyList<Vec3> points, out Vec3 direction)
    {
        direction = default;
        if (points.Count < 2) return false;
        var d = points[1] - points[0];
        if (d.Length < 1e-9) return false;
        direction = d.Normalized();
        return true;
    }

    /// <summary>Length of a cylinder, slot, or line is the span of the hits along the axis, not a fitted height.</summary>
    public static double Span(IReadOnlyList<Vec3> points)
    {
        if (!TryAxis(points, out var axis)) return 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        var origin = points[0];
        foreach (var p in points)
        {
            var t = Vec3.Dot(p - origin, axis);
            if (t < min) min = t;
            if (t > max) max = t;
        }
        return max - min;
    }
}

internal enum RibbonTab
{
    Home,
    Measure,
    Extract
}

internal readonly record struct DeviationMark(bool InTolerance, string Glyph, string ColorName);

internal static class ReadoutMarks
{
    public static DeviationMark Triangle(bool inTolerance) =>
        inTolerance
            ? new(true, "▼", "blue")
            : new(false, "▲", "red");
}

/// <summary>Which ribbon commands are showing. The window paints this; tests call it directly.</summary>
internal sealed class RibbonState
{
    public static readonly string[] BottomTabs =
    [
        "Feature Information", "Measurement Data", "Messages"
    ];

    public static readonly string[] MeasureCommands =
    [
        "Plane", "Inspect Surface Point", "Surface Edge", "2D Line", "Inspect Surface",
        "Point", "Point Cloud", "Cylinder", "Cone", "Ellipse", "Circle", "Torus",
        "Round Slot", "Sphere", "Tube", "Rectangular Slot", "Cross Section Scan",
        "3D Line", "Paraboloid", "Single Point Circle", "Polyline", "Length From Features"
    ];

    public static readonly string[] ExtractTools = ["Rectangle", "Lasso", "Polygon", "Brush"];

    public RibbonTab Tab { get; private set; } = RibbonTab.Home;

    public void Show(string tab)
    {
        Tab = tab switch
        {
            "Measure" => RibbonTab.Measure,
            "Extract" => RibbonTab.Extract,
            _ => RibbonTab.Home
        };
    }

    public IReadOnlyList<string> Commands => Tab switch
    {
        RibbonTab.Measure => MeasureCommands,
        RibbonTab.Extract => ExtractTools,
        _ => MeasureCatalog.HomeMeasure
    };
}
