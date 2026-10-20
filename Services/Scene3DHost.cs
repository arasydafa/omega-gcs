using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Gcs.Core.Geo;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// The 3D scene behind the map card's 3D mode, built entirely from WPF's built-in
/// Media3D - no external 3D package: a ground grid plane, the flight trajectory as an
/// orange tube (the same colour the map trail uses), a navy vehicle cone on the latest
/// fix and a green start marker.
///
/// <para>
/// Geometry: the trail arrives in degrees plus baro altitude; it is projected to local
/// metres around the first fix (equirectangular - plenty accurate at GCS scale) with
/// altitude as the vertical axis, so the tube shows what the 2D map cannot: the climb
/// and descent. The tube is a four-sided pipe grown segment by segment using parallel
/// transport frames (no twisting on curves); it is rebuilt from
/// <see cref="MapViewModel.SnapshotTrail"/> whenever the trail is trimmed or cleared,
/// or when the path outgrows the ground grid.
/// </para>
///
/// <para>
/// Frames arrive on the link thread while the mouse handlers run on the UI thread, so
/// every update is marshalled through the viewport's dispatcher - the same contract
/// <see cref="GMapHost"/> keeps for the map.
/// </para>
/// </summary>
public sealed class Scene3DHost : IDisposable
{
    private const double DegLatMetres = 110540.0;
    private const double DegLonMetres = 111320.0;

    private const double MinPitch = 8.0;
    private const double MaxPitch = 88.0;
    private const double MinDistance = 15.0;
    private const double MaxDistance = 60000.0;

    /// <summary>Trajectory colour, identical to the polyline on the 2D map.</summary>
    private static readonly Color TrailColor = Color.FromRgb(0xFF, 0x99, 0x33);

