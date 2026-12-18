using System.ComponentModel;

namespace FaroArmReader;

internal enum ShotKind
{
    Point,
    PlaneX,
    PlaneY,
    PlaneZ,
    Hole,
    Distance,
    Angle,
    Circle,
    Sphere,
    Cylinder
}

internal sealed class ShotRow : INotifyPropertyChanged
{
    public int N { get; init; }
    public ShotKind Kind { get; init; } = ShotKind.Point;
    public DateTime When { get; init; }
    public double Xmm { get; init; }
    public double Ymm { get; init; }
    public double Zmm { get; init; }
    public double StepMm { get; init; }
    public double FromBaseMm { get; init; }

    public string Role => Kind switch
    {
        ShotKind.PlaneX => "X plane",
        ShotKind.PlaneY => "Y plane",
        ShotKind.PlaneZ => "Z plane",
        ShotKind.Hole => "Hole",
        ShotKind.Distance => "Distance",
        ShotKind.Angle => "Angle",
        ShotKind.Circle => "Circle",
        ShotKind.Sphere => "Sphere",
        ShotKind.Cylinder => "Cylinder",
        _ => "Point"
    };
    public string Time => When.ToString("HH:mm:ss");
    public string X => Format(Xmm);
    public string Y => Format(Ymm);
    public string Z => Format(Zmm);
    public string Step => Kind != ShotKind.Point || N == 1 ? "—" : Format(StepMm);
    public string FromBase => Format(FromBaseMm);

    public static bool UseInches { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh()
    {
        On(nameof(X)); On(nameof(Y)); On(nameof(Z));
        On(nameof(Step)); On(nameof(FromBase));
    }

    private static string Format(double mm) =>
        UseInches ? (mm / 25.4).ToString("0.0000") : mm.ToString("0.000");

    private void On(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
