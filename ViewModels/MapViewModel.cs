using Gcs.Core.Parsing;
using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Geo;
using Gcs.Core.Health;
using Gcs.Core.Models;
using Gcs.Core.Navigation;
using Gcs.Core.Storage;
using Gcs.Core.Units;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>Which Google layer is on screen (legacy MapSatellite/MapDefault/MapTerrain buttons).</summary>
public enum MapLayer
{
    Satellite,
    Default,
    Terrain,
    Offline,
}

/// <summary>Which scene occupies the map card's centre stage.</summary>
public enum MapStage
{
    /// <summary>The 2D slippy map (GMap.NET).</summary>
    Map,

    /// <summary>The WPF 3D trajectory scene (altitude over the ground track).</summary>
    Trajectory,

    /// <summary>The live 3D globe (CesiumJS in WebView2).</summary>
    Globe,
}

/// <summary>What the 2D map says when it has no position to draw.</summary>
public enum MapEmptyState
{
    /// <summary>The map has data or is not the visible stage.</summary>
    None,

    /// <summary>No telemetry link is open and no position has arrived.</summary>
    NoLink,

    /// <summary>The link is open but no container frame has arrived yet.</summary>
    Waiting,
}

/// <summary>One GPS sample of the flight trail, in degrees with the baro altitude (m).</summary>
public readonly record struct TrailPoint(double Latitude, double Longitude, double Altitude);

