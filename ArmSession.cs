using FaroArm;
using FaroArm.Interfaces;

namespace FaroArmReader;

/// <summary>One sample from the FaroArm USB driver. Positions are millimetres, angles are degrees.</summary>
internal sealed class Pose
{
    public double X, Y, Z, A, B, C;
    public double[] Angles { get; } = new double[7];
    public int Buttons;
    public bool Steady;
    public bool EncodersReferenced;
    public long Count;
}

/// <summary>
/// Subscribes to FaroArm Manager (USB driver). Callback samples are copied under a lock;
/// the UI polls the latest sample on a timer. No CAM2 process or license is involved.
/// </summary>
internal sealed class ArmSession : IDisposable
{
    private readonly object _gate = new();
    private IFaroArm? _arm;
    private Pose? _latest;
    private long _count;

    public string Serial { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string DriverVersion { get; private set; } = "";
    public string Firmware { get; private set; } = "";
    public int EncoderCount { get; private set; }
    public string ProbeSummary { get; private set; } = "";
    /// <summary>Active hard-probe ball diameter in mm (0 if unknown).</summary>
    public double ProbeDiameterMm { get; private set; }
    public string? Error { get; private set; }

    public void Start()
    {
        var factory = new FaroArmInterfaceFactory();
        IFaroArmManager manager = factory.CreateIFaroArmManager();
        try { DriverVersion = manager.GetFaroArmDriverVersion()?.Trim() ?? ""; }
        catch { DriverVersion = ""; }

        manager.Connect();
        _arm = manager.GetFirstDetectedFaroArm();
        if (_arm is null)
        {
            Error = "FaroArm Manager is running, but no Gage / FaroArm is connected over USB.";
            return;
        }

        Serial = _arm.SerialNumber?.Trim() ?? "";
        Model = _arm.ArmModel.ToString();
        EncoderCount = _arm.EncoderCount;
        try { Firmware = _arm.FirmwareVersion.ToString("0.###"); }
        catch { Firmware = ""; }

        ProbeSummary = ReadProbe(_arm);

        _arm.FaroArmUpdate += OnUpdate;
        _arm.EnableFaroArmUpdates(true);
    }

    private string ReadProbe(IFaroArm arm)
    {
        try
        {
            var probe = arm.GetProbe();
            if (probe is null) return "";
            ProbeDiameterMm = probe.Diameter;
            var name = string.IsNullOrWhiteSpace(probe.ProbeName) ? probe.ProbeModel.ToString() : probe.ProbeName.Trim();
            return $"{name}  Ø {probe.Diameter:0.###} mm";
        }
        catch
        {
            ProbeDiameterMm = 0;
            return "";
        }
    }

    public bool TryCopyLatest(Pose into)
    {
        lock (_gate)
        {
            if (_latest is null) return false;
            into.X = _latest.X; into.Y = _latest.Y; into.Z = _latest.Z;
            into.A = _latest.A; into.B = _latest.B; into.C = _latest.C;
            for (var i = 0; i < 7; i++) into.Angles[i] = _latest.Angles[i];
            into.Buttons = _latest.Buttons;
            into.Steady = _latest.Steady;
            into.EncodersReferenced = _latest.EncodersReferenced;
            into.Count = _latest.Count;
            return true;
        }
    }

    private void OnUpdate(object? sender, FaroArmUpdateEventArgs e)
    {
        var u = e.FaroArmUpdate;
        lock (_gate)
        {
            _latest ??= new Pose();
            _latest.X = u.X; _latest.Y = u.Y; _latest.Z = u.Z;
            _latest.A = u.A; _latest.B = u.B; _latest.C = u.C;
            _latest.Angles[0] = u.Angle1;
            _latest.Angles[1] = u.Angle2;
            _latest.Angles[2] = u.Angle3;
            _latest.Angles[3] = u.Angle4;
            _latest.Angles[4] = u.Angle5;
            _latest.Angles[5] = u.Angle6;
            _latest.Angles[6] = u.Angle7;
            _latest.Buttons = u.Buttons;
            _latest.Steady = u.ArmAtRest;
            _latest.EncodersReferenced = u.EncodersReferenced;
            _latest.Count = ++_count;
        }
    }

    public void Dispose()
    {
        if (_arm is null) return;
        try { _arm.EnableFaroArmUpdates(false); } catch { /* driver may already be gone */ }
        try { _arm.FaroArmUpdate -= OnUpdate; } catch { /* ignore */ }
        _arm = null;
    }
}
