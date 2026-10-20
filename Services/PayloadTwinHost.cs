using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Gcs.Core.Geo;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// One pane of the PAYLOAD TWIN card: a viewport around one section's live 3D model.
/// The container pane renders the navy shell with the orange nose (or the operator's
/// model) oriented from the container attitude - profile-bound Yaw / Pitch / Roll
/// straight from telemetry, heading and climb angle from the recent GPS motion when an
/// axis is not bound. A payload pane renders that payload's own model (or the status
/// box) oriented directly from the axes its own wire reports, in the same compass
/// convention every pane shares - so attitudes compare across panes at a glance. A
/// released payload drifts aside and spins with the rotation rate it reports.
///
/// <para>
/// Orbit is shared: every pane host listens to <see cref="TwinCameraState.Changed"/>
/// from the card view model, while zoom stays per pane (model scales differ). Meshes
/// and materials are this file's job, module state is the view model's - the glue
/// lives in PayloadTwinView.xaml.cs (orbit gestures only - no serial or parsing logic
/// in code-behind). Media3D only, same lighting and colour keys as Scene3DHost.
/// </para>
/// </summary>
public sealed class PayloadTwinHost : IDisposable
{
    private const double BodyHeight = 10.0;
    private const double BodyRadius = 1.6;
    private const double NoseShoulder = 7.8;

    /// <summary>Operator models are normalized to the procedural meshes' visual weight.</summary>
    private const double ShellTargetSize = BodyHeight;
    private const double PaneModelSize = 6.0;

    private const double ContainerDistance = 24.0;

    // 17 frames a normalized 6-unit payload model with a margin at the 190-px pane's
    // aspect, so custom assets read as whole objects instead of edge-to-edge crops.
    private const double PaneDistance = 17.0;
    private const double MinDistance = 9.0;
    private const double MaxDistance = 45.0;

    private const double DegLatMetres = 110540.0;
    private const double DegLonMetres = 111320.0;

    /// <summary>Accent colour, identical to the trail and the rocket fins.</summary>
    private static readonly Color Accent = Color.FromRgb(0xFF, 0x99, 0x33);