/// <summary>
/// Map card (Operate workspace): container marker, GCS marker, the flight trail line, the
/// GCS fix status, the distance read-out and the zoom / layer controls - plus the switch
/// between the three centre stages (2D map, 3D trajectory scene, live 3D globe).
///
/// <para>
/// Legacy parity (Form1.cs):
/// <list type="bullet">
/// <item><c>watcher_StatusChanged</c> L734-751 - "Can't get GCS location" vs
/// "GCS location found" plus GCS Latitude <c>{0:00.0000}</c> / GCS Longitude
/// <c>{0:000.0000}</c>;</item>
/// <item><c>Map_Load</c> L753-851 - satellite provider, zoom 10 inside 0..18, two markers
/// (red container, blue GCS), haversine distance <c>{0:0000}</c> metres, "Unknown"
/// without a fix;</item>
/// <item><c>Map_Region</c> L873-910 - every frame moves the container marker to fields
/// 11/12;</item>
/// <item><c>MapSatelliteButton/MapDefaultButton/MapTerrainButton</c> L858-871 swap the
/// provider and <c>MapZoomSlider_Scroll</c> L853-856 drives <c>Map.Zoom</c>.</item>
/// </list>
/// </para>
///
/// <para>
/// Documented deviations:
/// <list type="bullet">
/// <item>The legacy distance was computed once, during load, before any telemetry had
/// arrived - so it read "Unknown" for the whole session. Here it is recomputed whenever a
/// fix changes and a number is shown only when both ends (container and GCS) have one.</item>
/// <item>The GCS fix comes from <c>Windows.Devices.Geolocation.Geolocator</c>, the .NET 10
/// replacement for the .NET Framework <c>GeoCoordinateWatcher</c> the legacy app used; the
/// status strings are unchanged.</item>
/// <item>The legacy code built <c>GMapToolTip</c> instances it never attached (dead code)
/// and never refreshed the container tooltip, which therefore kept the load-time 0,0 text.
/// Both are wired up and refreshed here - see <see cref="Services.GMapHost"/>.</item>
/// </list>
/// </para>
/// </summary>
public sealed partial class MapViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private readonly string _routePath = GcsDataPaths.RouteFile;

    public MapViewModel(GcsAppServices services)
    {
        _services = services;
        _services.FrameAccepted += OnFrameAccepted;
        _services.StreamFrameAccepted += OnStreamFrame;
        _services.LinkStateChanged += OnLinkStateChanged;
        _services.GcsLocationChanged += OnGcsLocationChanged;
        _services.UnitsChanged += OnUnitsChanged;
        _services.MapSourceChanged += OnMapSourceChanged;
        MapTilerKey = _services.Settings.MapTilerKey;
        LoadOfflineMap();
        _services.GeofenceChanged += OnUnitsChanged;

        // Seed the empty state from the link that is already configured, so a cold
        // start explains the blank map instead of leaving the operator to guess.
        IsLinkConnected = _services.LinkConnected;
        RefreshEmptyState();

        foreach (RouteWaypoint waypoint in RouteStore.Load(_routePath))
            Route.Add(waypoint);

        // A configured station position wins; otherwise ask Windows once.
        if (!TryApplyConfiguredLocation())
            _ = ResolveGcsLocationAsync();
    }

    private void OnGcsLocationChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher
            && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplyLocationChange());
            return;
        }

        ApplyLocationChange();
    }

    private void ApplyLocationChange()
    {
        _stationSetHere = false;

        if (TryApplyConfiguredLocation())
            return;

        _ = ResolveGcsLocationAsync();
    }

    private void OnUnitsChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher
            && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                UpdateDistance();
                OnPropertyChanged(nameof(RouteSummary));
            });
            return;
        }

        UpdateDistance();
        OnPropertyChanged(nameof(RouteSummary));
    }

    private bool TryApplyConfiguredLocation()
    {
        if (_services.Settings.GcsLatitude is not double latitude
            || _services.Settings.GcsLongitude is not double longitude)
        {
            return false;
        }

        GcsLatitude = latitude;
        GcsLongitude = longitude;
        GcsLatitudeText = GeoDistance.FormatLatitude(latitude);
        GcsLongitudeText = GeoDistance.FormatLongitude(longitude);
        LocationOk = true;
        LocationStatus = "Manual GCS location";
        _stationSetHere = false;
        UpdateDistance();
        return true;
    }

    // ----- station position set from Operate (this run only) ------------------

    private readonly FirstFix _firstFix = new();
    private bool _lastFixIsLive;
    private bool _stationSetHere;

    [ObservableProperty]
    private bool _isStationPicking;

    /// <summary>True while a distance can be shown at all.</summary>
    [ObservableProperty]
    private bool _hasDistance;

    /// <summary>Says what the distance is measured from when that is not the station.</summary>
    [ObservableProperty]
    private string _distanceNote = string.Empty;

    [RelayCommand]
    private void PickStation()
    {
        IsWaypointPicking = false;
        IsStationPicking = !IsStationPicking;
    }

    [RelayCommand]
    private void UseVehicleAsStation()
    {
        if (HasContainerFix && _lastFixIsLive)
            SetStation(ContainerLatitude, ContainerLongitude, "Station set from vehicle position");
    }

    [RelayCommand]
    private Task UseWindowsStation()
    {
        _stationSetHere = false;
        IsStationPicking = false;
        LocationOk = false;
        LocationStatus = "Finding GCS location...";
        UpdateDistance();
        return ResolveGcsLocationAsync();
    }

    /// <summary>The operator states where the station is: from a map click or the vehicle.</summary>
    public void SetStation(double latitude, double longitude, string status = "Station set on map")
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
            return;

        _stationSetHere = true;
        IsStationPicking = false;
        GcsLatitude = latitude;
        GcsLongitude = longitude;
        GcsLatitudeText = GeoDistance.FormatLatitude(latitude);
        GcsLongitudeText = GeoDistance.FormatLongitude(longitude);
        LocationOk = true;
        LocationStatus = status;
        UpdateDistance();
    }

    /// <summary>Container (payload) position of the last frame - legacy gpsLatitude/gpsLongitude.</summary>
    [ObservableProperty]
    private double _containerLatitude;

    [ObservableProperty]
    private double _containerLongitude;

    /// <summary>Baro altitude of the last frame - the vertical axis of the 3D scene.</summary>
    [ObservableProperty]
    private double _containerAltitude;

    /// <summary>Center the map on the first replay fix after a session review starts.</summary>
    private bool _centerOnNextFix;

    /// <summary>GCS position from the Windows location service.</summary>
    [ObservableProperty]
    private double _gcsLatitude;

    [ObservableProperty]
    private double _gcsLongitude;

    /// <summary>True once the location service returned a real position.</summary>
    [ObservableProperty]
    private bool _locationOk;

    /// <summary>
    /// Attitude the mission profile binds (custom fields Yaw / Pitch / Roll), degrees:
    /// heading compass-true, pitch nose-up, roll right-side-down. Null per axis = the
    /// profile carries no such field, which the 3D scene answers with the GPS-track
    /// fallback (<see cref="Gcs.Core.Geo.AttitudeOrientation.FromTrack"/>).
    /// </summary>
    [ObservableProperty]
    private double? _attitudeYaw;

    [ObservableProperty]
    private double? _attitudePitch;

    [ObservableProperty]
    private double? _attitudeRoll;

    /// <summary>Legacy status strings, unchanged: red until the service answers.</summary>
    [ObservableProperty]
    private string _locationStatus = "No GCS location";

    [ObservableProperty]
    private string _gcsLatitudeText = "—";

    [ObservableProperty]
    private string _gcsLongitudeText = "—";

    /// <summary>Legacy "{0:0000}" metres, or "Unknown" (L825) while a fix is missing.</summary>
    [ObservableProperty]
    private string _distanceText = "Unknown";

    /// <summary>"m" next to the distance, blank while it reads "Unknown".</summary>
    [ObservableProperty]
    private string _distanceUnit = string.Empty;

    /// <summary>Zoom slider value (legacy slider range 0..20, map clamps to 0..18).</summary>
    [ObservableProperty]
    private double _zoom = 10;

    [ObservableProperty]
    private MapLayer _layer = MapLayer.Satellite;

    /// <summary>The key the 2D map uses; empty means the Google map.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesMapTiler))]
    [NotifyPropertyChangedFor(nameof(ShowsMapTilerCredit))]
    private string _mapTilerKey = string.Empty;

    /// <summary>Why MapTiler tiles are missing; empty while they arrive.</summary>
    [ObservableProperty]
    private string _mapProblem = string.Empty;

    public bool UsesMapTiler => MapTilerKey.Length > 0;

    /// <summary>True while the tiles on screen come from MapTiler, which must be credited.</summary>
    public bool ShowsMapTilerCredit => UsesMapTiler && Layer != MapLayer.Offline;

    [ObservableProperty]
    private bool _hasOfflineMap;

    /// <summary>The credit the offline file asks for, shown while it is on screen.</summary>
    [ObservableProperty]
    private string _offlineCredit = string.Empty;

    [RelayCommand]
    private void SelectOffline()
    {
        if (HasOfflineMap)
            Layer = MapLayer.Offline;
    }

    private void LoadOfflineMap()
    {
        string path = _services.Settings.OfflineMapPath;
        if (path == _offlinePath && (path.Length == 0 || HasOfflineMap))
            return;

        _offlinePath = path;
        MbTilesFile? previous = MbTilesProvider.Instance.File;
        MbTilesFile? next = null;
        string problem = string.Empty;
        try
        {
            if (path.Length > 0)
                next = MbTilesFile.Open(path);
        }
        catch (IOException ex)
        {
            problem = ex.Message;
        }

        MbTilesProvider.Instance.File = next;
        previous?.Dispose();
        HasOfflineMap = next is not null;
        OfflineCredit = next is null ? string.Empty
            : string.Join(" \u00B7 ", new[] { next.Info.Name, next.Info.Attribution }.Where(text => text.Length > 0));
        if (next is null && Layer == MapLayer.Offline)
            Layer = MapLayer.Satellite;
        MapProblem = problem;
        KeepZoomInsideFile();
        OfflineMapChanged?.Invoke(this, EventArgs.Empty);
    }

    private string _offlinePath = string.Empty;

    /// <summary>A file covers only some zoom levels; outside them the map would be blank.</summary>
    private void KeepZoomInsideFile()
    {
        if (Layer == MapLayer.Offline && MbTilesProvider.Instance.File is { } file)
            Zoom = System.Math.Clamp(Zoom, file.Info.MinZoom, System.Math.Max(file.Info.MinZoom, file.Info.MaxZoom));
    }

    partial void OnZoomChanged(double value) => KeepZoomInsideFile();

    /// <summary>A different offline file is behind the map.</summary>
    public event EventHandler? OfflineMapChanged;

    /// <summary>True while the active telemetry link is open.</summary>
    [ObservableProperty]
    private bool _isLinkConnected;

    /// <summary>True once a container frame carried a usable GPS fix.</summary>
    [ObservableProperty]
    private bool _hasMapData;

    /// <summary>No-data message for the 2D map stage; None keeps the map visible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateBody))]
    [NotifyPropertyChangedFor(nameof(EmptyStateHint))]
    private MapEmptyState _emptyState;

    public string EmptyStateTitle => EmptyState switch
    {
        MapEmptyState.NoLink => "NO TELEMETRY LINK",
        MapEmptyState.Waiting => "WAITING FOR TELEMETRY",
        _ => string.Empty,
    };

    public string EmptyStateBody => EmptyState switch
    {
        MapEmptyState.NoLink => "The station is not connected to a telemetry link.",
        MapEmptyState.Waiting => "The link is open, but no telemetry frame has arrived yet.",
        _ => string.Empty,
    };

    public string EmptyStateHint => EmptyState switch
    {
        MapEmptyState.NoLink => "Select Connect in the Link Console below to start receiving live data.",
        MapEmptyState.Waiting => "Check that the remote endpoint is powered and transmitting.",
        _ => string.Empty,
    };

    /// <summary>
    /// Which centre-stage scene the map card shows: the 2D map, the 3D trajectory
    /// scene or the live 3D globe. Data lives here because every stage renders the
    /// same trail this view model owns - see <see cref="Services.Scene3DHost"/> and
    /// <see cref="Services.GlobeHost"/>.
    /// </summary>
    [ObservableProperty]
    private MapStage _stage = MapStage.Map;

    /// <summary>Status line shown over the globe while it boots (mirrored by GlobeHost).</summary>
    [ObservableProperty]
    private string _globeStatus = "Starting the 3D map...";

    /// <summary>True once the globe page acknowledged the bridge; the boot overlay steps aside.</summary>
    [ObservableProperty]
    private bool _globeReady;

    /// <summary>
    /// Force the globe onto its vendored offline world imagery (NaturalEarthII inside
    /// the CesiumJS payload) instead of waiting for tile errors to fall back. The page
    /// also follows the machine's own link state; this flag is the explicit override a
    /// station config can bind for fields with no internet uplink.
    /// </summary>
    [ObservableProperty]
    private bool _globeOfflineImagery;

    [RelayCommand]
    private void SelectMap() => Stage = MapStage.Map;

    [RelayCommand]
    private void SelectTrajectory() => Stage = MapStage.Trajectory;

    [RelayCommand]
    private void SelectGlobe() => Stage = MapStage.Globe;

    /// <summary>
    /// GlobeHost reports its boot state here (status text + whether the page answered
    /// the bridge). Plain method so the host has one explicit way in; GlobeHost only
    /// calls it on the UI thread.
    /// </summary>
    public void SetGlobeState(string status, bool ready)
    {
        GlobeStatus = status;
        GlobeReady = ready;
    }

    // ----- flight trail ----------------------------------------------------

    /// <summary>Hard cap on trail length; the oldest chunk is dropped past it.</summary>
    private const int MaxTrailPoints = 5000;

    private const int TrailTrimChunk = 500;

    /// <summary>GPS jitter guard: samples closer than this to the previous one are skipped.</summary>
    private const double MinTrailStepMetres = 0.5;

    /// <summary>
    /// The trail itself. Frames arrive on the link/replay thread while
    /// <see cref="ClearTrailCommand"/> runs on the UI thread, so every access locks it;
    /// the events are raised inside that lock to keep "append" and "clear" ordered
    /// against each other (subscribers only queue dispatcher work - never block).
    /// </summary>
    private readonly List<TrailPoint> _trail = new();

    /// <summary>Show / hide the trail line on the map (the data stays either way).</summary>
    [ObservableProperty]
    private bool _trailVisible = true;

    /// <summary>Points currently in the trail - shown next to the toggle.</summary>
    [ObservableProperty]
    private int _trailCount;

    /// <summary>A point joined the end of the trail (raised on the frame thread).</summary>
    public event EventHandler<TrailPoint>? TrailAppended;

    /// <summary>The oldest points were dropped after hitting <see cref="MaxTrailPoints"/>.</summary>
    public event EventHandler<int>? TrailTrimmed;

    /// <summary>The trail was emptied.</summary>
    public event EventHandler? TrailCleared;

    /// <summary>True when the container marker has a position worth centring on.</summary>
    public bool HasContainerFix => GeoDistance.HasFix(ContainerLatitude, ContainerLongitude);

    /// <summary>
    /// Raised once per frame after both coordinates landed, so the marker (and the "centre
    /// on first fix" fallback) never sees a half-updated position.
    /// </summary>
    public event EventHandler? ContainerFixChanged;

    /// <summary>Ask the map host to center on the container (or the GCS when it has no fix).</summary>
    public event EventHandler? RecenterRequested;

    [RelayCommand]
    private void Recenter() => RecenterRequested?.Invoke(this, EventArgs.Empty);

    // ----- reference route (planning only, not an uplinked mission) ---------

    public ObservableCollection<RouteWaypoint> Route { get; } = new();

    public event EventHandler? RouteChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaypointPickLabel))]
    private bool isWaypointPicking;

    [ObservableProperty]
    private string? routeError;

    public string WaypointPickLabel => IsWaypointPicking ? "Cancel pick" : "Pick on map";

    public int RouteCount => Route.Count;

    public bool HasRoute => Route.Count > 0;

    public string RouteSummary => Route.Count == 0
        ? "No reference route"
        : $"{Route.Count} waypoint(s) · " +
          Units.FormatDistanceWithUnit(RoutePlan.TotalDistanceMetres(Route), _services.UnitSystem);

    [RelayCommand]
    private void ToggleWaypointPick()
    {
        IsStationPicking = false;
        IsWaypointPicking = !IsWaypointPicking;
    }

    [RelayCommand]
    private void AddWaypointHere()
    {
        if (!HasContainerFix)
        {
            RouteError = "No container GPS fix yet.";
            return;
        }

        AddWaypointAt(ContainerLatitude, ContainerLongitude, ContainerAltitude);
    }

    /// <summary>Adds a route point from a map click or the current container position.</summary>
    public void AddWaypointAt(double latitude, double longitude, double altitude)
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            RouteError = "Waypoint coordinates are out of range.";
            return;
        }

        Route.Add(new RouteWaypoint($"WP {Route.Count + 1}", latitude, longitude, altitude));
        IsWaypointPicking = false;
        AfterRouteChanged();
    }

    [RelayCommand]
    private void RemoveLastWaypoint()
    {
        if (Route.Count == 0)
            return;

        Route.RemoveAt(Route.Count - 1);
        AfterRouteChanged();
    }

    [RelayCommand]
    private void ClearRoute()
    {
        if (Route.Count == 0)
            return;

        Route.Clear();
        AfterRouteChanged();
    }

    private void AfterRouteChanged()
    {
        RouteError = null;

        if (!RouteStore.Save(_routePath, Route, out string? error))
            RouteError = $"Could not save the route: {error}";

        OnPropertyChanged(nameof(RouteCount));
        OnPropertyChanged(nameof(HasRoute));
        OnPropertyChanged(nameof(RouteSummary));
        RouteChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void SelectSatellite() => Layer = MapLayer.Satellite;

    [RelayCommand]
    private void ZoomIn() => Zoom = System.Math.Min(18, System.Math.Round(Zoom) + 1);

    [RelayCommand]
    private void ZoomOut() => Zoom = System.Math.Max(0, System.Math.Round(Zoom) - 1);

    private void OnMapSourceChanged(object? sender, System.EventArgs e)
    {
        MapProblem = string.Empty;
        MapTilerKey = _services.Settings.MapTilerKey;
        OnPropertyChanged(nameof(ShowsMapTilerCredit));
        LoadOfflineMap();
    }

    partial void OnLayerChanged(MapLayer value)
    {
        MapProblem = string.Empty;
        OnPropertyChanged(nameof(ShowsMapTilerCredit));
        KeepZoomInsideFile();
    }

    /// <summary>One answer from MapTiler. Answers for a key no longer in use are ignored.</summary>
    public void ReportMapTile(string key, int status)
    {
        if (key != MapTilerKey)
            return;

        MapProblem = status switch
        {
            >= 200 and < 300 => string.Empty,
            401 or 403 => "MapTiler refused the API key. Check it in Settings.",
            _ => $"MapTiler could not serve this map (error {status}).",
        };
    }

    [RelayCommand]
    private void SelectDefault() => Layer = MapLayer.Default;

    [RelayCommand]
    private void SelectTerrain() => Layer = MapLayer.Terrain;

    /// <summary>Erase the flight path (the trail survives tab switches, not this button).</summary>
    [RelayCommand]
    public void ClearTrail()
    {
        lock (_trail)
        {
            _trail.Clear();
            TrailCount = 0;
            TrailCleared?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Clears the live trail and marker before a session replay. The next replayed frame
    /// establishes the first historical position; the station repairs its live state on
    /// the next accepted link frame.
    /// </summary>
    public void PrepareForReplay()
    {
        ClearTrail();

        ContainerLatitude = 0;
        ContainerLongitude = 0;
        ContainerAltitude = 0;
        _lastFixIsLive = false;
        _centerOnNextFix = true;
        ContainerFixChanged?.Invoke(this, EventArgs.Empty);
        UpdateDistance();
    }

    /// <summary>Copy of the trail, so a re-created map host can redraw what a previous one showed.</summary>
    public TrailPoint[] SnapshotTrail()
    {
        lock (_trail)
            return [.. _trail];
    }

    /// <summary>
    /// Legacy Map_Region (L873-910): the container marker follows every frame. Attitude
    /// is read first because the 3D scene consumes it in the ContainerFixChanged handler
    /// that fires at the end of this method.
    /// </summary>
    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        AttitudeSample attitude = AttitudeSample.FromCustomFields(packet.Container.CustomFields);
        AttitudeYaw = attitude.Heading;
        AttitudePitch = attitude.Pitch;
        AttitudeRoll = attitude.Roll;

        // When another source reports position, this frame must not move the marker:
        // mixing its altitude with those coordinates would place the vehicle nowhere.
        if (!packet.SuppliesPosition && _services.Profile.PositionStream() is not null)
            return;

        // A frame without a position keeps the last one rather than jumping to 0/0.
        if (packet.Has(FieldRoles.Latitude) && packet.Has(FieldRoles.Longitude))
        {
            ContainerLatitude = packet.Container.Latitude;
            ContainerLongitude = packet.Container.Longitude;
        }

        if (packet.Has(FieldRoles.Altitude))
            ContainerAltitude = packet.Container.Altitude;

        NoteOrigin(packet);
        PublishFix();
    }

    private void NoteOrigin(TelemetryPacket packet)
    {
        _lastFixIsLive = packet.Origin == TelemetryOrigin.Link;
        if (packet.Has(FieldRoles.Latitude) && packet.Has(FieldRoles.Longitude))
            _firstFix.Offer(packet.Container.Latitude, packet.Container.Longitude, _lastFixIsLive);
    }

    /// <summary>
    /// When the primary stream has no position at all (a CanSat container), the map
    /// follows the stream that does.
    /// </summary>
    private void OnStreamFrame(object? sender, TelemetryPacket packet)
    {
        // The primary stream is handled above; this is for a position that comes elsewhere.
        if (packet.IsPrimary
            || !packet.SuppliesPosition
            || !packet.Has(FieldRoles.Latitude)
            || !packet.Has(FieldRoles.Longitude))
        {
            return;
        }

        ContainerLatitude = packet.Container.Latitude;
        ContainerLongitude = packet.Container.Longitude;
        if (packet.Has(FieldRoles.Altitude))
            ContainerAltitude = packet.Container.Altitude;

        NoteOrigin(packet);
        PublishFix();
    }

    private void PublishFix()
    {
        UpdateDistance();

        // The overlay only gives way once there is a real position; a frame with an
        // empty/invalid fix must not make the map look populated.
        if (HasContainerFix && !HasMapData)
        {
            HasMapData = true;
            RefreshEmptyState();
        }

        ContainerFixChanged?.Invoke(this, EventArgs.Empty);
        AppendTrailPoint();

        if (_centerOnNextFix && HasContainerFix)
        {
            _centerOnNextFix = false;
            RecenterRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Chooses the no-data message for the 2D map stage. Replay frames count as map data
    /// (the map is genuinely showing a recorded position), but they do not count as a
    /// live link; the top bar's replay chip carries that distinction.
    /// </summary>
    private void RefreshEmptyState()
    {
        if (Stage != MapStage.Map || HasMapData)
        {
            EmptyState = MapEmptyState.None;
            return;
        }

        EmptyState = IsLinkConnected ? MapEmptyState.Waiting : MapEmptyState.NoLink;
    }

    private void OnLinkStateChanged(object? sender, EventArgs e)
    {
        IsLinkConnected = _services.LinkConnected;
        RefreshEmptyState();
    }

    partial void OnStageChanged(MapStage value) => RefreshEmptyState();

    /// <summary>
    /// Every fix joins the flight trail (the line the map draws across the ground track).
    /// Fixes without a real position are ignored, jittery repeats within
    /// <see cref="MinTrailStepMetres"/> are skipped so a hovering payload does not stack
    /// points, and the oldest <see cref="TrailTrimChunk"/> points are dropped past
    /// <see cref="MaxTrailPoints"/> so a long flight cannot grow the render cost of the
    /// map without bound.
    /// </summary>
    private void AppendTrailPoint()
    {
        lock (_trail)
        {
            if (!HasContainerFix)
                return;

            var point = new TrailPoint(ContainerLatitude, ContainerLongitude, ContainerAltitude);

            if (_trail.Count > 0)
            {
                TrailPoint last = _trail[^1];
                if (GeoDistance.HaversineMetres(
                        last.Latitude, last.Longitude, point.Latitude, point.Longitude)
                    < MinTrailStepMetres)
                {
                    return;
                }
            }

            _trail.Add(point);

            if (_trail.Count > MaxTrailPoints)
            {
                _trail.RemoveRange(0, TrailTrimChunk);
                TrailTrimmed?.Invoke(this, TrailTrimChunk);
            }

            TrailCount = _trail.Count;
            TrailAppended?.Invoke(this, point);
        }
    }

    /// <summary>
    /// Legacy <c>watcher_StatusChanged</c> (L734-751): report the GCS position or the
    /// failure text. A denied/disabled location service lands in the same "can't get"
    /// state the legacy app showed when the watcher returned an unknown position.
    /// </summary>
    private async Task ResolveGcsLocationAsync()
    {
        if (_stationSetHere || TryApplyConfiguredLocation())
            return;

        try
        {
            var locator = new Windows.Devices.Geolocation.Geolocator
            {
                DesiredAccuracyInMeters = 50,
            };

            var position = await locator.GetGeopositionAsync();

            // The operator may have set a position while the locator was
            // resolving; theirs must win.
            if (_stationSetHere || TryApplyConfiguredLocation())
                return;

            var point = position.Coordinate.Point.Position;

            GcsLatitude = point.Latitude;
            GcsLongitude = point.Longitude;
            GcsLatitudeText = GeoDistance.FormatLatitude(point.Latitude);
            GcsLongitudeText = GeoDistance.FormatLongitude(point.Longitude);
            LocationOk = true;
            LocationStatus = "GCS location found";
        }
        catch (Exception)
        {
            if (_stationSetHere || TryApplyConfiguredLocation())
                return;

            // Legacy swallowed watcher failures too and kept the red default text.
            GcsLatitude = 0;
            GcsLongitude = 0;
            // No fix: an em dash, never a plausible 00.0000 that reads as a position.
            GcsLatitudeText = "—";
            GcsLongitudeText = "—";
            LocationOk = false;
            LocationStatus = "No GCS location";
        }

        UpdateDistance();
    }

    partial void OnContainerLatitudeChanged(double value) => UpdateDistance();

    partial void OnContainerLongitudeChanged(double value) => UpdateDistance();

    /// <summary>
    /// Recomputes the GCS distance. Legacy formatted it once as <c>{0:0000}</c> metres and
    /// printed "Unknown" when the container had no fix (L821-826); a number additionally
    /// needs a GCS fix, otherwise the distance would be measured to 0/0 in the Atlantic.
    /// </summary>
    private void UpdateDistance()
    {
        // Without a station position, a live flight can still be measured from where it
        // was first heard; that never drives the geofence.
        (double Latitude, double Longitude)? from = LocationOk
            ? (GcsLatitude, GcsLongitude)
            : _lastFixIsLive ? _firstFix.Position : null;

        if (!HasContainerFix || from is not { } origin)
        {
            DistanceText = "Unknown";
            DistanceUnit = string.Empty;
            DistanceNote = string.Empty;
            HasDistance = false;
            _services.Alarms.Clear("geofence.radius");
            return;
        }

        HasDistance = true;
        DistanceNote = LocationOk ? string.Empty : "from first fix";
        double metres = GeoDistance.HaversineMetres(
            origin.Latitude, origin.Longitude, ContainerLatitude, ContainerLongitude);

        DistanceText = Units.FormatDistance(metres, _services.UnitSystem);
        // Which way to point the antenna, or to walk to recover the vehicle.
        double bearing = RoutePlan.BearingDegrees(
            new RouteWaypoint("GCS", origin.Latitude, origin.Longitude, 0),
            new RouteWaypoint("Vehicle", ContainerLatitude, ContainerLongitude, 0));
        DistanceUnit = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{Units.DistanceUnit(_services.UnitSystem)} · {bearing:000}° {RoutePlan.BearingLabel(bearing)}");

        double radius = LocationOk ? _services.Settings.GeofenceRadiusMeters : 0;
        if (radius > 0 && metres > radius)
        {
            _services.Alarms.Raise(
                "geofence.radius",
                AlarmSeverity.Warning,
                "GEOFENCE BREACH",
                "Container is outside the configured geofence radius.");
        }
        else
        {
            _services.Alarms.Clear("geofence.radius");
        }
    }

    public void Dispose()
    {
        _services.FrameAccepted -= OnFrameAccepted;
        _services.MapSourceChanged -= OnMapSourceChanged;
        _services.StreamFrameAccepted -= OnStreamFrame;
        _services.LinkStateChanged -= OnLinkStateChanged;
        _services.GcsLocationChanged -= OnGcsLocationChanged;
        _services.UnitsChanged -= OnUnitsChanged;
        _services.GeofenceChanged -= OnUnitsChanged;
        GC.SuppressFinalize(this);
    }
}
