using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FaroArmReader;

public partial class MainWindow : Window
{
    private static readonly string[] JointNames =
    [
        "1  Base",
        "2  Shoulder",
        "3  Elbow",
        "4  Wrist",
        "5  Forearm roll",
        "6  Probe pitch",
        "7  Probe roll",
    ];

    private readonly ArmSession _session = new();
    private readonly Pose _pose = new();
    private readonly ObservableCollection<ShotRow> _shots = new();
    private readonly List<Point> _trail = new();
    private readonly TextBlock[] _jointValues = new TextBlock[7];
    private readonly Border[] _jointMarks = new Border[7];

    private bool _inches;
    private bool _relative;
    private double _zeroX, _zeroY, _zeroZ;
    private bool _buttonWasDown;
    private DateTime _lastCapture = DateTime.MinValue;
    private long _rateCount;
    private DateTime _rateAt = DateTime.UtcNow;
    private double _hz;
    private bool _havePose;
    private Point _lastTrail = new(double.NaN, double.NaN);

    private ShotKind? _collectPlane; // null = record points; else collect for that feature
    private readonly List<Vec3> _planeX = new();
    private readonly List<Vec3> _planeY = new();
    private readonly List<Vec3> _planeZ = new();
    private readonly List<Vec3> _holePts = new();
    private readonly List<Vec3> _circlePts = new();
    private readonly List<Vec3> _spherePts = new();
    private readonly List<Vec3> _cylinderPts = new();
    private readonly List<Vec3> _distancePts = new();
    private readonly List<Vec3> _anglePts = new();
    private DatumFrame? _datum;
    private readonly FeatureCapture _capture = new();
    private readonly RibbonState _ribbon = new();
    private readonly ProbeManager _probes = ProbeManager.Load(ProbeManager.DefaultStorePath);

    public MainWindow()
    {
        InitializeComponent();
        PointsGrid.ItemsSource = _shots;
        BuildJoints();
        ShowRibbon("Home");
        ShowActiveProbe();
        RefreshReadout();
        Loaded += OnLoaded;
        Closed += (_, _) => _session.Dispose();
    }

    private void BuildJoints()
    {
        for (var i = 0; i < 7; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });

            var name = new TextBlock
            {
                Text = JointNames[i],
                Foreground = (Brush)FindResource("Muted"),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13
            };
            var track = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x3A, 0x48)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var mark = new Border
            {
                Width = 8,
                Height = 14,
                CornerRadius = new CornerRadius(2),
                Background = (Brush)FindResource("Accent"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Child = mark;
            var val = new TextBlock
            {
                Text = "—",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(val, 2);
            row.Children.Add(name);
            row.Children.Add(track);
            row.Children.Add(val);
            JointPanel.Children.Add(row);
            _jointValues[i] = val;
            _jointMarks[i] = mark;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Task.Run(() => _session.Start());
        }
        catch (Exception ex)
        {
            SerialText.Text = "Not connected";
            Banner.Visibility = Visibility.Visible;
            Banner.Text = "Could not reach the arm. Start FaroArm Manager, connect the device, then reopen this window. " + ex.Message;
            return;
        }

        if (_session.Error is not null)
        {
            SerialText.Text = "No arm";
            Banner.Visibility = Visibility.Visible;
            Banner.Text = _session.Error;
            return;
        }

        SerialText.Text = string.IsNullOrWhiteSpace(_session.Serial)
            ? "Connected"
            : "S/N  " + _session.Serial;

        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(_session.Model)) bits.Add(_session.Model);
        if (_session.EncoderCount > 0) bits.Add(_session.EncoderCount + " encoders");
        if (!string.IsNullOrWhiteSpace(_session.ProbeSummary)) bits.Add(_session.ProbeSummary);
        if (!string.IsNullOrWhiteSpace(_session.Firmware)) bits.Add("FW " + _session.Firmware);
        if (!string.IsNullOrWhiteSpace(_session.DriverVersion)) bits.Add("driver " + _session.DriverVersion);
        DeviceText.Text = string.Join("  ·  ", bits);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
    }

    private void Refresh()
    {
        if (!_session.TryCopyLatest(_pose))
        {
            if ((DateTime.UtcNow - _rateAt).TotalSeconds > 3 && !_havePose)
            {
                Banner.Visibility = Visibility.Visible;
                Banner.Text = "Connected to FaroArm Manager, but no position is arriving. Check the arm is powered and Device Manager shows FaroArm Edge without an error.";
            }
            return;
        }

        _havePose = true;
        Banner.Visibility = Visibility.Collapsed;

        var now = DateTime.UtcNow;
        var elapsed = (now - _rateAt).TotalSeconds;
        if (elapsed >= 0.5)
        {
            _hz = (_pose.Count - _rateCount) / elapsed;
            _rateCount = _pose.Count;
            _rateAt = now;
            RateText.Text = _hz.ToString("0") + " Hz";
        }

        var display = DisplayPoint(_pose.X, _pose.Y, _pose.Z);
        XValue.Text = Fmt(display.X);
        YValue.Text = Fmt(display.Y);
        ZValue.Text = Fmt(display.Z);
        var unit = _inches ? "in" : "mm";
        XUnit.Text = YUnit.Text = ZUnit.Text = unit;
        AValue.Text = _pose.A.ToString("0.00") + "°";
        BValue.Text = _pose.B.ToString("0.00") + "°";
        CValue.Text = _pose.C.ToString("0.00") + "°";

        var fromOrigin = Math.Sqrt(display.X * display.X + display.Y * display.Y + display.Z * display.Z);
        FromBaseText.Text = (_datum is null ? "From base   " : "From datum 0   ") + Fmt(fromOrigin) + " " + unit;
        var lastPoint = _shots.LastOrDefault(s => s.Kind == ShotKind.Point);
        if (lastPoint is not null)
        {
            var step = Dist(display.X, display.Y, display.Z, lastPoint.Xmm, lastPoint.Ymm, lastPoint.Zmm);
            FromLastText.Text = "From last point   " + Fmt(step) + " " + unit;
        }
        else
        {
            FromLastText.Text = "From last point   —";
        }

        for (var i = 0; i < 7; i++)
        {
            var a = _pose.Angles[i];
            _jointValues[i].Text = a.ToString("0.00") + "°";
            var t = (Math.Clamp(a, -180, 180) + 180) / 360.0;
            _jointMarks[i].HorizontalAlignment = HorizontalAlignment.Left;
            _jointMarks[i].Margin = new Thickness(t * Math.Max(0, _jointMarks[i].Parent is Border b ? b.ActualWidth - 8 : 0), 0, 0, 0);
        }

        PaintStatus();

        var down = _pose.Buttons > 0;
        if (down && !_buttonWasDown)
            Capture(_pose);
        _buttonWasDown = down;

        var tip = new Point(_pose.X, _pose.Y);
        if (double.IsNaN(_lastTrail.X) || Dist(tip.X, tip.Y, 0, _lastTrail.X, _lastTrail.Y, 0) > 0.4)
        {
            _trail.Add(tip);
            if (_trail.Count > 400) _trail.RemoveAt(0);
            _lastTrail = tip;
        }

        // Top view stays in arm XY so tip trail and plane hits share one space.
        var mapShots = new List<Point>();
        foreach (var s in _shots)
        {
            if (s.Kind == ShotKind.Point && _datum is not null)
            {
                var arm = _datum.ToArm(new Vec3(s.Xmm, s.Ymm, s.Zmm));
                mapShots.Add(new Point(arm.X, arm.Y));
            }
            else
            {
                mapShots.Add(new Point(s.Xmm, s.Ymm));
            }
        }
        Map.Set(_trail, mapShots, tip, _inches);
    }

    private Vec3 DisplayPoint(double ax, double ay, double az)
    {
        if (_datum is not null)
        {
            var d = _datum.ToDatum(new Vec3(ax, ay, az));
            if (_relative) return new Vec3(d.X - _zeroX, d.Y - _zeroY, d.Z - _zeroZ);
            return d;
        }

        return new Vec3(
            ax - (_relative ? _zeroX : 0),
            ay - (_relative ? _zeroY : 0),
            az - (_relative ? _zeroZ : 0));
    }

    private void PaintStatus()
    {
        if (_pose.Steady)
        {
            SteadyText.Text = "Steady";
            SteadyPill.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x3D, 0x32));
            SteadyText.Foreground = (Brush)FindResource("Ok");
        }
        else
        {
            SteadyText.Text = "Moving";
            SteadyPill.Background = new SolidColorBrush(Color.FromRgb(0x36, 0x2A, 0x12));
            SteadyText.Foreground = (Brush)FindResource("Warn");
        }

        if (_pose.EncodersReferenced)
        {
            EncText.Text = "Encoders OK";
            EncPill.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x3D, 0x32));
            EncText.Foreground = (Brush)FindResource("Ok");
        }
        else
        {
            EncText.Text = "Reference encoders";
            EncPill.Background = new SolidColorBrush(Color.FromRgb(0x3D, 0x28, 0x14));
            EncText.Foreground = (Brush)FindResource("Warn");
            Banner.Visibility = Visibility.Visible;
            Banner.Text = "Move every joint out of its parked position once. Until the encoders are referenced, X Y Z are not trustworthy.";
        }

        if (_pose.Buttons > 0)
        {
            BtnText.Text = "Button pressed";
            BtnPill.Background = new SolidColorBrush(Color.FromRgb(0x3D, 0x18, 0x18));
            BtnText.Foreground = (Brush)FindResource("Hot");
        }
        else
        {
            BtnText.Text = "Button released";
            BtnPill.Background = new SolidColorBrush(Color.FromRgb(0x24, 0x31, 0x40));
            BtnText.Foreground = (Brush)FindResource("Text");
        }
    }

    private void Capture(Pose p)
    {
        var now = DateTime.Now;
        if ((now - _lastCapture).TotalMilliseconds < 250) return;
        _lastCapture = now;

        if (_capture.Active is not null && !_capture.Ended)
        {
            var armPoint = new Vec3(p.X, p.Y, p.Z);
            _capture.Store(armPoint);
            var featureRow = new ShotRow
            {
                N = _capture.Points.Count,
                Kind = ShotKind.Point,
                When = now,
                Xmm = p.X,
                Ymm = p.Y,
                Zmm = p.Z,
                StepMm = 0,
                FromBaseMm = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z)
            };
            _shots.Add(featureRow);
            PointsGrid.ScrollIntoView(featureRow);
            RefreshReadout();
            return;
        }

        if (_collectPlane is ShotKind collectKind && collectKind != ShotKind.Point)
        {
            var arm = new Vec3(p.X, p.Y, p.Z);
            switch (collectKind)
            {
                case ShotKind.PlaneX: _planeX.Add(arm); break;
                case ShotKind.PlaneY: _planeY.Add(arm); break;
                case ShotKind.PlaneZ: _planeZ.Add(arm); break;
                case ShotKind.Hole: _holePts.Add(arm); break;
                case ShotKind.Circle: _circlePts.Add(arm); break;
                case ShotKind.Sphere: _spherePts.Add(arm); break;
                case ShotKind.Cylinder: _cylinderPts.Add(arm); break;
                case ShotKind.Distance: _distancePts.Add(arm); break;
                case ShotKind.Angle: _anglePts.Add(arm); break;
            }

            var row = new ShotRow
            {
                N = CountFor(collectKind),
                Kind = collectKind,
                When = now,
                Xmm = p.X,
                Ymm = p.Y,
                Zmm = p.Z,
                StepMm = 0,
                FromBaseMm = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z)
            };
            _shots.Add(row);
            PointsGrid.ScrollIntoView(row);
            UpdateDatumUi();

            if (collectKind == ShotKind.Distance && _distancePts.Count >= 2)
                FinishDistance();
            else if (collectKind == ShotKind.Angle && _anglePts.Count >= 3)
                FinishAngle();
            return;
        }

        var display = DisplayPoint(p.X, p.Y, p.Z);
        double step = 0;
        var prev = _shots.LastOrDefault(s => s.Kind == ShotKind.Point);
        if (prev is not null)
            step = Dist(display.X, display.Y, display.Z, prev.Xmm, prev.Ymm, prev.Zmm);

        var pointN = _shots.Count(s => s.Kind == ShotKind.Point) + 1;
        var measured = new ShotRow
        {
            N = pointN,
            Kind = ShotKind.Point,
            When = now,
            Xmm = display.X,
            Ymm = display.Y,
            Zmm = display.Z,
            StepMm = step,
            FromBaseMm = Math.Sqrt(display.X * display.X + display.Y * display.Y + display.Z * display.Z)
        };
        _shots.Add(measured);
        PointsGrid.ScrollIntoView(measured);
    }

    private int CountFor(ShotKind kind) => kind switch
    {
        ShotKind.PlaneX => _planeX.Count,
        ShotKind.PlaneY => _planeY.Count,
        ShotKind.PlaneZ => _planeZ.Count,
        ShotKind.Hole => _holePts.Count,
        ShotKind.Circle => _circlePts.Count,
        ShotKind.Sphere => _spherePts.Count,
        ShotKind.Cylinder => _cylinderPts.Count,
        ShotKind.Distance => _distancePts.Count,
        ShotKind.Angle => _anglePts.Count,
        _ => 0
    };

    private void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (_havePose) Capture(_pose);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Space || e.Key == Key.G) && _havePose)
        {
            Capture(_pose);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.H)
        {
            _capture.End();
            RefreshReadout();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back)
        {
            _capture.DropLast();
            RefreshReadout();
            e.Handled = true;
            return;
        }

        var key = e.Key switch
        {
            Key.F2 => "F2",
            Key.F3 => "F3",
            Key.F4 => "F4",
            Key.F5 => "F5",
            Key.F10 => "F10",
            Key.F11 => "F11",
            Key.F12 => "F12",
            _ => null
        };
        if (key is null) return;
        var rule = MeasureCatalog.ByKey(key);
        if (rule is not null) BeginFeature(rule);
        e.Handled = true;
    }

    private void Feature_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string name) return;
        var rule = MeasureCatalog.Find(name);
        if (rule is not null) BeginFeature(rule);
    }

    private void Ribbon_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tab) ShowRibbon(tab);
    }

    private void BeginFeature(FeatureRule rule)
    {
        _collectPlane = null;
        _capture.HasProjection = ProjectionCheck.IsChecked == true;
        _capture.Method = CompMethodBox.SelectedIndex switch
        {
            1 => CompMethod.Outside,
            2 => CompMethod.None,
            3 => CompMethod.Auto,
            4 => CompMethod.SampledEndClick,
            _ => CompMethod.Inside
        };
        _capture.Start(rule);
        GuidanceText.Text = "Green / G stores the ball center. Red / H ends the feature. Backspace drops the last point.";
        ReadoutGuide.Text = GuidanceText.Text;
        if (!DatumRules.CanBeDatum(rule))
            DatumStatusText.Text = $"{rule.Name} is {DatumRules.Describe(rule)}.";
        RefreshReadout();
        UpdateDatumUi();
    }

    private void ShowRibbon(string tab)
    {
        _ribbon.Show(tab);
        HomeRibbon.Visibility = tab == "Home" ? Visibility.Visible : Visibility.Collapsed;
        MeasureRibbon.Visibility = tab == "Measure" ? Visibility.Visible : Visibility.Collapsed;
        ExtractRibbon.Visibility = tab == "Extract" ? Visibility.Visible : Visibility.Collapsed;
        RibbonLabel.Text = tab;
        FillTree();
    }

    private void FillTree()
    {
        FeatureTree.Items.Clear();
        FeatureTree.Items.Add(TreeRow("World", "#333333"));
        FeatureTree.Items.Add(TreeRow("Plane 1", "#D32F2F"));
        FeatureTree.Items.Add(TreeRow("Plane 2", "#2E7D32"));
        FeatureTree.Items.Add(TreeRow("Plane 3", "#1565C0"));
        if (_capture.Active is { } active)
            FeatureTree.Items.Add(TreeRow($"{active.Name}  ·  {DatumRules.Describe(active)}", "#333333"));
    }

    private static TextBlock TreeRow(string text, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        return new TextBlock { Text = text, Foreground = new SolidColorBrush(color), Margin = new Thickness(4, 2, 0, 2) };
    }

    private double ProbeDiameter() => _probes.ActiveDiameter(_session.ProbeDiameterMm);

    private void ShowActiveProbe()
    {
        var tool = _probes.Selected;
        if (tool is null)
        {
            ActiveProbeText.Text = "Driver diameter";
            ProbeDiameterBox.Text = _session.ProbeDiameterMm > 0
                ? _session.ProbeDiameterMm.ToString("0.####", CultureInfo.InvariantCulture)
                : "";
        }
        else
        {
            var size = tool.DiameterMm > 0 ? $"Ø {tool.DiameterMm:0.####} mm" : "no ball";
            ActiveProbeText.Text = $"{tool.Name} · {size}";
            ProbeDiameterBox.Text = tool.DiameterMm > 0
                ? tool.DiameterMm.ToString("0.####", CultureInfo.InvariantCulture)
                : "0";
        }

        var tip = ProbeDiameter();
        if (tip > 0)
            HoleCompensateCheck.Content = $"Compensate probe tip Ø {tip:0.###} mm";
    }

    private void ProbeManage_Click(object sender, RoutedEventArgs e)
    {
        RebuildProbeCards();
        ProbePicker.IsOpen = true;
    }

    private void SelectProbe_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            _probes.Select(id);
        _probes.Save(ProbeManager.DefaultStorePath);
        ShowActiveProbe();
        ProbePicker.IsOpen = false;
    }

    private void ClearProbe_Click(object sender, RoutedEventArgs e)
    {
        _probes.Select(null);
        _probes.Save(ProbeManager.DefaultStorePath);
        ShowActiveProbe();
        ProbePicker.IsOpen = false;
    }

    private void AddCustomTip_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(CustomTipDiameter.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var diameter) || diameter <= 0)
            return;
        _probes.AddCustom(CustomTipName.Text, diameter);
        _probes.Save(ProbeManager.DefaultStorePath);
        ShowActiveProbe();
        RebuildProbeCards();
    }

    private void RebuildProbeCards()
    {
        ProbeCardPanel.Children.Clear();
        foreach (var tool in _probes.Tools)
        {
            var selected = _probes.Selected?.Id == tool.Id;
            var photo = new Image { Width = 88, Height = 64, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 4) };
            var path = ResolvePhoto(tool.PhotoPath);
            if (path is not null)
                photo.Source = new BitmapImage(new Uri(path));
            var size = tool.DiameterMm > 0 ? $"Ø {tool.DiameterMm:0.####} mm" : "no ball";
            var card = new Button
            {
                Tag = tool.Id,
                Width = 140,
                Margin = new Thickness(0, 0, 8, 8),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(0x12, 0x8C, 0x8C) : Color.FromRgb(0xCC, 0xCC, 0xCC)),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Content = new StackPanel
                {
                    Children =
                    {
                        photo,
                        new TextBlock { Text = tool.Name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = size, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) }
                    }
                }
            };
            card.Click += SelectProbe_Click;
            ProbeCardPanel.Children.Add(card);
        }
    }

    private static string? ResolvePhoto(string relative)
    {
        var file = relative.Replace('/', Path.DirectorySeparatorChar);
        var beside = Path.Combine(AppContext.BaseDirectory, file);
        if (File.Exists(beside)) return beside;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "docs", file);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private void RefreshReadout()
    {
        var rule = _capture.Active;
        if (rule is null)
        {
            ReadoutTitle.Text = "No feature open";
            ReadoutCount.Text = "Green / G stores a point";
            ReadoutValue.Text = "—";
            ReadoutTri.Text = "";
            return;
        }

        var n = _capture.Points.Count;
        ReadoutTitle.Text = rule.Name;
        var span = FeatureGeometry.UsesFirstTwoAsAxis(rule) ? FeatureGeometry.Span(_capture.Points) : 0;
        ReadoutCount.Text = span > 0
            ? $"{rule.Name} 1: {n} point(s) taken.  Length {span:0.000} mm"
            : $"{rule.Name} 1: {n} point(s) taken.";
        var solved = _capture.Solved;
        ReadoutValue.Text = !solved || rule.Compensation == CompEffect.None || span <= 0
            ? (solved ? "Ready" : MeasureCatalog.CountLabel(rule, n))
            : _capture.Compensated(span, ProbeDiameter()).ToString("0.000");
        FillTree();
        var inTol = solved && (rule.Recommended is null || n >= rule.Recommended);
        var mark = ReadoutMarks.Triangle(inTol);
        ReadoutTri.Text = solved ? mark.Glyph : "";
        ReadoutTri.Foreground = mark.ColorName == "blue"
            ? new SolidColorBrush(Color.FromRgb(0x1E, 0x6F, 0xD9))
            : new SolidColorBrush(Color.FromRgb(0xD0, 0x3A, 0x3A));
    }

    private void PlaneX_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.PlaneX);
    private void PlaneY_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.PlaneY);
    private void PlaneZ_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.PlaneZ);
    private void Hole_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Hole);
    private void Circle_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Circle);
    private void Sphere_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Sphere);
    private void Cylinder_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Cylinder);
    private void Distance_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Distance);
    private void Angle_Click(object sender, RoutedEventArgs e) => ToggleCollect(ShotKind.Angle);

    private void ToggleCollect(ShotKind plane)
    {
        _collectPlane = _collectPlane == plane ? null : plane;
        _relative = false;
        UpdateDatumUi();
    }

    private void FinishDistance()
    {
        var dist = FeatureFits.Distance(_distancePts[0], _distancePts[1]);
        var unit = _inches ? "in" : "mm";
        double S(double mm) => _inches ? mm / 25.4 : mm;
        DistAngleResultText.Foreground = (Brush)FindResource("Ok");
        DistAngleResultText.Text = $"Distance  {S(dist.LengthMm):0.000} {unit}";
        _distancePts.Clear();
        _collectPlane = null;
        UpdateDatumUi();
    }

    private void FinishAngle()
    {
        if (!FeatureFits.TryAngle(_anglePts[0], _anglePts[1], _anglePts[2], out var ang, out var error))
        {
            DistAngleResultText.Foreground = (Brush)FindResource("Warn");
            DistAngleResultText.Text = error ?? "Angle failed.";
        }
        else
        {
            DistAngleResultText.Foreground = (Brush)FindResource("Ok");
            DistAngleResultText.Text = $"Angle at vertex  {ang.Degrees:0.00}°";
        }

        _anglePts.Clear();
        _collectPlane = null;
        UpdateDatumUi();
    }

    private void ClearDistAngle_Click(object sender, RoutedEventArgs e)
    {
        _distancePts.Clear();
        _anglePts.Clear();
        if (_collectPlane is ShotKind.Distance or ShotKind.Angle) _collectPlane = null;
        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            if (_shots[i].Kind is ShotKind.Distance or ShotKind.Angle) _shots.RemoveAt(i);
        }
        DistAngleResultText.Foreground = (Brush)FindResource("Muted");
        DistAngleResultText.Text = "Distance: 2 points. Angle: 3 points with the vertex in the middle.";
        UpdateDatumUi();
    }

    private void FitGeom_Click(object sender, RoutedEventArgs e)
    {
        ShotKind? kind =
            _collectPlane is ShotKind.Hole or ShotKind.Circle or ShotKind.Sphere or ShotKind.Cylinder
                ? _collectPlane
                : _holePts.Count >= 3 ? ShotKind.Hole
                : _circlePts.Count >= 3 ? ShotKind.Circle
                : _spherePts.Count >= 4 ? ShotKind.Sphere
                : _cylinderPts.Count >= 6 ? ShotKind.Cylinder
                : null;

        if (kind is null)
        {
            HoleResultText.Foreground = (Brush)FindResource("Warn");
            HoleResultText.Text = "Select hole / circle / sphere / cylinder and collect enough points first.";
            return;
        }

        switch (kind.Value)
        {
            case ShotKind.Hole: FitCircleLike(_holePts, addTip: true, label: "Hole ID"); break;
            case ShotKind.Circle: FitCircleLike(_circlePts, addTip: false, label: "Circle OD"); break;
            case ShotKind.Sphere: FitSphere(); break;
            case ShotKind.Cylinder: FitCylinder(); break;
        }
    }

    private void FitCircleLike(List<Vec3> pts, bool addTip, string label)
    {
        if (!CircleFit.TryFit(pts, out var circle, out var error))
        {
            HoleResultText.Foreground = (Brush)FindResource("Warn");
            HoleResultText.Text = error ?? "Fit failed.";
            return;
        }

        _collectPlane = null;
        var tip = ProbeDiameter();
        var compensate = HoleCompensateCheck.IsChecked == true && tip > 0;
        var method = compensate ? (addTip ? CompMethod.Inside : CompMethod.Outside) : CompMethod.None;
        var diameter = ProbeCompensation.Apply(circle.DiameterMm, tip, method, CompEffect.Diameter);
        var unit = _inches ? "in" : "mm";
        double S(double mm) => _inches ? mm / 25.4 : mm;
        var centerDisp = _datum is null ? circle.Center : _datum.ToDatum(circle.Center);
        var tipNote = !compensate
            ? "tip-center path"
            : addTip
                ? $"tip path {S(circle.DiameterMm):0.000} + probe Ø {S(tip):0.000}"
                : $"tip path {S(circle.DiameterMm):0.000} − probe Ø {S(tip):0.000}";

        HoleResultText.Foreground = (Brush)FindResource("Ok");
        HoleResultText.Text =
            $"{label}  Ø {S(diameter):0.000} {unit}  ({tipNote})" +
            $"  ·  R {S(diameter / 2):0.000}  ·  RMS {S(circle.RmsMm):0.000}  ·  {circle.PointCount} pts" +
            $"  ·  center ({Fmt(centerDisp.X)}, {Fmt(centerDisp.Y)}, {Fmt(centerDisp.Z)})";
        UpdateDatumUi();
    }

    private void FitSphere()
    {
        if (!FeatureFits.TryFitSphere(_spherePts, out var sph, out var error))
        {
            HoleResultText.Foreground = (Brush)FindResource("Warn");
            HoleResultText.Text = error ?? "Sphere fit failed.";
            return;
        }

        _collectPlane = null;
        var tip = ProbeDiameter();
        var compensate = HoleCompensateCheck.IsChecked == true && tip > 0;
        var method = compensate ? CompMethod.Outside : CompMethod.None;
        var diameter = ProbeCompensation.Apply(sph.DiameterMm, tip, method, CompEffect.Diameter);
        var unit = _inches ? "in" : "mm";
        double S(double mm) => _inches ? mm / 25.4 : mm;
        var centerDisp = _datum is null ? sph.Center : _datum.ToDatum(sph.Center);
        HoleResultText.Foreground = (Brush)FindResource("Ok");
        HoleResultText.Text =
            $"Sphere  Ø {S(diameter):0.000} {unit}" +
            (compensate ? $"  (tip path − probe Ø {S(tip):0.000})" : "  (tip-center path)") +
            $"  ·  RMS {S(sph.RmsMm):0.000}  ·  {sph.PointCount} pts" +
            $"  ·  center ({Fmt(centerDisp.X)}, {Fmt(centerDisp.Y)}, {Fmt(centerDisp.Z)})";
        UpdateDatumUi();
    }

    private void FitCylinder()
    {
        if (!FeatureFits.TryFitCylinder(_cylinderPts, out var cyl, out var error))
        {
            HoleResultText.Foreground = (Brush)FindResource("Warn");
            HoleResultText.Text = error ?? "Cylinder fit failed.";
            return;
        }

        _collectPlane = null;
        var tip = ProbeDiameter();
        var compensate = HoleCompensateCheck.IsChecked == true && tip > 0;
        var method = compensate ? CompMethod.Inside : CompMethod.None;
        var diameter = ProbeCompensation.Apply(cyl.DiameterMm, tip, method, CompEffect.Diameter);
        var unit = _inches ? "in" : "mm";
        double S(double mm) => _inches ? mm / 25.4 : mm;
        var axisPt = _datum is null ? cyl.AxisPoint : _datum.ToDatum(cyl.AxisPoint);
        HoleResultText.Foreground = (Brush)FindResource("Ok");
        HoleResultText.Text =
            $"Cylinder  Ø {S(diameter):0.000} {unit}" +
            (compensate ? $"  (ID: tip path + probe Ø {S(tip):0.000})" : "  (tip-center path)") +
            $"  ·  height {S(cyl.HeightMm):0.000}  ·  RMS {S(cyl.RmsMm):0.000}  ·  {cyl.PointCount} pts" +
            $"  ·  axis pt ({Fmt(axisPt.X)}, {Fmt(axisPt.Y)}, {Fmt(axisPt.Z)})";
        UpdateDatumUi();
    }

    private void ClearGeom_Click(object sender, RoutedEventArgs e)
    {
        _holePts.Clear();
        _circlePts.Clear();
        _spherePts.Clear();
        _cylinderPts.Clear();
        if (_collectPlane is ShotKind.Hole or ShotKind.Circle or ShotKind.Sphere or ShotKind.Cylinder)
            _collectPlane = null;
        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            if (_shots[i].Kind is ShotKind.Hole or ShotKind.Circle or ShotKind.Sphere or ShotKind.Cylinder)
                _shots.RemoveAt(i);
        }
        HoleResultText.Foreground = (Brush)FindResource("Muted");
        HoleResultText.Text = "Hole ID adds tip Ø; Circle OD subtracts tip Ø. Sphere ≥4 pts; cylinder ≥6 pts around and along the feature.";
        UpdateDatumUi();
    }

    private void BuildDatum_Click(object sender, RoutedEventArgs e)
    {
        if (!DatumFrame.TryBuild(_planeX, _planeY, _planeZ, out var frame, out var error) || frame is null)
        {
            DatumStatusText.Foreground = (Brush)FindResource("Warn");
            DatumStatusText.Text = error ?? "Could not build datums.";
            return;
        }

        _datum = frame;
        _collectPlane = null;
        _relative = false;
        DatumStatusText.Foreground = (Brush)FindResource("Ok");
        DatumStatusText.Text =
            $"Datums ready. RMS fit X={frame.PlaneX.RmsMm:0.000} Y={frame.PlaneY.RmsMm:0.000} Z={frame.PlaneZ.RmsMm:0.000} mm. " +
            "Record points now — DRO and table use the part XYZ.";
        UpdateDatumUi();
    }

    private void ClearDatum_Click(object sender, RoutedEventArgs e)
    {
        _datum = null;
        _collectPlane = null;
        _planeX.Clear();
        _planeY.Clear();
        _planeZ.Clear();
        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            if (_shots[i].Kind is ShotKind.PlaneX or ShotKind.PlaneY or ShotKind.PlaneZ)
                _shots.RemoveAt(i);
        }
        DatumStatusText.Foreground = (Brush)FindResource("Muted");
        DatumStatusText.Text = "Select a plane, then Capture / Space / green button (≥3 each). Create datums, then record points in that frame.";
        UpdateDatumUi();
    }

    private void SaveAlign_Click(object sender, RoutedEventArgs e)
    {
        if (_planeX.Count < 3 || _planeY.Count < 3 || _planeZ.Count < 3)
        {
            DatumStatusText.Foreground = (Brush)FindResource("Warn");
            DatumStatusText.Text = "Collect ≥3 points on each plane before saving alignment.";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "Alignment (*.json)|*.json",
            FileName = "faro-align-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AlignmentStore.Save(dlg.FileName, _planeX, _planeY, _planeZ, _session.Serial, _session.ProbeDiameterMm);
            DatumStatusText.Foreground = (Brush)FindResource("Ok");
            DatumStatusText.Text = "Alignment saved: " + Path.GetFileName(dlg.FileName);
        }
        catch (Exception ex)
        {
            DatumStatusText.Foreground = (Brush)FindResource("Warn");
            DatumStatusText.Text = "Save failed: " + ex.Message;
        }
    }

    private void LoadAlign_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Alignment (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;

        if (!AlignmentStore.TryLoad(dlg.FileName, out var px, out var py, out var pz, out var serial, out _, out var error))
        {
            DatumStatusText.Foreground = (Brush)FindResource("Warn");
            DatumStatusText.Text = error ?? "Load failed.";
            return;
        }

        _planeX.Clear(); _planeX.AddRange(px);
        _planeY.Clear(); _planeY.AddRange(py);
        _planeZ.Clear(); _planeZ.AddRange(pz);

        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            if (_shots[i].Kind is ShotKind.PlaneX or ShotKind.PlaneY or ShotKind.PlaneZ)
                _shots.RemoveAt(i);
        }

        void AddPlaneShots(ShotKind kind, List<Vec3> pts)
        {
            var n = 0;
            foreach (var p in pts)
            {
                n++;
                _shots.Add(new ShotRow
                {
                    N = n,
                    Kind = kind,
                    When = DateTime.Now,
                    Xmm = p.X, Ymm = p.Y, Zmm = p.Z,
                    StepMm = 0,
                    FromBaseMm = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z)
                });
            }
        }
        AddPlaneShots(ShotKind.PlaneX, _planeX);
        AddPlaneShots(ShotKind.PlaneY, _planeY);
        AddPlaneShots(ShotKind.PlaneZ, _planeZ);

        if (!DatumFrame.TryBuild(_planeX, _planeY, _planeZ, out var frame, out var buildErr) || frame is null)
        {
            _datum = null;
            DatumStatusText.Foreground = (Brush)FindResource("Warn");
            DatumStatusText.Text = buildErr ?? "Loaded points but could not build datums.";
            UpdateDatumUi();
            return;
        }

        _datum = frame;
        _collectPlane = null;
        _relative = false;
        var note = string.IsNullOrWhiteSpace(serial) ? "" : $" (file S/N {serial})";
        DatumStatusText.Foreground = (Brush)FindResource("Ok");
        DatumStatusText.Text =
            $"Alignment loaded{note}. RMS X={frame.PlaneX.RmsMm:0.000} Y={frame.PlaneY.RmsMm:0.000} Z={frame.PlaneZ.RmsMm:0.000} mm.";
        UpdateDatumUi();
    }

    private void UpdateDatumUi()
    {
        PlaneXButton.Content = $"X plane ({_planeX.Count})";
        PlaneYButton.Content = $"Y plane ({_planeY.Count})";
        PlaneZButton.Content = $"Z plane ({_planeZ.Count})";
        HoleButton.Content = $"Hole ID ({_holePts.Count})";
        CircleButton.Content = $"Circle OD ({_circlePts.Count})";
        SphereButton.Content = $"Sphere ({_spherePts.Count})";
        CylinderButton.Content = $"Cylinder ({_cylinderPts.Count})";
        DistanceButton.Content = $"Distance ({_distancePts.Count}/2)";
        AngleButton.Content = $"Angle ({_anglePts.Count}/3)";
        BuildDatumButton.IsEnabled = _planeX.Count >= 3 && _planeY.Count >= 3 && _planeZ.Count >= 3;
        FitGeomButton.IsEnabled =
            _holePts.Count >= 3 || _circlePts.Count >= 3 ||
            _spherePts.Count >= 4 || _cylinderPts.Count >= 6;

        HighlightPlaneButton(PlaneXButton, _collectPlane == ShotKind.PlaneX);
        HighlightPlaneButton(PlaneYButton, _collectPlane == ShotKind.PlaneY);
        HighlightPlaneButton(PlaneZButton, _collectPlane == ShotKind.PlaneZ);
        HighlightPlaneButton(HoleButton, _collectPlane == ShotKind.Hole);
        HighlightPlaneButton(CircleButton, _collectPlane == ShotKind.Circle);
        HighlightPlaneButton(SphereButton, _collectPlane == ShotKind.Sphere);
        HighlightPlaneButton(CylinderButton, _collectPlane == ShotKind.Cylinder);
        HighlightPlaneButton(DistanceButton, _collectPlane == ShotKind.Distance);
        HighlightPlaneButton(AngleButton, _collectPlane == ShotKind.Angle);

        ModeText.Text = _collectPlane switch
        {
            ShotKind.PlaneX => $"Collecting X=0 plane — {_planeX.Count} point(s), need ≥3",
            ShotKind.PlaneY => $"Collecting Y=0 plane — {_planeY.Count} point(s), need ≥3",
            ShotKind.PlaneZ => $"Collecting Z=0 plane — {_planeZ.Count} point(s), need ≥3",
            ShotKind.Hole => $"Hole ID — {_holePts.Count} pt(s), ≥3 around bore, then Fit",
            ShotKind.Circle => $"Circle OD — {_circlePts.Count} pt(s), ≥3 around boss, then Fit",
            ShotKind.Sphere => $"Sphere — {_spherePts.Count} pt(s), ≥4, then Fit",
            ShotKind.Cylinder => $"Cylinder — {_cylinderPts.Count} pt(s), ≥6 around+along, then Fit",
            ShotKind.Distance => $"Distance — {_distancePts.Count}/2 points",
            ShotKind.Angle => $"Angle — {_anglePts.Count}/3 (vertex = middle point)",
            _ when _datum is not null => _relative
                ? "Datum XYZ + tip zero — part frame with local zero"
                : "Datum XYZ — part frame from three planes",
            _ when _relative => "Relative — zeroed on the tip",
            _ => "Absolute — arm base is 0, 0, 0"
        };

        ShowActiveProbe();
    }

    private static void HighlightPlaneButton(Button btn, bool on)
    {
        btn.Background = on
            ? new SolidColorBrush(Color.FromRgb(0x1A, 0x3A, 0x55))
            : new SolidColorBrush(Color.FromRgb(0x24, 0x31, 0x40));
    }

    private void Zero_Click(object sender, RoutedEventArgs e)
    {
        if (!_havePose) return;
        var d = DisplayPoint(_pose.X, _pose.Y, _pose.Z);
        // DisplayPoint already applies relative; set zero from absolute display frame without relative.
        if (_datum is not null)
        {
            var raw = _datum.ToDatum(new Vec3(_pose.X, _pose.Y, _pose.Z));
            _zeroX = raw.X; _zeroY = raw.Y; _zeroZ = raw.Z;
        }
        else
        {
            _zeroX = _pose.X; _zeroY = _pose.Y; _zeroZ = _pose.Z;
        }
        _relative = true;
        _collectPlane = null;
        UpdateDatumUi();
        _ = d;
    }

    private void Absolute_Click(object sender, RoutedEventArgs e)
    {
        _relative = false;
        _collectPlane = null;
        UpdateDatumUi();
    }

    private void UnitButton_Click(object sender, RoutedEventArgs e)
    {
        _inches = !_inches;
        ShotRow.UseInches = _inches;
        UnitButton.Content = _inches ? "inch" : "mm";
        foreach (var row in _shots) row.Refresh();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            if (_shots[i].Kind == ShotKind.Point) _shots.RemoveAt(i);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_shots.Count == 0) return;
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = "faro-points-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv"
        };
        if (dlg.ShowDialog() != true) return;

        var unit = _inches ? "in" : "mm";
        using var w = new StreamWriter(dlg.FileName);
        w.WriteLine("n,role,time,x_" + unit + ",y_" + unit + ",z_" + unit + ",step_" + unit + ",from_origin_" + unit + ",frame");
        var frame = _datum is null ? "arm_base" : "datum_xyz";
        foreach (var s in _shots)
        {
            double S(double mm) => _inches ? mm / 25.4 : mm;
            w.WriteLine(string.Join(",",
                s.N.ToString(CultureInfo.InvariantCulture),
                s.Role,
                s.When.ToString("yyyy-MM-dd HH:mm:ss"),
                S(s.Xmm).ToString("0.0000", CultureInfo.InvariantCulture),
                S(s.Ymm).ToString("0.0000", CultureInfo.InvariantCulture),
                S(s.Zmm).ToString("0.0000", CultureInfo.InvariantCulture),
                S(s.StepMm).ToString("0.0000", CultureInfo.InvariantCulture),
                S(s.FromBaseMm).ToString("0.0000", CultureInfo.InvariantCulture),
                s.Kind == ShotKind.Point ? frame : "arm_base"));
        }
    }

    private string Fmt(double mm) => _inches ? (mm / 25.4).ToString("0.0000") : mm.ToString("0.000");

    private static double Dist(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        var dx = x1 - x2; var dy = y1 - y2; var dz = z1 - z2;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
