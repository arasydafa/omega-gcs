using System.Collections.Specialized;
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
/// The 3D scene inside the PAYLOAD TWIN card: the container as a navy tube with an
/// orange nose, one pod per payload block the mission profile declares, oriented live
/// from the same telemetry attitude the trajectory scene uses (profile-bound attitude
/// fields first, GPS-track fallback after). A released pod drifts off the shell along
/// its own face normal and spins with the rotation rate its payload reports - the
/// deployment the wire says happened, rendered.
///
/// <para>
/// Media3D only, same lighting and colour keys as <see cref="Scene3DHost"/>; module
/// topology comes from the unit-tested <see cref="PayloadTwinLayout"/>, so this file
/// only turns placements into transforms and freshness states into materials. The pod
/// animation timer runs only while a pod is moving or spinning - a still twin costs
/// nothing per frame.
/// </para>
/// </summary>
public sealed class PayloadTwinHost : IDisposable
{
    private const double BodyHeight = 10.0;
    private const double BodyRadius = 1.6;
    private const double NoseShoulder = 7.8;

    /// <summary>Operator models are normalized to the procedural meshes' visual weight.</summary>
    private const double ShellTargetSize = BodyHeight;
    private const double PodTargetSize = 1.9;

    private const double MinPitch = 5.0;
    private const double MaxPitch = 85.0;
    private const double MinDistance = 9.0;
    private const double MaxDistance = 45.0;

    private const double DegLatMetres = 110540.0;
    private const double DegLonMetres = 111320.0;

    /// <summary>Accent colour, identical to the trail and the rocket fins.</summary>
    private static readonly Color Accent = Color.FromRgb(0xFF, 0x99, 0x33);

