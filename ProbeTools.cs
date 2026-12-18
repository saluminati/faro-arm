using System.IO;
using System.Text.Json;

namespace FaroArmReader;

internal enum ProbeKind
{
    IProbe,
    TouchProbe,
    LaserLine,
    CustomM4
}

internal enum ProbeCalibration
{
    Hole,
    Plane,
    Sphere
}

internal sealed record ProbeTool(
    string Id,
    string Name,
    double DiameterMm,
    ProbeKind Kind,
    string PhotoPath,
    ProbeCalibration Calibration);

internal static class ProbeToolCatalog
{
    public const string ThinStylusNote = "Sphere is recommended for a thin 1 mm stylus.";

    public static readonly ProbeTool[] BuiltIn =
    [
        new("iprobe-3", "3mm iProbe", 3.0, ProbeKind.IProbe, "probe-images/cards/3mm-iprobe.png", ProbeCalibration.Hole),
        new("iprobe-6", "6mm iProbe", 5.9998, ProbeKind.IProbe, "probe-images/cards/6mm-iprobe.png", ProbeCalibration.Hole),
        new("touch", "Touch probe", 2.0, ProbeKind.TouchProbe, "probe-images/cards/touch-probe.png", ProbeCalibration.Hole),
        new("laser-line", "Laser line probe", 0, ProbeKind.LaserLine, "probe-images/cards/laser-line-probe.png", ProbeCalibration.Hole),
    ];

    public static ProbeCalibration RecommendedCalibration(double diameterMm) =>
        diameterMm > 0 && diameterMm <= 1.0 ? ProbeCalibration.Sphere : ProbeCalibration.Hole;

    public static ProbeTool Custom(string name, double diameterMm)
    {
        var label = string.IsNullOrWhiteSpace(name) ? "Custom M4" : name.Trim();
        var id = "custom-" + Guid.NewGuid().ToString("N");
        return new(id, label, diameterMm, ProbeKind.CustomM4, "probe-images/cards/custom-m4.jpg", RecommendedCalibration(diameterMm));
    }
}

internal sealed class ProbeManager
{
    private readonly List<ProbeTool> _custom = new();
    private string? _selectedId;

    public ProbeManager()
    {
    }

    public static string DefaultStorePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GhulamQadir", "probe-tools.json");

    public IReadOnlyList<ProbeTool> Tools => ProbeToolCatalog.BuiltIn.Concat(_custom).ToArray();

    public ProbeTool? Selected => Tools.FirstOrDefault(t => t.Id == _selectedId);

    public void Select(string? id)
    {
        _selectedId = id is not null && Tools.Any(t => t.Id == id) ? id : null;
    }

    public ProbeTool AddCustom(string name, double diameterMm)
    {
        var tool = ProbeToolCatalog.Custom(name, diameterMm);
        _custom.Add(tool);
        _selectedId = tool.Id;
        return tool;
    }

    public double ActiveDiameter(double driverDiameterMm) =>
        Selected is null ? driverDiameterMm : Selected.DiameterMm;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new ProbeStore
        {
            SelectedId = _selectedId,
            Custom = _custom.Select(t => new StoredProbe
            {
                Id = t.Id,
                Name = t.Name,
                DiameterMm = t.DiameterMm,
                Calibration = t.Calibration.ToString()
            }).ToList()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(file));
    }

    public static ProbeManager Load(string path)
    {
        var manager = new ProbeManager();
        if (!File.Exists(path)) return manager;
        ProbeStore? file;
        try
        {
            file = JsonSerializer.Deserialize<ProbeStore>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return manager;
        }
        if (file?.Custom is not null)
        {
            foreach (var item in file.Custom)
            {
                if (!Enum.TryParse<ProbeCalibration>(item.Calibration, out var calibration))
                    calibration = ProbeToolCatalog.RecommendedCalibration(item.DiameterMm);
                manager._custom.Add(new ProbeTool(
                    item.Id,
                    item.Name,
                    item.DiameterMm,
                    ProbeKind.CustomM4,
                    "probe-images/cards/custom-m4.jpg",
                    calibration));
            }
        }
        manager.Select(file?.SelectedId);
        return manager;
    }

    private sealed class ProbeStore
    {
        public string? SelectedId { get; set; }
        public List<StoredProbe> Custom { get; set; } = new();
    }

    private sealed class StoredProbe
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public double DiameterMm { get; set; }
        public string Calibration { get; set; } = "";
    }
}