    private readonly Viewport3D _viewport;
    private readonly PayloadTwinViewModel _card;
    private readonly PayloadTwinModuleViewModel _pane;
    private readonly GcsAppServices _services;
    private readonly MapViewModel _map;
    private readonly bool _container;
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 38 };

    /// <summary>The pane root: the tilted shell for the container, the model chain for a payload.</summary>
    private readonly ModelVisual3D _root = new();

    /// <summary>Operator-supplied model meshes; rebuilt per profile swap to re-try the disk.</summary>
    private TwinModelFactory _models = new();

    // ----- container-only state --------------------------------------------

    private readonly ModelVisual3D _shell = new();
    private readonly QuaternionRotation3D _tiltRotation = new(Quaternion.Identity);

    /// <summary>GPS-track fallback state for profiles that bind no attitude fields.</summary>
    private bool _hadFix;
    private double _previousLatitude;
    private double _previousLongitude;
    private double _previousAltitude;
    private Vector3D _trackDirection = new(0, 1, 0);

    // ----- payload-only state ----------------------------------------------

    /// <summary>The payload's own world-frame attitude slot, pivoting the model at its centre.</summary>
    private readonly QuaternionRotation3D _attitude = new(Quaternion.Identity);

    private readonly TranslateTransform3D _drift = new();
    private readonly AxisAngleRotation3D _spin = new(new Vector3D(0, 1, 0), 0);
    private readonly SolidColorBrush _bodyBrush = new(Colors.Gray);
    private readonly SolidColorBrush _glowBrush = new(Colors.Black);

    /// <summary>30 Hz release animation; runs only while the payload is drifting or spinning.</summary>
    private readonly DispatcherTimer? _animation;

    private double _driftProgress;
    private bool _released;
    private double _spinRate;

    private double _distance;

    private bool _disposed;

    public PayloadTwinHost(Viewport3D viewport, PayloadTwinViewModel card, PayloadTwinModuleViewModel pane)
    {
        _viewport = viewport;
        _card = card;
        _pane = pane;
        _services = card.Services;
        _map = card.Map;
        _container = pane.IsContainer;
        _distance = _container ? ContainerDistance : PaneDistance;

        var lights = new ModelVisual3D();
        var lightGroup = new Model3DGroup();
        lightGroup.Children.Add(new AmbientLight(Color.FromRgb(166, 172, 184)));
        lightGroup.Children.Add(new DirectionalLight(Color.FromRgb(255, 255, 255), new Vector3D(-0.4, -1, -0.6)));
        lights.Content = lightGroup;

        if (_container)
        {
            _root.Transform = new RotateTransform3D(_tiltRotation, 0, BodyHeight / 2.0, 0);
            _shell.Content = BuildShell();
            _root.Children.Add(_shell);
        }
        else
        {
            // Transform chain: payload spin (own vertical axis) - world attitude - release
            // drift, each pivoting at the model centre so an attitude never throws the
            // model off its pane.
            var chain = new Transform3DGroup();
            chain.Children.Add(new RotateTransform3D(_spin));
            chain.Children.Add(new RotateTransform3D(_attitude));
            chain.Children.Add(_drift);
            _root.Transform = chain;
            _root.Content = BuildPayloadModel();
            ApplyStatus();
            ApplySelection();

            _released = _pane.IsReleased;
            _spinRate = _pane.SpinDegreesPerSecond;
            _driftProgress = _released ? 1.0 : 0.0;
            ApplyDrift();

            _animation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _animation.Tick += OnAnimationTick;
            EnsureAnimating();
        }

        _viewport.Camera = _camera;
        _viewport.Children.Add(lights);
        _viewport.Children.Add(_root);

        _card.Camera.Changed += ApplyCamera;
        _services.ProfileChanged += OnProfileChanged;

        if (_container)
            _map.ContainerFixChanged += OnContainerFixChanged;
        else
        {
            _pane.PropertyChanged += OnPanePropertyChanged;
            _pane.AttitudeChanged += OnAttitudeChanged;
        }

        ApplyCamera();
        ApplyAttitude();
        DumpTwinDiag();
    }

    // ----- input from the view (UI thread) ---------------------------------

    /// <summary>Mouse wheel zoom on this pane only, clamped to inspection scales.</summary>
    public void Zoom(int delta)
    {
        _distance = Math.Clamp(_distance * (delta > 0 ? 0.88 : 1.14), MinDistance, MaxDistance);
        ApplyCamera();
    }

    // ----- view-model events (frame thread -> dispatcher) -------------------

    /// <summary>Container frames may arrive on the frame thread; hop onto the dispatcher.</summary>
    private void OnContainerFixChanged(object? sender, EventArgs e)
        => OnUi(ApplyAttitude);

    /// <summary>The pane wrote a full attitude sample; recompute the orientation once.</summary>
    private void OnAttitudeChanged() => OnUi(ApplyAttitude);

    /// <summary>
    /// The mission profile was swapped live: the model slots may point at different
    /// files now, so this pane re-resolves its model and starts from a fresh cache.
    /// Payload panes are usually rebuilt by the pane list anyway - this covers the
    /// case where the same section survives the swap.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
        => OnUi(() =>
        {
            if (_disposed)
                return;

            _models = new TwinModelFactory();

            if (_container)
            {
                _shell.Content = BuildShell();
            }
            else if (PayloadIndex() >= 0)
            {
                _root.Content = BuildPayloadModel();
                ApplyStatus();
                ApplySelection();
            }
        });

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
            return;

        if (e.PropertyName == nameof(PayloadTwinModuleViewModel.Status))
            OnUi(ApplyStatus);
        else if (e.PropertyName == nameof(PayloadTwinModuleViewModel.IsSelected))
            OnUi(ApplySelection);
        else if (e.PropertyName is nameof(PayloadTwinModuleViewModel.IsReleased)
            or nameof(PayloadTwinModuleViewModel.SpinDegreesPerSecond))
            OnUi(() =>
            {
                _released = _pane.IsReleased;
                _spinRate = _pane.SpinDegreesPerSecond;
                EnsureAnimating();
            });
    }

    /// <summary>GMap objects are dependency objects: always touch them on their own thread.</summary>
    private void OnUi(Action action)
    {
        if (_viewport.Dispatcher.CheckAccess())
            action();
        else
            _ = _viewport.Dispatcher.InvokeAsync(action);
    }

    // ----- attitude ---------------------------------------------------------

    /// <summary>Entry point for both modes: the container tilts, a payload orients directly.</summary>
    private void ApplyAttitude()
    {
        if (_container)
            ApplyContainerAttitude();
        else
            ApplyPayloadAttitude();
    }

    /// <summary>
    /// The container pane tilts with the frame's attitude - the exact convention the
    /// trajectory rocket uses: profile-bound Yaw / Pitch / Roll straight from telemetry,
    /// heading and climb angle from the recent GPS motion when an axis is not bound, and
    /// level roll when nothing proves otherwise. A wire that reports attitude orients the
    /// model even before (or without) a GPS fix; the track only fills unbound axes.
    /// </summary>
    private void ApplyContainerAttitude()
    {
        if (_disposed)
            return;

        (double trackHeading, double trackPitch) = (0.0, 0.0);

        if (_map.HasContainerFix)
        {
            double latitude = _map.ContainerLatitude;
            double longitude = _map.ContainerLongitude;
            double altitude = _map.ContainerAltitude;

            if (_hadFix)
            {
                double east = (longitude - _previousLongitude) * DegLonMetres
                    * Math.Cos(_previousLatitude * Math.PI / 180.0);
                double north = (latitude - _previousLatitude) * DegLatMetres;
                var direction = new Vector3D(east, altitude - _previousAltitude, -north);

                if (direction.Length > 0.5)
                {
                    direction.Normalize();
                    _trackDirection = direction;
                }
            }

            _previousLatitude = latitude;
            _previousLongitude = longitude;
            _previousAltitude = altitude;
            _hadFix = true;

            // FromTrack takes east / climb / north; the scene direction carries -Z north.
            (trackHeading, trackPitch) = AttitudeOrientation.FromTrack(
                _trackDirection.X, _trackDirection.Y, -_trackDirection.Z);
        }
        else if (_map.AttitudeYaw is null && _map.AttitudePitch is null && _map.AttitudeRoll is null)
        {
            // No fix and no reported attitude: nothing proves a pose, keep the identity.
            return;
        }

        AttitudeOrientation.Quat attitude = AttitudeOrientation.Quaternion(
            _map.AttitudeYaw ?? trackHeading,
            _map.AttitudePitch ?? trackPitch,
            _map.AttitudeRoll ?? 0.0);

        // Core's Quat and WPF's Quaternion are both scalar-last (X, Y, Z, W), so the
        // attitude is passed straight through - no component shuffle.
        _tiltRotation.Quaternion = new Quaternion(attitude.X, attitude.Y, attitude.Z, attitude.W);

        DumpTwinDiag();
    }

    /// <summary>
    /// A payload pane renders its own wire's world-frame attitude directly - the same
    /// compass convention the container uses, no mount to cancel: each pane shows its
    /// section exactly as the telemetry reports it. A payload that reports no attitude
    /// keeps the identity: level and north, until the wire proves otherwise.
    /// </summary>
    private void ApplyPayloadAttitude()
    {
        if (_disposed)
            return;

        if (!_pane.HasAttitude)
        {
            _attitude.Quaternion = Quaternion.Identity;
            return;
        }

        AttitudeOrientation.Quat attitude = AttitudeOrientation.Quaternion(
            _pane.Yaw ?? 0.0, _pane.Pitch ?? 0.0, _pane.Roll ?? 0.0);
        _attitude.Quaternion = new Quaternion(attitude.X, attitude.Y, attitude.Z, attitude.W);

        DumpTwinDiag();
    }
    // ----- scene construction ----------------------------------------------

    /// <summary>
    /// The container body: the operator's model when the profile names one, else the
    /// capped navy tube plus the orange nose cone. A custom model is normalized to the
    /// procedural shell's height and lifted to its span (0..10), so the camera framing
    /// stays exactly where it was.
    /// </summary>
    private Model3D BuildShell()
    {
        var bodyMaterial = new DiffuseMaterial(Frozen(KeyColor("Brush.Navy", Color.FromRgb(0x1E, 0x3A, 0x5F))));

        MeshGeometry3D? custom = _models.Load(
            _services.Profile.ContainerModel, ProfileDirectory(), ShellTargetSize);

        if (custom is not null)
        {
            var model = new GeometryModel3D(custom, bodyMaterial) { BackMaterial = bodyMaterial };
            model.Transform = FrozenTranslate(0.0, BodyHeight / 2.0, 0.0);
            return model;
        }

        var noseMaterial = new DiffuseMaterial(Frozen(Accent));

        var body = new GeometryModel3D(BuildTube(BodyRadius, NoseShoulder), bodyMaterial)
        {
            BackMaterial = bodyMaterial,
        };
        var nose = new GeometryModel3D(BuildCone(BodyRadius, NoseShoulder, BodyHeight), noseMaterial)
        {
            BackMaterial = noseMaterial,
        };

        var shell = new Model3DGroup();
        shell.Children.Add(body);
        shell.Children.Add(nose);
        return shell;
    }

    /// <summary>
    /// The payload body: the operator's model when the profile names one (already
    /// centered by the factory, so any attitude pivots the model at its own centre),
    /// else the status box scaled to the same visual weight.
    /// </summary>
    private GeometryModel3D BuildPayloadModel()
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(_bodyBrush));
        material.Children.Add(new EmissiveMaterial(_glowBrush));

        MeshGeometry3D? custom = _models.Load(
            _services.Profile.Payloads[PayloadIndex()].Model, ProfileDirectory(), PaneModelSize);

        return new GeometryModel3D(custom ?? BuildPaneBox(), material) { BackMaterial = material };
    }

    /// <summary>Slot of this payload in the current profile; -1 when the pane lost its slot.</summary>
    private int PayloadIndex() => _card.Modules.IndexOf(_pane);

    /// <summary>Fallback body: the pod box scaled ×3 so it fills a pane like a custom model.</summary>
    private static MeshGeometry3D BuildPaneBox()
    {
        var mesh = new MeshGeometry3D();
        AddBox(mesh, -2.55, 2.55, -2.85, 2.85, -1.65, 2.4);
        return mesh;
    }

    /// <summary>Status colour: fresh from telemetry, stale when quiet, muted while silent.</summary>
    private void ApplyStatus()
        => _bodyBrush.Color = StatusColor(_pane.Status);

    /// <summary>The selected pane's model glows accent, matching the navy outline the view draws.</summary>
    private void ApplySelection()
        => _glowBrush.Color = _pane.IsSelected ? Accent : Colors.Black;

    private static Color StatusColor(TwinModuleStatus status) => status switch
    {
        TwinModuleStatus.Fresh => KeyColor("Brush.Success", Color.FromRgb(0x16, 0xA3, 0x4A)),
        TwinModuleStatus.Stale => KeyColor("Brush.Warning", Color.FromRgb(0xF5, 0x9E, 0x0B)),
        _ => KeyColor("Brush.Muted", Color.FromRgb(0x94, 0xA3, 0xB8)),
    };

    // ----- release animation ------------------------------------------------

    private void EnsureAnimating()
    {
        if (_animation is null)
            return;

        // Two kinds of work keep the timer alive: a released pod that still spins, and a
        // drift that has not reached its target - which includes the seat-back after N.
        double target = _released ? 1.0 : 0.0;
        if ((_released && _spinRate > 0.0) || Math.Abs(_driftProgress - target) > 1e-3)
        {
            if (!_animation.IsEnabled)
                _animation.Start();
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        bool busy = false;

        double target = _released ? 1.0 : 0.0;
        if (Math.Abs(_driftProgress - target) > 1e-3)
        {
            busy = true;
            double step = 1.0 / 30.0 * 2.2;
            double delta = target - _driftProgress;
            _driftProgress += Math.Clamp(delta, -step, step);
            ApplyDrift();
        }

        if (_released && _spinRate > 0.0)
        {
            busy = true;
            _spin.Angle = (_spin.Angle + _spinRate / 30.0) % 360.0;
            DumpTwinDiag();
        }

        if (!busy)
            _animation!.Stop();
    }

    /// <summary>A released payload eases aside and down inside its own pane; N seats it back.</summary>
    private void ApplyDrift()
    {
        _drift.OffsetX = _driftProgress * 1.0;
        _drift.OffsetY = -_driftProgress * 1.6;
        DumpTwinDiag();
    }

    // ----- camera -----------------------------------------------------------

    /// <summary>The shared orbit angle, this pane's own distance; models stay centred in frame.</summary>
    private void ApplyCamera()
    {
        if (_disposed)
            return;

        double pitch = _card.Camera.Pitch * Math.PI / 180.0;
        double yaw = _card.Camera.Yaw * Math.PI / 180.0;
        var offset = new Vector3D(
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch),
            Math.Cos(pitch) * Math.Cos(yaw));

        var target = _container ? new Point3D(0, NoseShoulder * 0.55, 0) : new Point3D(0, 0, 0);
        Point3D position = target + (_distance * offset);
        _camera.Position = position;
        _camera.LookDirection = target - position;
        _camera.UpDirection = new Vector3D(0, 1, 0);
    }

    /// <summary>TEMP DIAGNOSTIC: geometry of this pane so proofs can be aimed from facts.</summary>
    private void DumpTwinDiag()
    {
        if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_TWIN_DIAG") != "1")
            return;

        var lines = new List<string>
        {
            $"pane '{_pane.Label}' container={_container} status={_pane.Status} released={_pane.IsReleased}",
            $"wire yaw={_pane.Yaw} pitch={_pane.Pitch} roll={_pane.Roll} has={_pane.HasAttitude}",
            $"camera pos={_camera.Position} look={_camera.LookDirection} dist={_distance}",
            $"origin={_root.Transform.Transform(new Point3D(0, 0, 0))} " +
            $"tip={_root.Transform.Transform(new Point3D(0, 1, 0))}",
        };

        if (_container)
        {
            lines.Add(
                $"tail={_root.Transform.Transform(new Point3D(0, 0, 0))} " +
                $"nose={_root.Transform.Transform(new Point3D(0, BodyHeight, 0))}");
        }

        string dir = Path.Combine(Path.GetTempPath(), "opencode");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "twin-diag-" + Slug(_pane.Label) + ".txt"),
            string.Join(Environment.NewLine, lines));
    }

    private static string Slug(string label)
    {
        char[] chars = label.ToLowerInvariant().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]))
                chars[i] = '-';
        }

        return new string(chars);
    }

    // ----- mesh builders ----------------------------------------------------

    /// <summary>Capped tube along +Y from 0 to height (the container body).</summary>
    private static MeshGeometry3D BuildTube(double radius, double height)
    {
        const int sides = 16;
        const int centre = 2 * sides;
        int top = centre + 1;
        var mesh = new MeshGeometry3D();

        for (int k = 0; k < sides; k++)
        {
            double angle = k * (2.0 * Math.PI / sides);
            double x = radius * Math.Cos(angle);
            double z = radius * Math.Sin(angle);
            mesh.Positions.Add(new Point3D(x, 0, z));
            mesh.Positions.Add(new Point3D(x, height, z));
        }

        mesh.Positions.Add(new Point3D(0, 0, 0));
        mesh.Positions.Add(new Point3D(0, height, 0));

        for (int k = 0; k < sides; k++)
        {
            int next = (k + 1) % sides;

            AddTriangle(mesh, k, next, sides + next);
            AddTriangle(mesh, k, sides + next, sides + k);
            AddTriangle(mesh, centre, next, k);
            AddTriangle(mesh, top, sides + k, sides + next);
        }

        return mesh;
    }

    /// <summary>Nose cone from the shoulder ring up to the apex.</summary>
    private static MeshGeometry3D BuildCone(double radius, double fromY, double toY)
    {
        const int sides = 16;
        int apex = sides;
        var mesh = new MeshGeometry3D();

        for (int k = 0; k < sides; k++)
        {
            double angle = k * (2.0 * Math.PI / sides);
            mesh.Positions.Add(new Point3D(radius * Math.Cos(angle), fromY, radius * Math.Sin(angle)));
        }

        mesh.Positions.Add(new Point3D(0, toY, 0));

        for (int k = 0; k < sides; k++)
            AddTriangle(mesh, k, (k + 1) % sides, apex);

        return mesh;
    }

    private static void AddBox(MeshGeometry3D mesh, double x0, double x1, double y0, double y1, double z0, double z1)
    {
        int b = mesh.Positions.Count;
        mesh.Positions.Add(new Point3D(x0, y0, z0));
        mesh.Positions.Add(new Point3D(x1, y0, z0));
        mesh.Positions.Add(new Point3D(x1, y1, z0));
        mesh.Positions.Add(new Point3D(x0, y1, z0));
        mesh.Positions.Add(new Point3D(x0, y0, z1));
        mesh.Positions.Add(new Point3D(x1, y0, z1));
        mesh.Positions.Add(new Point3D(x1, y1, z1));
        mesh.Positions.Add(new Point3D(x0, y1, z1));

        AddTriangle(mesh, b + 0, b + 1, b + 2);
        AddTriangle(mesh, b + 0, b + 2, b + 3);
        AddTriangle(mesh, b + 4, b + 6, b + 5);
        AddTriangle(mesh, b + 4, b + 7, b + 6);
        AddTriangle(mesh, b + 0, b + 3, b + 7);
        AddTriangle(mesh, b + 0, b + 7, b + 4);
        AddTriangle(mesh, b + 1, b + 5, b + 6);
        AddTriangle(mesh, b + 1, b + 6, b + 2);
        AddTriangle(mesh, b + 0, b + 4, b + 5);
        AddTriangle(mesh, b + 0, b + 5, b + 1);
        AddTriangle(mesh, b + 3, b + 2, b + 6);
        AddTriangle(mesh, b + 3, b + 6, b + 7);
    }

    private static void AddTriangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }

    // ----- small helpers ----------------------------------------------------

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static TranslateTransform3D FrozenTranslate(double x, double y, double z)
    {
        var transform = new TranslateTransform3D(x, y, z);
        transform.Freeze();
        return transform;
    }

    /// <summary>Directory of the active profile file; null while the built-in default is in use.</summary>
    private string? ProfileDirectory()
    {
        string? path = _services.Settings.ProfilePath;
        return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
    }

    private static Color KeyColor(string key, Color fallback)
        => Application.Current?.TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _animation?.Stop();
        if (_animation is not null)
            _animation.Tick -= OnAnimationTick;
        _card.Camera.Changed -= ApplyCamera;
        _services.ProfileChanged -= OnProfileChanged;

        if (_container)
            _map.ContainerFixChanged -= OnContainerFixChanged;
        else
        {
            _pane.PropertyChanged -= OnPanePropertyChanged;
            _pane.AttitudeChanged -= OnAttitudeChanged;
        }

        GC.SuppressFinalize(this);
    }
}