    private readonly Viewport3D _viewport;
    private readonly PayloadTwinViewModel _viewModel;
    private readonly GcsAppServices _services;
    private readonly MapViewModel _map;
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 38 };

    private readonly ModelVisual3D _tilt = new();
    private readonly QuaternionRotation3D _tiltRotation = new(new Quaternion(1, 0, 0, 0));

    /// <summary>The container body visual; its content is rebuilt on a live profile swap.</summary>
    private readonly ModelVisual3D _shell = new();

    /// <summary>Operator-supplied model meshes; rebuilt per profile swap to re-try the disk.</summary>
    private TwinModelFactory _models = new();

    private ModuleRig[] _rigs = Array.Empty<ModuleRig>();

    /// <summary>Modules the host currently listens to (rebuilt with the pod rigs).</summary>
    private readonly List<PayloadTwinModuleViewModel> _subscribed = new();

    /// <summary>Coalesces the Clear/Add burst of a live profile swap into one rebuild.</summary>
    private bool _rebuildQueued;

    /// <summary>GPS-track fallback state for profiles that bind no attitude fields.</summary>
    private bool _hadFix;
    private double _previousLatitude;
    private double _previousLongitude;
    private double _previousAltitude;
    private Vector3D _trackDirection = new(0, 1, 0);

    /// <summary>Container tilt of the last frame; pods cancel it out of their own attitude.</summary>
    private AttitudeOrientation.Quat _containerQuat = new(0, 0, 0, 1);

    /// <summary>30 Hz pod animation; runs only while a pod is moving or spinning.</summary>
    private readonly DispatcherTimer _animation;

    private double _yaw = 38.0;
    private double _pitch = 16.0;
    private double _distance = 24.0;

    /// <summary>TEMP DIAGNOSTIC: self-test orbit look-at override; null in normal operation.</summary>
    private Point3D? _orbitTarget;

    private bool _disposed;

    public PayloadTwinHost(Viewport3D viewport, PayloadTwinViewModel viewModel)
    {
        _viewport = viewport;
        _viewModel = viewModel;
        _services = viewModel.Services;
        _map = viewModel.Map;

        // TEMP DIAGNOSTIC: OMEGA_SELFTEST_TWIN_ORBIT=1 parks the camera low and 3/4 to
        // the demo pod ring (twin-diag.txt: locked container puts the ring at x=+1.72,
        // y=5). From here the top pod clears above the shell, the bottom pod hangs
        // below it and the front pod sits on the near face - all three at once, each in
        // its own patch of screen. Hardening removes this with the rest of the block.
        if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_TWIN_ORBIT") == "1")
        {
            _yaw = 45.0;
            _pitch = -10.0;
            _distance = 13.5;
            _orbitTarget = new Point3D(1.72, 5.0, 0);
        }

        var lights = new ModelVisual3D();
        var lightGroup = new Model3DGroup();
        lightGroup.Children.Add(new AmbientLight(Color.FromRgb(166, 172, 184)));
        lightGroup.Children.Add(new DirectionalLight(Color.FromRgb(255, 255, 255), new Vector3D(-0.4, -1, -0.6)));
        lights.Content = lightGroup;

        _tilt.Transform = new RotateTransform3D(_tiltRotation, 0, BodyHeight / 2.0, 0);
        _shell.Content = BuildShell();
        _tilt.Children.Add(_shell);

        IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements =
            PayloadTwinLayout.Place(viewModel.Modules.Count);
        _rigs = new ModuleRig[placements.Count];

        for (int i = 0; i < placements.Count; i++)
        {
            ModuleRig rig = BuildPod(placements[i]);
            _rigs[i] = rig;
            _tilt.Children.Add(rig.Visual);
        }

        _viewport.Camera = _camera;
        _viewport.Children.Add(lights);
        _viewport.Children.Add(_tilt);

        ApplyCamera();

        _animation = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _animation.Tick += OnAnimationTick;

        SubscribeModules();

        // A live profile swap rebuilds the module list; the pod ring follows it.
        viewModel.Modules.CollectionChanged += OnModulesChanged;

        _map.ContainerFixChanged += OnContainerFixChanged;
        _services.ProfileChanged += OnProfileChanged;
        ApplyAttitude();
    }

    // ----- live profile swap (module count changes) -------------------------

    /// <summary>
    /// The mission profile was swapped live: the module list was rebuilt, so the pod
    /// ring is torn down and re-placed for the new payload block count. Coalesced —
    /// a Clear/Add burst schedules exactly one rebuild.
    /// </summary>
    private void OnModulesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed || _rebuildQueued)
            return;

        _rebuildQueued = true;
        _ = _viewport.Dispatcher.InvokeAsync(() =>
        {
            _rebuildQueued = false;
            RebuildRigs();
        }, DispatcherPriority.Background);
    }

    /// <summary>Removes the old pods and builds one pod per current module.</summary>
    private void RebuildRigs()
    {
        if (_disposed)
            return;

        UnsubscribeModules();

        foreach (ModuleRig old in _rigs)
            _tilt.Children.Remove(old.Visual);

        IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements =
            PayloadTwinLayout.Place(_viewModel.Modules.Count);
        _rigs = new ModuleRig[placements.Count];

        for (int i = 0; i < placements.Count; i++)
        {
            ModuleRig rig = BuildPod(placements[i]);
            _rigs[i] = rig;
            _tilt.Children.Add(rig.Visual);
        }

        SubscribeModules();
        EnsureStoppedOrAnimating();
        ApplyAttitude();
    }

    /// <summary>Starts listening to every current module (used at build and rebuild).</summary>
    private void SubscribeModules()
    {
        foreach (PayloadTwinModuleViewModel module in _viewModel.Modules)
        {
            module.PropertyChanged += OnModulePropertyChanged;
            _subscribed.Add(module);
        }
    }

    /// <summary>Stops listening to the modules of the previous pod ring.</summary>
    private void UnsubscribeModules()
    {
        foreach (PayloadTwinModuleViewModel module in _subscribed)
            module.PropertyChanged -= OnModulePropertyChanged;

        _subscribed.Clear();
    }

    /// <summary>Restarts the pod animation only while a pod is actually moving.</summary>
    private void EnsureStoppedOrAnimating()
    {
        foreach (ModuleRig rig in _rigs)
        {
            if (rig.Released && (rig.SpinRate > 0.0 || Math.Abs(rig.DriftProgress - 1.0) > 1e-3))
            {
                EnsureAnimating();
                return;
            }
        }
    }

    // ----- input from the view (UI thread) ---------------------------------

    /// <summary>Drag the scene: yaw follows the horizontal delta, pitch the vertical one.</summary>
    public void Orbit(double dx, double dy)
    {
        _yaw -= dx * 0.4;
        _pitch = Math.Clamp(_pitch + dy * 0.4, MinPitch, MaxPitch);
        ApplyCamera();
    }

    /// <summary>Mouse wheel zoom towards the container, clamped to inspection scales.</summary>
    public void Zoom(int delta)
    {
        _distance = Math.Clamp(_distance * (delta > 0 ? 0.88 : 1.14), MinDistance, MaxDistance);
        ApplyCamera();
    }

    // ----- view-model events (frame thread -> dispatcher) -------------------

    private void OnContainerFixChanged(object? sender, EventArgs e)
        => OnUi(ApplyAttitude);

    /// <summary>
    /// The mission profile was swapped live: the model slots may point at different
    /// files now, so the container shell is re-resolved and the mesh cache starts
    /// fresh. The pod ring follows through the module rebuild this host already
    /// listens to - both land on the dispatcher after the swap.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
        => OnUi(() =>
        {
            if (_disposed)
                return;

            _models = new TwinModelFactory();
            _shell.Content = BuildShell();
        });

    private void OnModulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PayloadTwinModuleViewModel module)
            return;

        int index = _viewModel.Modules.IndexOf(module);
        if (index < 0 || index >= _rigs.Length)
            return;

        ModuleRig rig = _rigs[index];

        if (e.PropertyName == nameof(PayloadTwinModuleViewModel.Status))
            OnUi(() => ApplyStatus(rig, module.Status));
        else if (e.PropertyName == nameof(PayloadTwinModuleViewModel.IsSelected))
            OnUi(() => rig.GlowBrush.Color = module.IsSelected ? Accent : Colors.Black);
        else if (e.PropertyName is nameof(PayloadTwinModuleViewModel.IsReleased)
            or nameof(PayloadTwinModuleViewModel.SpinDegreesPerSecond))
            OnUi(() =>
            {
                rig.Released = module.IsReleased;
                rig.SpinRate = module.SpinDegreesPerSecond;
                EnsureAnimating();
            });
        else if (e.PropertyName is nameof(PayloadTwinModuleViewModel.Yaw)
            or nameof(PayloadTwinModuleViewModel.Pitch)
            or nameof(PayloadTwinModuleViewModel.Roll)
            or nameof(PayloadTwinModuleViewModel.HasAttitude))
            OnUi(() => ApplyPodAttitude(rig, module));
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

    /// <summary>
    /// Tilts the whole container with the frame's attitude - the exact convention the
    /// trajectory rocket uses: profile-bound Yaw / Pitch / Roll straight from telemetry,
    /// heading and climb angle from the recent GPS motion when a axis is not bound, and
    /// level roll when nothing proves otherwise.
    /// </summary>
    private void ApplyAttitude()
    {
        if (_disposed || !_map.HasContainerFix)
            return;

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
        (double trackHeading, double trackPitch) = AttitudeOrientation.FromTrack(
            _trackDirection.X, _trackDirection.Y, -_trackDirection.Z);

        AttitudeOrientation.Quat attitude = AttitudeOrientation.Quaternion(
            _map.AttitudeYaw ?? trackHeading,
            _map.AttitudePitch ?? trackPitch,
            _map.AttitudeRoll ?? 0.0);

        // The WPF Quaternion takes the scalar first: (w, x, y, z).
        _tiltRotation.Quaternion = new Quaternion(attitude.W, attitude.X, attitude.Y, attitude.Z);

        // Pods that report their own attitude express it inside this new tilt.
        _containerQuat = attitude;
        for (int i = 0; i < _rigs.Length && i < _viewModel.Modules.Count; i++)
            ApplyPodAttitude(_rigs[i], _viewModel.Modules[i]);

        // TEMP DIAGNOSTIC: dump real geometry every frame so the orbit-proof camera can
        // be aimed from facts; hardening removes this with the rest of the self-test block.
        DumpTwinDiag();
    }

    /// <summary>
    /// One pod's own attitude, expressed inside the tilted container. The payload's wire
    /// reports a world-frame attitude in the same compass convention the container uses,
    /// so the rotation between the mount yaw and the tilt cancels both out -
    /// inverse(container) * pod * inverse(mount) - and the pod renders at exactly its
    /// own orientation. A payload that reports no attitude keeps the identity: the flush
    /// mount the layout placed, byte for byte the behaviour before this existed.
    /// </summary>
    private void ApplyPodAttitude(ModuleRig rig, PayloadTwinModuleViewModel module)
    {
        if (!module.HasAttitude)
        {
            rig.Relative.Quaternion = new Quaternion(1, 0, 0, 0);
            return;
        }

        // Unbound axes read level / north: deterministic, and the normal profile
        // binds all three anyway.
        AttitudeOrientation.Quat pod = AttitudeOrientation.Quaternion(
            module.Yaw ?? 0.0, module.Pitch ?? 0.0, module.Roll ?? 0.0);

        AttitudeOrientation.Quat relative = AttitudeOrientation.Multiply(
            AttitudeOrientation.Multiply(AttitudeOrientation.Conjugate(_containerQuat), pod),
            AttitudeOrientation.Conjugate(rig.MountQuat));

        rig.Relative.Quaternion = new Quaternion(relative.W, relative.X, relative.Y, relative.Z);
    }

    // ----- scene construction ----------------------------------------------

    /// <summary>
    /// The container body: the operator's model when the profile names one, else the
    /// capped navy tube plus the orange nose cone. A custom model is normalized to the
    /// procedural shell's height and lifted to its span (0..10), so the camera framing
    /// and the pod ring stay exactly where they were.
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
    /// One pod: a box embedded in the shell at its placement, its transform chain
    /// placement translate - outward yaw - release drift - payload spin, so a released
    /// pod leaves along its own face normal and spins around its radial axis.
    /// </summary>
    private ModuleRig BuildPod(PayloadTwinLayout.ModulePlacement placement)
    {
        var bodyBrush = new SolidColorBrush(Colors.Gray);
        var glowBrush = new SolidColorBrush(Colors.Black);
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(bodyBrush));
        material.Children.Add(new EmissiveMaterial(glowBrush));

        // The payload's own model when the profile names one; the box otherwise.
        var payloads = _services.Profile.Payloads;
        MeshGeometry3D? custom = placement.Index < payloads.Count
            ? _models.Load(payloads[placement.Index].Model, ProfileDirectory(), PodTargetSize)
            : null;

        var pod = new GeometryModel3D(custom ?? BuildPodBox(), material) { BackMaterial = material };

        double angle = placement.AngleRadians;
        double radial = BodyRadius * 0.9;
        double y = placement.HeightFraction * NoseShoulder;
        var centre = new Point3D(radial * Math.Cos(angle), y, radial * Math.Sin(angle));

        var root = new Transform3DGroup();
        root.Children.Add(new TranslateTransform3D(centre.X, centre.Y, centre.Z));

        // Per-pod attitude slot, applied between the placement translate and the mount
        // yaw: the pod's own wire reports a world-frame attitude, and this rotation
        // expresses it inside the tilted container (see ApplyPodAttitude). Identity
        // until the payload reports one - a profile without payload attitude keeps
        // the flush mount exactly as it always rendered. Every rotation pivots at the
        // pod centre: a RotateTransform3D without a centre spins about the world
        // origin, which would throw a pod that reports an attitude off its ring slot.
        var relative = new QuaternionRotation3D(new Quaternion(1, 0, 0, 0));
        root.Children.Add(new RotateTransform3D(relative, centre.X, centre.Y, centre.Z));

        // Local +Z must point along the face normal: a Y rotation by (90deg - angle)
        // maps (0,0,1) onto (cos a, 0, sin a).
        double mountDegrees = 90.0 - angle * 180.0 / Math.PI;
        root.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(
            new Vector3D(0, 1, 0), mountDegrees), centre.X, centre.Y, centre.Z));

        var drift = new TranslateTransform3D();
        root.Children.Add(drift);

        var spin = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0);
        root.Children.Add(new RotateTransform3D(spin, centre.X, centre.Y, centre.Z));

        var visual = new ModelVisual3D { Content = pod, Transform = root };
        ApplyStatusFor(placement.Index, bodyBrush);

        // The same yaw as a quaternion (axis +Y, angle mountDegrees, scalar last).
        double half = mountDegrees * Math.PI / 360.0;
        var mountQuat = new AttitudeOrientation.Quat(0, Math.Sin(half), 0, Math.Cos(half));

        return new ModuleRig
        {
            Visual = visual,
            Drift = drift,
            Spin = spin,
            Relative = relative,
            MountQuat = mountQuat,
            BodyBrush = bodyBrush,
            GlowBrush = glowBrush,
            Angle = angle,
        };
    }

    /// <summary>Status colour: fresh from telemetry, stale when quiet, muted while silent.</summary>
    private void ApplyStatus(ModuleRig rig, TwinModuleStatus status)
        => rig.BodyBrush.Color = StatusColor(status);

    private void ApplyStatusFor(int index, SolidColorBrush brush)
    {
        if (index < _viewModel.Modules.Count)
            brush.Color = StatusColor(_viewModel.Modules[index].Status);
    }

    private static Color StatusColor(TwinModuleStatus status) => status switch
    {
        TwinModuleStatus.Fresh => KeyColor("Brush.Success", Color.FromRgb(0x16, 0xA3, 0x4A)),
        TwinModuleStatus.Stale => KeyColor("Brush.Warning", Color.FromRgb(0xF5, 0x9E, 0x0B)),
        _ => KeyColor("Brush.Muted", Color.FromRgb(0x94, 0xA3, 0xB8)),
    };

    // ----- pod animation ----------------------------------------------------

    private void EnsureAnimating()
    {
        if (!_animation.IsEnabled)
            _animation.Start();
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        bool busy = false;

        foreach (ModuleRig rig in _rigs)
        {
            double target = rig.Released ? 1.0 : 0.0;
            if (Math.Abs(rig.DriftProgress - target) > 1e-3)
            {
                busy = true;
                double step = 1.0 / 30.0 * 2.2;
                double delta = target - rig.DriftProgress;
                rig.DriftProgress += Math.Clamp(delta, -step, step);

                // Released pods leave along the face normal and sink slightly, and fade
                // as they go so the trail keeps the eye.
                double reach = rig.DriftProgress * (BodyRadius * 1.6);
                rig.Drift.OffsetX = reach * Math.Cos(rig.Angle);
                rig.Drift.OffsetZ = reach * Math.Sin(rig.Angle);
                rig.Drift.OffsetY = -rig.DriftProgress * 1.4;
                rig.BodyBrush.Opacity = 1.0 - rig.DriftProgress * 0.45;
            }

            if (rig.Released && rig.SpinRate > 0.0)
            {
                busy = true;
                rig.Spin.Angle = (rig.Spin.Angle + rig.SpinRate / 30.0) % 360.0;
            }
        }

        if (!busy)
            _animation.Stop();
    }

    // ----- camera -----------------------------------------------------------

    private void ApplyCamera()
    {
        double pitch = _pitch * Math.PI / 180.0;
        double yaw = _yaw * Math.PI / 180.0;
        var offset = new Vector3D(
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch),
            Math.Cos(pitch) * Math.Cos(yaw));

        // TEMP DIAGNOSTIC: the self-test orbit overrides the look-at point; normal
        // operation always aims at the tube centre.
        var target = _orbitTarget ?? new Point3D(0, NoseShoulder * 0.55, 0);
        Point3D position = target + (_distance * offset);
        _camera.Position = position;
        _camera.LookDirection = target - position;
        _camera.UpDirection = new Vector3D(0, 1, 0);
    }

    /// <summary>TEMP DIAGNOSTIC: world positions of the shell ends and every pod slot.</summary>
    private void DumpTwinDiag()
    {
        if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_TWIN_DIAG") != "1")
            return;

        var lines = new List<string>
        {
            $"attitude yaw={_map.AttitudeYaw} pitch={_map.AttitudePitch} roll={_map.AttitudeRoll}",
            $"camera pos={_camera.Position} look={_camera.LookDirection}",
            $"shell tail={_tilt.Transform.Transform(new Point3D(0, 0, 0))} " +
            $"nose={_tilt.Transform.Transform(new Point3D(0, BodyHeight, 0))}",
        };

        // The pod centre is the rig chain's transform on its own origin; +Z through the
        // chain gives the face normal the mesh actually presents to the camera.
        for (int i = 0; i < _rigs.Length; i++)
        {
            Point3D centre = _rigs[i].Visual.Transform.Transform(new Point3D(0, 0, 0));
            Point3D tip = _rigs[i].Visual.Transform.Transform(new Point3D(0, 0, 1));
            lines.Add(
                $"pod{i} centre={_tilt.Transform.Transform(centre)} " +
                $"face={_tilt.Transform.Transform(tip) - _tilt.Transform.Transform(centre)}");
        }

        string dir = Path.Combine(Path.GetTempPath(), "opencode");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "twin-diag.txt"), string.Join(Environment.NewLine, lines));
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

    /// <summary>Pod box: local +Z is the face normal, embedded a third in the shell.</summary>
    private static MeshGeometry3D BuildPodBox()
    {
        var mesh = new MeshGeometry3D();
        AddBox(mesh, -0.85, 0.85, -0.95, 0.95, -0.55, 0.8);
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
        _animation.Stop();
        _animation.Tick -= OnAnimationTick;
        _map.ContainerFixChanged -= OnContainerFixChanged;
        _services.ProfileChanged -= OnProfileChanged;
        _viewModel.Modules.CollectionChanged -= OnModulesChanged;
        UnsubscribeModules();

        GC.SuppressFinalize(this);
    }

    /// <summary>Per-pod scene state: placement transforms, status material and animation targets.</summary>
    private sealed class ModuleRig
    {
        public required ModelVisual3D Visual { get; init; }
        public required TranslateTransform3D Drift { get; init; }
        public required AxisAngleRotation3D Spin { get; init; }

        /// <summary>Per-pod attitude slot between the placement translate and the mount yaw.</summary>
        public required QuaternionRotation3D Relative { get; init; }

        /// <summary>Mount yaw as a quaternion, so the pod can cancel it out of its own attitude.</summary>
        public required AttitudeOrientation.Quat MountQuat { get; init; }

        public required SolidColorBrush BodyBrush { get; init; }
        public required SolidColorBrush GlowBrush { get; init; }
        public required double Angle { get; init; }

        public double DriftProgress;
        public bool Released;
        public double SpinRate;
    }
}