    private readonly Viewport3D _viewport;
    private readonly MapViewModel _viewModel;
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 45 };

    private readonly ModelVisual3D _ground = new();
    private readonly ModelVisual3D _trajectory = new();
    private readonly ModelVisual3D _vehicle = new();
    private readonly ModelVisual3D _start = new();

    private readonly MeshGeometry3D _trajectoryMesh = new();
    private readonly GeometryModel3D _trajectoryModel;

    private readonly Transform3DGroup _vehicleTransform = new();
    private readonly QuaternionRotation3D _vehicleRotation = new(Quaternion.Identity);
    private readonly TranslateTransform3D _vehicleTranslate = new();

    // Projection origin: fixed for the lifetime of this host so incremental appends and
    // full rebuilds agree on world coordinates; reset only when the trail is emptied.
    private bool _originSet;
    private double _lat0;
    private double _lon0;
    private double _alt0;

    private readonly List<Point3D> _local = new();

    // Incremental tube state: the ring and transport normal at the last appended point.
    private Point3D _lastPoint;
    private Point3D[]? _lastRing;
    private Vector3D _lastNormal;

    // Scene metrics, chosen by the last full rebuild.
    private double _tubeRadius = 3.0;
    private double _gridX0;
    private double _gridX1;
    private double _gridZ0;
    private double _gridZ1;
    private double _planeY = -10.0;

    private double _minX;
    private double _maxX;
    private double _minY;
    private double _maxY;
    private double _minZ;
    private double _maxZ;
    private bool _hasBounds;

    // Vehicle marker: heading is the per-frame velocity of the container fix.
    private Point3D? _previousFix;
    private Vector3D _vehicleDirection = new(0, 1, 0);

    // Orbit camera state (spherical around the look-at target).
    private double _yaw = 45.0;
    private double _pitch = 35.0;
    private double _distance = 600.0;
    private Point3D _target;
    private bool _userMoved;

    private bool _disposed;

    public Scene3DHost(Viewport3D viewport, MapViewModel viewModel)
    {
        _viewport = viewport;
        _viewModel = viewModel;

        var lights = new ModelVisual3D();
        var lightGroup = new Model3DGroup();
        lightGroup.Children.Add(new AmbientLight(Color.FromRgb(166, 172, 184)));
        lightGroup.Children.Add(new DirectionalLight(Color.FromRgb(255, 255, 255), new Vector3D(-0.4, -1, -0.6)));
        lights.Content = lightGroup;

        var trailMaterial = new DiffuseMaterial(FrozenBrush(TrailColor));
        _trajectoryModel = new GeometryModel3D(_trajectoryMesh, trailMaterial)
        {
            BackMaterial = trailMaterial,
        };
        _trajectory.Content = _trajectoryModel;

        _vehicleTransform.Children.Add(new RotateTransform3D(_vehicleRotation));
        _vehicleTransform.Children.Add(_vehicleTranslate);
        _vehicle.Transform = _vehicleTransform;

        _viewport.Camera = _camera;
        _viewport.Children.Add(lights);
        _viewport.Children.Add(_ground);
        _viewport.Children.Add(_trajectory);
        _viewport.Children.Add(_start);
        _viewport.Children.Add(_vehicle);

        ApplyCamera();

        // Seed first, then subscribe - the same ordering GMapHost uses, so a point
        // landing between the two is at worst one missing segment of tube.
        Rebuild();
        if (!_viewModel.TrailVisible)
            _trajectory.Content = null;

        _viewModel.TrailAppended += OnTrailAppended;
        _viewModel.TrailTrimmed += OnTrailTrimmed;
        _viewModel.TrailCleared += OnTrailCleared;
        _viewModel.ContainerFixChanged += OnContainerFix;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    // ----- input from the view (UI thread) ---------------------------------

    /// <summary>Drag the scene: yaw follows the horizontal delta, pitch the vertical one.</summary>
    public void Orbit(double dx, double dy)
    {
        _userMoved = true;
        _yaw -= dx * 0.35;
        _pitch = Math.Clamp(_pitch + dy * 0.35, MinPitch, MaxPitch);
        ApplyCamera();
    }

    /// <summary>Mouse wheel zoom towards the target, clamped to sane scene scales.</summary>
    public void Zoom(int delta)
    {
        _userMoved = true;
        _distance = Math.Clamp(_distance * (delta > 0 ? 0.88 : 1.14), MinDistance, MaxDistance);
        ApplyCamera();
    }

    // ----- view-model events (frame thread -> dispatcher) -------------------

    private void OnTrailAppended(object? sender, TrailPoint point)
        => OnUi(() => Append(point));

    private void OnTrailTrimmed(object? sender, int count)
        => OnUi(Rebuild);

    private void OnTrailCleared(object? sender, EventArgs e)
        => OnUi(Rebuild);

    private void OnContainerFix(object? sender, EventArgs e)
        => OnUi(MoveVehicle);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapViewModel.TrailVisible))
            OnUi(() => _trajectory.Content = _viewModel.TrailVisible ? _trajectoryModel : null);
    }

    /// <summary>GMap objects are dependency objects: always touch them on their own thread.</summary>
    private void OnUi(Action action)
    {
        if (_viewport.Dispatcher.CheckAccess())
            action();
        else
            _ = _viewport.Dispatcher.InvokeAsync(action);
    }

    // ----- scene construction ----------------------------------------------

    /// <summary>
    /// Re-projects the whole trail and rebuilds every mesh. Also the seeding path: a
    /// fresh host starts here, and so does a host whose trail was trimmed (the origin
    /// stays put, so nothing on screen jumps) or emptied (the origin resets).
    /// </summary>
    private void Rebuild()
    {
        if (_disposed)
            return;

        TrailPoint[] snapshot = _viewModel.SnapshotTrail();

        if (snapshot.Length == 0)
        {
            // The trail is empty: forget the origin (the next fix starts a new scene)
            // and clear every mesh.
            _originSet = false;
            _local.Clear();
            _hasBounds = false;
            _previousFix = null;
            _trajectoryMesh.Positions.Clear();
            _trajectoryMesh.TriangleIndices.Clear();
            _ground.Content = null;
            _start.Content = null;
            _vehicle.Content = null;
            return;
        }

        if (!_originSet)
        {
            _lat0 = snapshot[0].Latitude;
            _lon0 = snapshot[0].Longitude;
            _alt0 = snapshot[0].Altitude;
            _originSet = true;
        }

        _local.Clear();
        _hasBounds = false;
        foreach (TrailPoint point in snapshot)
            AddLocal(ToLocal(point));

        // Scene metrics: tube and cone scale with the extent, the ground grid covers it
        // with margin and the plane sits just under the lowest point of the flight.
        double extentX = _maxX - _minX;
        double extentZ = _maxZ - _minZ;
        double extentY = _maxY - _minY;
        double span = Math.Max(Math.Max(extentX, extentZ), 100.0);
        _tubeRadius = Math.Max(span * 0.006, 1.2);

        double gridSize = NiceSize(Math.Max(Math.Max(extentX, extentZ) * 1.4, 200.0));
        double centerX = (_minX + _maxX) / 2.0;
        double centerZ = (_minZ + _maxZ) / 2.0;
        _gridX0 = centerX - gridSize / 2.0;
        _gridX1 = centerX + gridSize / 2.0;
        _gridZ0 = centerZ - gridSize / 2.0;
        _gridZ1 = centerZ + gridSize / 2.0;
        _planeY = _minY - Math.Max(extentY * 0.08, 5.0);

        BuildGround(gridSize / 10.0);
        BuildTube();
        BuildStart();
        BuildVehicle();

        if (!_userMoved)
            FitCamera();

        MoveVehicle();
    }

    /// <summary>
    /// Appends the newest trail point: an incremental tube segment when the path stays
    /// inside the current grid, a full rebuild when it climbs out of bounds (cheap at
    /// the 5000-point trail cap, and it keeps plane/grid/metrics consistent).
    /// </summary>
    private void Append(TrailPoint trailPoint)
    {
        if (_disposed)
            return;

        if (!_originSet || _local.Count == 0)
        {
            Rebuild();
            return;
        }

        Point3D point = ToLocal(trailPoint);
        if (point == _local[^1])
            return;

        double marginX = (_gridX1 - _gridX0) * 0.1;
        double marginZ = (_gridZ1 - _gridZ0) * 0.1;
        if (point.X < _gridX0 + marginX || point.X > _gridX1 - marginX
            || point.Z < _gridZ0 + marginZ || point.Z > _gridZ1 - marginZ
            || point.Y < _planeY + 5.0)
        {
            Rebuild();
            return;
        }

        ExtendTube(_trajectoryMesh, point);
        AddLocal(point);
    }

    private void MoveVehicle()
    {
        if (_disposed || !_originSet || !_viewModel.HasContainerFix)
            return;

        Point3D point = ToLocal(new TrailPoint(
            _viewModel.ContainerLatitude, _viewModel.ContainerLongitude, _viewModel.ContainerAltitude));

        if (_previousFix is { } previous)
        {
            Vector3D velocity = point - previous;
            if (velocity.Length > 0.5)
            {
                velocity.Normalize();
                _vehicleDirection = velocity;
            }
        }

        _previousFix = point;

        // Attitude: every axis the mission profile binds (custom fields Yaw / Pitch /
        // Roll) comes straight from telemetry; the rest is what the GPS track proves -
        // heading and climb angle of the recent motion - and roll stays level. The math
        // is pure Gcs.Core.Geo (unit-tested); here it is only wrapped for WPF, whose
        // Quaternion constructor is scalar-last (X, Y, Z, W) like Core's Quat.
        (double trackHeading, double trackPitch) = AttitudeOrientation.FromTrack(
            _vehicleDirection.X, _vehicleDirection.Y, -_vehicleDirection.Z);

        AttitudeOrientation.Quat attitude = AttitudeOrientation.Quaternion(
            _viewModel.AttitudeYaw ?? trackHeading,
            _viewModel.AttitudePitch ?? trackPitch,
            _viewModel.AttitudeRoll ?? 0.0);

        _vehicleRotation.Quaternion = new Quaternion(
            attitude.X, attitude.Y, attitude.Z, attitude.W);

        double h = _tubeRadius * 4.5;
        _vehicleTranslate.OffsetX = point.X - _vehicleDirection.X * (h * 0.5);
        _vehicleTranslate.OffsetY = point.Y - _vehicleDirection.Y * (h * 0.5);
        _vehicleTranslate.OffsetZ = point.Z - _vehicleDirection.Z * (h * 0.5);
    }

    // ----- projection -------------------------------------------------------

    /// <summary>Degrees + altitude to local metres: +X east, +Y up, -Z north.</summary>
    private Point3D ToLocal(TrailPoint point)
    {
        double north = (point.Latitude - _lat0) * DegLatMetres;
        double east = (point.Longitude - _lon0) * DegLonMetres * Math.Cos(_lat0 * Math.PI / 180.0);
        return new Point3D(east, point.Altitude - _alt0, -north);
    }

    private void AddLocal(Point3D point)
    {
        _local.Add(point);
        if (!_hasBounds)
        {
            _minX = _maxX = point.X;
            _minY = _maxY = point.Y;
            _minZ = _maxZ = point.Z;
            _hasBounds = true;
        }
        else
        {
            _minX = Math.Min(_minX, point.X);
            _maxX = Math.Max(_maxX, point.X);
            _minY = Math.Min(_minY, point.Y);
            _maxY = Math.Max(_maxY, point.Y);
            _minZ = Math.Min(_minZ, point.Z);
            _maxZ = Math.Max(_maxZ, point.Z);
        }
    }

    // ----- mesh builders ----------------------------------------------------

    private void BuildGround(double spacing)
    {
        var plane = new MeshGeometry3D();
        AddQuad(plane, _gridX0, _gridX1, _gridZ0, _gridZ1, _planeY);

        var lines = new MeshGeometry3D();
        double width = Math.Max(spacing * 0.015, 0.6);
        double y0 = _planeY + 0.4;
        double y1 = _planeY + 1.2;

        for (double x = _gridX0; x <= _gridX1 + 1e-6; x += spacing)
            AddBox(lines, x - width, x + width, y0, y1, _gridZ0, _gridZ1);

        for (double z = _gridZ0; z <= _gridZ1 + 1e-6; z += spacing)
            AddBox(lines, _gridX0, _gridX1, y0, y1, z - width, z + width);

        Color surface = KeyColor("Brush.Surface", Color.FromRgb(0xFA, 0xFB, 0xFD));
        var planeMaterial = new DiffuseMaterial(FrozenBrush(surface));
        var lineMaterial = new DiffuseMaterial(FrozenBrush(KeyColor("Brush.Border", Color.FromRgb(0xE1, 0xE6, 0xEF))));

        var group = new Model3DGroup();
        group.Children.Add(new GeometryModel3D(plane, planeMaterial) { BackMaterial = planeMaterial });
        group.Children.Add(new GeometryModel3D(lines, lineMaterial));
        _ground.Content = group;
    }

    /// <summary>The whole tube in one pass: seed a ring at the first point, then extend.</summary>
    private void BuildTube()
    {
        _trajectoryMesh.Positions.Clear();
        _trajectoryMesh.TriangleIndices.Clear();
        _lastRing = null;
        _lastNormal = default;
        _lastPoint = _local[0];

        for (int i = 1; i < _local.Count; i++)
            ExtendTube(_trajectoryMesh, _local[i]);
    }

    /// <summary>
    /// Grow the four-sided pipe by one segment using parallel transport: the previous
    /// ring's normal is re-projected onto the new segment plane, which keeps the tube
    /// from twisting along curves. Appends 4 vertices / 8 triangles per segment.
    /// </summary>
    private void ExtendTube(MeshGeometry3D mesh, Point3D to)
    {
        Vector3D tangent = to - _lastPoint;
        double length = tangent.Length;
        if (length < 1e-9)
            return;
        tangent /= length;

        Vector3D normal = _lastNormal - tangent * Vector3D.DotProduct(_lastNormal, tangent);
        if (normal.Length < 1e-6)
        {
            normal = Math.Abs(tangent.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
            normal -= tangent * Vector3D.DotProduct(normal, tangent);
        }

        normal.Normalize();
        Vector3D binormal = Vector3D.CrossProduct(tangent, normal);

        if (_lastRing is null)
        {
            foreach (Point3D p in Ring(_lastPoint, normal, binormal, _tubeRadius))
                mesh.Positions.Add(p);
            _lastNormal = normal;
        }

        Point3D[] ring = Ring(to, normal, binormal, _tubeRadius);
        int current = mesh.Positions.Count;
        foreach (Point3D p in ring)
            mesh.Positions.Add(p);

        int previous = current - 4;
        for (int k = 0; k < 4; k++)
        {
            int k2 = (k + 1) % 4;
            AddTriangle(mesh, previous + k, previous + k2, current + k2);
            AddTriangle(mesh, previous + k, current + k2, current + k);
        }

        _lastRing = ring;
        _lastNormal = normal;
        _lastPoint = to;
    }

    private void BuildStart()
    {
        _start.Content = new GeometryModel3D(
            BuildOctahedron(_tubeRadius * 2.4),
            new DiffuseMaterial(FrozenBrush(KeyColor("Brush.Success", Color.FromRgb(0x16, 0xA3, 0x4A)))));

        Point3D first = _local[0];
        _start.Transform = new TranslateTransform3D(first.X, first.Y, first.Z);
    }

    /// <summary>
    /// The vehicle rocket, rebuilt whenever the scene metrics change: navy body and nose,
    /// orange fins in the trail colour. The fins are load-bearing, not decoration - a
    /// body of revolution cannot show roll, and showing roll is the point of the
    /// attitude marker.
    /// </summary>
    private void BuildVehicle()
    {
        double radius = _tubeRadius * 1.3;
        double height = _tubeRadius * 4.5;

        var bodyMaterial = new DiffuseMaterial(
            FrozenBrush(KeyColor("Brush.Navy", Color.FromRgb(0x1E, 0x3A, 0x5F))));
        var finMaterial = new DiffuseMaterial(FrozenBrush(TrailColor));

        var body = new GeometryModel3D(BuildRocketBody(radius, height), bodyMaterial)
        {
            BackMaterial = bodyMaterial,
        };
        var fins = new GeometryModel3D(BuildRocketFins(radius, height), finMaterial)
        {
            BackMaterial = finMaterial,
        };

        var rocket = new Model3DGroup();
        rocket.Children.Add(body);
        rocket.Children.Add(fins);
        _vehicle.Content = rocket;
    }

    /// <summary>Slender body along +Y with a pointed nose (base at y = 0, tip at y = height).</summary>
    private static MeshGeometry3D BuildRocketBody(double radius, double height)
    {
        const int sides = 12;
        const int centre = 2 * sides;
        int apex = centre + 1;
        double shoulder = height * 0.68; // where the nose cone starts
        var mesh = new MeshGeometry3D();

        for (int k = 0; k < sides; k++)
        {
            double angle = k * (2.0 * Math.PI / sides);
            double x = radius * Math.Cos(angle);
            double z = radius * Math.Sin(angle);
            mesh.Positions.Add(new Point3D(x, 0, z));
            mesh.Positions.Add(new Point3D(x, shoulder, z));
        }

        mesh.Positions.Add(new Point3D(0, 0, 0));
        mesh.Positions.Add(new Point3D(0, height, 0));

        for (int k = 0; k < sides; k++)
        {
            int next = (k + 1) % sides;

            // Body side quad: base k -> base next -> shoulder next -> shoulder k.
            AddTriangle(mesh, k, next, sides + next);
            AddTriangle(mesh, k, sides + next, sides + k);

            // Nose: shoulder ring up to the apex.
            AddTriangle(mesh, sides + k, sides + next, apex);

            // Base cap, so the rocket reads solid from below too.
            AddTriangle(mesh, centre, next, k);
        }

        return mesh;
    }

    /// <summary>Three swept trapezoid fins around the base - one radial plate each.</summary>
    private static MeshGeometry3D BuildRocketFins(double radius, double height)
    {
        const int finCount = 3;
        double finHeight = height * 0.32;
        double outer = radius * 1.8;
        double tip = finHeight * 0.4;
        var mesh = new MeshGeometry3D();

        for (int k = 0; k < finCount; k++)
        {
            double angle = k * (2.0 * Math.PI / finCount);
            double c = Math.Cos(angle);
            double s = Math.Sin(angle);

            int b = mesh.Positions.Count;
            mesh.Positions.Add(new Point3D(radius * c, 0, radius * s));           // inner low
            mesh.Positions.Add(new Point3D(radius * c, finHeight, radius * s));   // inner high
            mesh.Positions.Add(new Point3D(outer * c, 0, outer * s));             // outer low
            mesh.Positions.Add(new Point3D(outer * c, tip, outer * s));           // outer high (swept)

            AddTriangle(mesh, b + 0, b + 2, b + 3);
            AddTriangle(mesh, b + 0, b + 3, b + 1);
        }

        return mesh;
    }

    private static Point3D[] Ring(Point3D center, Vector3D normal, Vector3D binormal, double radius)
    {
        var ring = new Point3D[4];
        for (int k = 0; k < 4; k++)
        {
            double angle = k * (Math.PI / 2.0);
            ring[k] = center
                + (radius * Math.Cos(angle)) * normal
                + (radius * Math.Sin(angle)) * binormal;
        }

        return ring;
    }

    private static MeshGeometry3D BuildOctahedron(double size)
    {
        var mesh = new MeshGeometry3D();
        mesh.Positions.Add(new Point3D(size, 0, 0));
        mesh.Positions.Add(new Point3D(-size, 0, 0));
        mesh.Positions.Add(new Point3D(0, size, 0));
        mesh.Positions.Add(new Point3D(0, -size, 0));
        mesh.Positions.Add(new Point3D(0, 0, size));
        mesh.Positions.Add(new Point3D(0, 0, -size));

        AddTriangle(mesh, 0, 2, 4);
        AddTriangle(mesh, 2, 1, 4);
        AddTriangle(mesh, 1, 3, 4);
        AddTriangle(mesh, 3, 0, 4);
        AddTriangle(mesh, 2, 0, 5);
        AddTriangle(mesh, 1, 2, 5);
        AddTriangle(mesh, 3, 1, 5);
        AddTriangle(mesh, 0, 3, 5);
        return mesh;
    }

    private static void AddQuad(MeshGeometry3D mesh, double x0, double x1, double z0, double z1, double y)
    {
        int b = mesh.Positions.Count;
        mesh.Positions.Add(new Point3D(x0, y, z0));
        mesh.Positions.Add(new Point3D(x1, y, z0));
        mesh.Positions.Add(new Point3D(x1, y, z1));
        mesh.Positions.Add(new Point3D(x0, y, z1));
        AddTriangle(mesh, b, b + 1, b + 2);
        AddTriangle(mesh, b, b + 2, b + 3);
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

    // ----- camera -----------------------------------------------------------

    private void FitCamera()
    {
        _target = new Point3D(
            (_minX + _maxX) / 2.0,
            (_minY + _maxY) / 2.0,
            (_minZ + _maxZ) / 2.0);

        double radius = Math.Max(
            Math.Sqrt(
                Math.Pow((_maxX - _minX) / 2.0, 2)
                + Math.Pow((_maxZ - _minZ) / 2.0, 2)
                + Math.Pow((_maxY - _minY) / 2.0, 2)),
            40.0);

        // Fit the bounding sphere into the vertical FOV with margin: without it a trail
        // end sitting on the sphere silhouette lands exactly on the viewport edge, where
        // perspective swallows half the marker.
        double halfFovRadians = _camera.FieldOfView / 2.0 * Math.PI / 180.0;
        _distance = Math.Clamp(radius / Math.Sin(halfFovRadians) * 1.2, MinDistance, MaxDistance);
        ApplyCamera();
    }

    private void ApplyCamera()
    {
        double pitch = _pitch * Math.PI / 180.0;
        double yaw = _yaw * Math.PI / 180.0;
        var offset = new Vector3D(
            Math.Cos(pitch) * Math.Sin(yaw),
            Math.Sin(pitch),
            Math.Cos(pitch) * Math.Cos(yaw));

        Point3D position = _target + (_distance * offset);
        _camera.Position = position;
        _camera.LookDirection = _target - position;
        _camera.UpDirection = new Vector3D(0, 1, 0);
    }

    // ----- small geometry helpers ------------------------------------------

    private static double NiceSize(double value)
    {
        if (value <= 0)
            return 100.0;

        double power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        double normalized = value / power;
        double mantissa = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return mantissa * power;
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color KeyColor(string key, Color fallback)
        => Application.Current?.TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _viewModel.TrailAppended -= OnTrailAppended;
        _viewModel.TrailTrimmed -= OnTrailTrimmed;
        _viewModel.TrailCleared -= OnTrailCleared;
        _viewModel.ContainerFixChanged -= OnContainerFix;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        GC.SuppressFinalize(this);
    }
}
