using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FaroArmReader;

internal sealed class AlignmentFile
{
    public int Version { get; set; } = 1;
    public string SavedAt { get; set; } = "";
    public string? ArmSerial { get; set; }
    public double ProbeDiameterMm { get; set; }
    public List<double[]> PlaneX { get; set; } = new();
    public List<double[]> PlaneY { get; set; } = new();
    public List<double[]> PlaneZ { get; set; } = new();
}

internal static class AlignmentStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Save(
        string path,
        IReadOnlyList<Vec3> planeX,
        IReadOnlyList<Vec3> planeY,
        IReadOnlyList<Vec3> planeZ,
        string? armSerial,
        double probeDiameterMm)
    {
        var file = new AlignmentFile
        {
            Version = 1,
            SavedAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
            ArmSerial = armSerial,
            ProbeDiameterMm = probeDiameterMm,
            PlaneX = planeX.Select(ToArr).ToList(),
            PlaneY = planeY.Select(ToArr).ToList(),
            PlaneZ = planeZ.Select(ToArr).ToList()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(file, JsonOpts));
    }

    public static bool TryLoad(
        string path,
        out List<Vec3> planeX,
        out List<Vec3> planeY,
        out List<Vec3> planeZ,
        out string? armSerial,
        out double probeDiameterMm,
        out string? error)
    {
        planeX = new(); planeY = new(); planeZ = new();
        armSerial = null; probeDiameterMm = 0; error = null;
        try
        {
            var file = JsonSerializer.Deserialize<AlignmentFile>(File.ReadAllText(path), JsonOpts);
            if (file is null || file.Version < 1)
            {
                error = "Unrecognized alignment file.";
                return false;
            }

            planeX = file.PlaneX.Select(FromArr).ToList();
            planeY = file.PlaneY.Select(FromArr).ToList();
            planeZ = file.PlaneZ.Select(FromArr).ToList();
            armSerial = file.ArmSerial;
            probeDiameterMm = file.ProbeDiameterMm;
            if (planeX.Count < 3 || planeY.Count < 3 || planeZ.Count < 3)
            {
                error = "File needs ≥3 points on each of X, Y, and Z planes.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static double[] ToArr(Vec3 v) => new[] { v.X, v.Y, v.Z };

    private static Vec3 FromArr(double[] a)
    {
        if (a is null || a.Length < 3) return new Vec3(0, 0, 0);
        return new Vec3(a[0], a[1], a[2]);
    }
}
