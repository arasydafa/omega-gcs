using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GMap.NET;
using Gcs.Core.Navigation;
using Gcs.Core.Storage;
using GMap.NET.MapProviders;
using GMap.NET.WindowsPresentation;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Everything about the <see cref="GMapControl"/> that is not data: provider, zoom, cache,
/// the two markers and their tooltips. The view hands the control over with a single
/// <c>Loaded</c> line and <see cref="MapViewModel"/> keeps feeding positions - no parsing
/// or serial code lives here, and the view model never sees a GMap type.
///
/// <para>
/// Mirrors legacy <c>Map_Load</c> (Form1.cs L753-851): system web proxy,
/// <see cref="AccessMode.ServerAndCache"/>, a per-user tile cache under LocalAppData, satellite provider
/// at zoom 10 inside 0..18, centre cross hidden, a red container pin and a blue GCS pin with
/// the Google-coloured tooltip (orange fill <c>#FF9933</c>, red stroke <c>#EA4335</c>, white
/// text). The three layer buttons map to <c>MapSatellite/MapDefault/MapTerrainButton</c>
/// (L858-871) and the zoom slider to <c>MapZoomSlider_Scroll</c> (L853-856).
/// </para>
///
/// <para>
/// GMap.NET.WindowsPresentation 1.9.6 is a slimmer port than the WinForms control the
/// legacy app used: it has no overlays, no <c>GMarkerGoogle</c> and no
/// <c>RoutesEnabled</c>/<c>MarkersEnabled</c>/<c>EmptyTileColor</c> members, so markers are
/// plain <see cref="GMapMarker"/> instances with an explicit pin <c>Shape</c>.
/// </para>
/// </summary>
public sealed class GMapHost : IDisposable
{
    private static readonly Color ContainerPin = Color.FromArgb(255, 234, 67, 53); // #EA4335 red
    private static readonly Color GcsPin = Color.FromArgb(255, 66, 133, 244);      // #4285F4 blue
    private static readonly Color RoutePin = Color.FromArgb(255, 66, 133, 244);    // #4285F4 route
    private static readonly Color ToolTipFill = Color.FromRgb(255, 153, 51);        // #FF9933
    private static readonly Color ToolTipStroke = Color.FromArgb(255, 234, 67, 53); // #EA4335

    private readonly GMapControl _map;
    private readonly MapViewModel _viewModel;
    private readonly GMapMarker _containerMarker;
    private readonly GMapMarker _gcsMarker;

    /// <summary>The flight-path polyline from MapView.xaml; geometry only, styled in XAML.</summary>
    private readonly System.Windows.Shapes.Polyline _trail;

    /// <summary>The reference-route polyline from MapView.xaml.</summary>
    private readonly System.Windows.Shapes.Polyline _route;

    /// <summary>Geographic mirror of the polyline, so a pan/zoom can re-project every point.</summary>
    private readonly List<PointLatLng> _trailGeo = new();

    private readonly List<PointLatLng> _routeGeo = new();
    private readonly List<GMapMarker> _routeMarkers = new();

    private bool _centeredOnContainer;
    private bool _disposed;

    public GMapHost(
        GMapControl map,
        System.Windows.Shapes.Polyline trail,
        System.Windows.Shapes.Polyline route,
        MapViewModel viewModel)
    {
        _map = map;
        _trail = trail;
        _route = route;
        _viewModel = viewModel;

        Configure(map, viewModel);

        _containerMarker = CreateMarker(
            new PointLatLng(viewModel.ContainerLatitude, viewModel.ContainerLongitude),
            ContainerPin);
        _gcsMarker = CreateMarker(
            new PointLatLng(viewModel.GcsLatitude, viewModel.GcsLongitude),
            GcsPin);

        SetToolTip(_containerMarker, ContainerToolTipText(viewModel));
        SetToolTip(_gcsMarker, GcsToolTipText(viewModel));

        // The tab is unloaded and reloaded every time it is selected, so start clean.
        map.Markers.Clear();
        map.Markers.Add(_containerMarker);
        map.Markers.Add(_gcsMarker);
        ShowGcsMarkerWhenLocated();

        ApplyLayer(viewModel.Layer);
        ApplyZoom(viewModel.Zoom);

        if (viewModel.LocationOk)
        {
            map.Position = new PointLatLng(viewModel.GcsLatitude, viewModel.GcsLongitude);
        }
        else if (viewModel.HasContainerFix)
        {
            _centeredOnContainer = true;
            map.Position = new PointLatLng(viewModel.ContainerLatitude, viewModel.ContainerLongitude);
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.ContainerFixChanged += OnContainerFix;
        viewModel.RecenterRequested += OnRecenterRequested;

        // The tab drops its visual tree on every switch, so a fresh host must redraw the
        // trail the previous one was showing. Seed first, then subscribe: a point landing
        // between the two is at worst one missing dot in a thousands-point line.
        _trail.Points.Clear();
        _trailGeo.Clear();
        foreach (TrailPoint point in viewModel.SnapshotTrail())
        {
            var geo = new PointLatLng(point.Latitude, point.Longitude);
            _trailGeo.Add(geo);
            _trail.Points.Add(Project(geo));
        }

        _trail.Visibility = viewModel.TrailVisible ? Visibility.Visible : Visibility.Collapsed;
        _route.Visibility = Visibility.Visible;

        viewModel.TrailAppended += OnTrailAppended;
        viewModel.TrailTrimmed += OnTrailTrimmed;
        viewModel.TrailCleared += OnTrailCleared;
        viewModel.RouteChanged += OnRouteChanged;

        RebuildRoute();

        // Projection depends only on the viewport: re-run the whole trail whenever it moves.
        _map.OnMapDrag += OnMapGeometryChanged;
        _map.OnMapZoomChanged += OnMapGeometryChanged;
        _map.OnPositionChanged += OnMapPositionChanged;
        _map.OnMapTypeChanged += OnMapProviderChanged;
        MapTilerProvider.TileAnswered += OnMapTileAnswered;
        viewModel.OfflineMapChanged += OnOfflineMapChanged;
        _map.SizeChanged += OnMapSizeChanged;

        // GMap settles Core.RenderOffset on its render pass, which runs *after* this
        // Loaded-time seed - seeded points would land as raw deltas from the map centre
        // (markers self-heal through the overlay translate; an external polyline cannot).
        // Re-project once at idle, i.e. definitely after that first pass.
        _ = _map.Dispatcher.BeginInvoke(new Action(ReprojectTrail), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Legacy <c>Map_Load</c> (Form1.cs L755-774) minus the WinForms-only bits.</summary>
    private static void Configure(GMapControl map, MapViewModel viewModel)
    {
        try
        {
            GMapProvider.WebProxy = WebRequest.GetSystemWebProxy();
            GMapProvider.WebProxy.Credentials = CredentialCache.DefaultNetworkCredentials;
        }
        catch
        {
            // A proxy is optional; the map still works without one.
        }

        try
        {
            GMaps.Instance.Mode = AccessMode.ServerAndCache;
        }
        catch
        {
            // Cache mode is a performance nicety, never a hard failure.
        }

        try
        {
            // Straight to the provider in use: starting on Google and switching would
            // request Google tiles that can land under another source's attribution.
            MapTilerProvider.ApiKey = viewModel.MapTilerKey;
            map.MapProvider = ProviderFor(viewModel.Layer, viewModel.UsesMapTiler);

            // Persistent per-user cache: tiles already seen stay available with no
            // uplink at all; the cache follows OMEGAGCS_DATA_DIR for portable installs
            // and needs no write access to Program Files.
            string cache = GcsDataPaths.MapCacheDirectory;
            System.IO.Directory.CreateDirectory(cache);
            map.CacheLocation = cache + System.IO.Path.DirectorySeparatorChar;
        }
        catch
        {
            // Provider/cache problems must not take the whole tab down (legacy caught
            // everything in Map_Load too and simply returned).
        }

        map.MinZoom = 0;
        map.MaxZoom = 18;
        map.Zoom = 10;
        map.CanDragMap = true;
        map.ShowCenter = false;
        map.MouseWheelZoomEnabled = true;
        map.MouseWheelZoomType = MouseWheelZoomType.MousePositionAndCenter;
        map.Position = new PointLatLng(viewModel.GcsLatitude, viewModel.GcsLongitude);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
            return;

        OnUi(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(MapViewModel.Zoom):
                    ApplyZoom(_viewModel.Zoom);
                    break;

                case nameof(MapViewModel.Layer):
                    ApplyLayer(_viewModel.Layer);
                    break;

                case nameof(MapViewModel.MapTilerKey):
                    ApplyLayer(_viewModel.Layer);
                    // A corrected key keeps the same provider, so ask for the tiles again.
                    _map.ReloadMap();
                    break;

                case nameof(MapViewModel.GcsLatitude):
                case nameof(MapViewModel.GcsLongitude):
                    UpdateGcsMarker();
                    break;

                case nameof(MapViewModel.LocationOk):
                    ShowGcsMarkerWhenLocated();
                    // Legacy centred the map on the watcher position (L765).
                    if (_viewModel.LocationOk)
                        _map.Position = new PointLatLng(_viewModel.GcsLatitude, _viewModel.GcsLongitude);
                    break;

                case nameof(MapViewModel.TrailVisible):
                    _trail.Visibility = _viewModel.TrailVisible
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
            }
        });
    }

    /// <summary>Legacy <c>Map_Region</c> (L873-910): the container marker follows each frame.</summary>
    private void OnContainerFix(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        OnUi(UpdateContainerMarker);
    }

    /// <summary>Moves the viewport to the container (or the GCS when there is no fix).</summary>
    private void OnRecenterRequested(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        OnUi(() =>
        {
            if (_viewModel.HasContainerFix)
            {
                _centeredOnContainer = true;
                _map.Position = new PointLatLng(_viewModel.ContainerLatitude, _viewModel.ContainerLongitude);
            }
            else if (_viewModel.LocationOk)
            {
                _map.Position = new PointLatLng(_viewModel.GcsLatitude, _viewModel.GcsLongitude);
            }
        });
    }

    private void UpdateContainerMarker()
    {
        _containerMarker.Position = new PointLatLng(_viewModel.ContainerLatitude, _viewModel.ContainerLongitude);
        SetToolTip(_containerMarker, ContainerToolTipText(_viewModel));

        // Deviation: legacy never re-centred, which left the marker off-screen whenever
        // Windows location was unavailable (its only centre was the watcher fix). Centre
        // once on the first container fix in that case - and never fight a real GCS fix.
        if (!_centeredOnContainer && !_viewModel.LocationOk && _viewModel.HasContainerFix)
        {
            _centeredOnContainer = true;
            _map.Position = new PointLatLng(_viewModel.ContainerLatitude, _viewModel.ContainerLongitude);
        }
    }

    private void UpdateGcsMarker()
    {
        _gcsMarker.Position = new PointLatLng(_viewModel.GcsLatitude, _viewModel.GcsLongitude);
        SetToolTip(_gcsMarker, GcsToolTipText(_viewModel));
        ShowGcsMarkerWhenLocated();
    }

    /// <summary>Without a position the marker would sit at 0/0, a place nobody is.</summary>
    private void ShowGcsMarkerWhenLocated()
    {
        if (_gcsMarker.Shape is UIElement shape)
            shape.Visibility = _viewModel.LocationOk ? Visibility.Visible : Visibility.Collapsed;
    }

    // ----- flight trail ----------------------------------------------------

    private void OnTrailAppended(object? sender, TrailPoint point)
    {
        if (_disposed)
            return;

        OnUi(() =>
        {
            if (_disposed)
                return;

            var geo = new PointLatLng(point.Latitude, point.Longitude);
            _trailGeo.Add(geo);
            _trail.Points.Add(Project(geo));
        });
    }

    private void OnTrailTrimmed(object? sender, int count)
    {
        if (_disposed)
            return;

        OnUi(() =>
        {
            if (_disposed)
                return;

            for (var i = 0; i < count && _trailGeo.Count > 0; i++)
            {
                _trailGeo.RemoveAt(0);
                _trail.Points.RemoveAt(0);
            }
        });
    }

    private void OnTrailCleared(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        OnUi(() =>
        {
            if (_disposed)
                return;

            _trailGeo.Clear();
            _trail.Points.Clear();
        });
    }

    private void OnRouteChanged(object? sender, EventArgs e) => OnUi(RebuildRoute);

    private void RebuildRoute()
    {
        if (_disposed)
            return;

        foreach (GMapMarker marker in _routeMarkers)
            _map.Markers.Remove(marker);

        _routeMarkers.Clear();
        _routeGeo.Clear();
        _route.Points.Clear();

        foreach (RouteWaypoint waypoint in _viewModel.Route)
        {
            var geo = new PointLatLng(waypoint.Latitude, waypoint.Longitude);
            _routeGeo.Add(geo);

            GMapMarker marker = CreateMarker(geo, RoutePin);
            SetToolTip(marker, $"{waypoint.Name} · {waypoint.Latitude:0.00000}, {waypoint.Longitude:0.00000}");
            _routeMarkers.Add(marker);
            _map.Markers.Add(marker);
        }

        ReprojectRoute();
    }

    private void ReprojectRoute()
    {
        if (_disposed)
            return;

        var projected = new PointCollection(_routeGeo.Count);
        foreach (PointLatLng geo in _routeGeo)
            projected.Add(Project(geo));

        _route.Points = projected;
    }

    private void OnMapGeometryChanged() => OnUi(ReprojectTrail);

    private void OnMapPositionChanged(PointLatLng _) => OnUi(ReprojectTrail);

    private void OnMapProviderChanged(GMapProvider _) => OnUi(ReprojectTrail);

    private void OnMapSizeChanged(object? sender, SizeChangedEventArgs e) => OnUi(ReprojectTrail);

    /// <summary>
    /// Re-projects the whole trail into the current viewport. Drag, zoom and programmatic
    /// re-centres all move pixels without moving data, so the polyline (whose points are
    /// plain screen coordinates) has to follow; the container marker does this on its own.
    /// </summary>
    private void ReprojectTrail()
    {
        if (_disposed)
            return;

        if (_trailGeo.Count > 0)
        {
            var projected = new PointCollection(_trailGeo.Count);
            foreach (PointLatLng geo in _trailGeo)
                projected.Add(Project(geo));

            _trail.Points = projected;
        }

        ReprojectRoute();
    }

    private Point Project(PointLatLng geo)
    {
        GPoint local = _map.FromLatLngToLocal(geo);
        return new Point(local.X, local.Y);
    }

    private void ApplyLayer(MapLayer layer)
    {
        MapTilerProvider.ApiKey = _viewModel.MapTilerKey;
        GMapProvider provider = ProviderFor(layer, _viewModel.UsesMapTiler);

        if (!ReferenceEquals(_map.MapProvider, provider))
        {
            _map.MapProvider = provider;
            // Loads still running for the old source can leave its tiles behind.
            _map.ReloadMap();
        }
    }

    /// <summary>MapTiler once the operator has entered a key, otherwise Google as before.</summary>
    public static GMapProvider ProviderFor(MapLayer layer, bool mapTiler) => (layer, mapTiler) switch
    {
        (MapLayer.Offline, _) => MbTilesProvider.Instance,
        (MapLayer.Default, true) => MapTilerProvider.Street,
        (MapLayer.Terrain, true) => MapTilerProvider.Terrain,
        (_, true) => MapTilerProvider.Satellite,
        (MapLayer.Default, false) => GoogleMapProvider.Instance,
        (MapLayer.Terrain, false) => GoogleTerrainMapProvider.Instance,
        _ => GoogleSatelliteMapProvider.Instance,
    };

    /// <summary>A different file behind the same provider: ask for the tiles again.</summary>
    private void OnOfflineMapChanged(object? sender, EventArgs e) => OnUi(() =>
    {
        GMaps.Instance.MemoryCache.Clear();
        _map.ReloadMap();
    });

    private void OnMapTileAnswered(string key, int status) => OnUi(() => _viewModel.ReportMapTile(key, status));

    private void ApplyZoom(double zoom)
    {
        double clamped = Math.Clamp(zoom, _map.MinZoom, _map.MaxZoom);
        if (Math.Abs(_map.Zoom - clamped) > double.Epsilon)
            _map.Zoom = clamped;
    }

    /// <summary>
    /// One pin: a teardrop built from an ellipse plus a triangle with a white core, the
    /// WPF stand-in for the legacy <c>GMarkerGoogleType.red/blue</c> pins.
    /// </summary>
    private static GMapMarker CreateMarker(PointLatLng position, Color colour)
    {
        var pin = new Canvas
        {
            Width = 22,
            Height = 30,
            Background = Brushes.Transparent, // hit-testable, so the tooltip can show
        };

        var body = new Path
        {
            Fill = new SolidColorBrush(colour),
            Stroke = Brushes.White,
            StrokeThickness = 1.5,
            Data = BuildPinGeometry(),
        };
        pin.Children.Add(body);

        var core = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Brushes.White,
        };
        pin.Children.Add(core);
        Canvas.SetLeft(core, 7.5);
        Canvas.SetTop(core, 6.5);

        return new GMapMarker(position) { Shape = pin };
    }

    /// <summary>Teardrop: circle head with a tail whose tip lands on the marker point.</summary>
    private static System.Windows.Media.Geometry BuildPinGeometry()
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(11, 0), isFilled: true, isClosed: true); // tail tip
            ctx.LineTo(new Point(17.5, 17), isStroked: true, isSmoothJoin: false);
            ctx.ArcTo(
                new Point(4.5, 17),
                new Size(6.5, 6.5),
                rotationAngle: 0,
                isLargeArc: false,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: true);
            ctx.Close();
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// Legacy built its two tooltips (L785-801) but never attached them, so the default
    /// skin showed instead; attaching them here is what the legacy code intended.
    /// </summary>
    private static void SetToolTip(GMapMarker marker, string text)
    {
        if (marker.Shape is not Canvas canvas)
            return;

        if (canvas.ToolTip is not ToolTip tip)
        {
            tip = new ToolTip
            {
                Background = new SolidColorBrush(ToolTipFill),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(ToolTipStroke),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 4, 8, 4),
            };
            canvas.ToolTip = tip;
        }

        tip.Content = text;
    }

    /// <summary>Legacy container tooltip text, verbatim (L782-784), now kept current.</summary>
    private static string ContainerToolTipText(MapViewModel viewModel)
        => string.Format(
            CultureInfo.InvariantCulture,
            "Latitude : {0}, \nLongitude : {1}",
            viewModel.ContainerLatitude,
            viewModel.ContainerLongitude);

    /// <summary>Legacy GCS tooltip text, verbatim (L794-795): rounded to four decimals.</summary>
    private static string GcsToolTipText(MapViewModel viewModel)
        => string.Format(
            CultureInfo.InvariantCulture,
            "Latitude : {0}, \nLongitude : {1}",
            Math.Round(viewModel.GcsLatitude, 4),
            Math.Round(viewModel.GcsLongitude, 4));

    /// <summary>GMap objects are dependency objects: always touch them on their own thread.</summary>
    private void OnUi(Action action)
    {
        if (_map.Dispatcher.CheckAccess())
            action();
        else
            _ = _map.Dispatcher.InvokeAsync(action);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.ContainerFixChanged -= OnContainerFix;
        _viewModel.RecenterRequested -= OnRecenterRequested;
        _viewModel.TrailAppended -= OnTrailAppended;
        _viewModel.TrailTrimmed -= OnTrailTrimmed;
        _viewModel.TrailCleared -= OnTrailCleared;
        _viewModel.RouteChanged -= OnRouteChanged;

        foreach (GMapMarker marker in _routeMarkers)
            _map.Markers.Remove(marker);
        _routeMarkers.Clear();
        _map.OnMapDrag -= OnMapGeometryChanged;
        _map.OnMapZoomChanged -= OnMapGeometryChanged;
        _map.OnPositionChanged -= OnMapPositionChanged;
        _map.OnMapTypeChanged -= OnMapProviderChanged;
        MapTilerProvider.TileAnswered -= OnMapTileAnswered;
        _viewModel.OfflineMapChanged -= OnOfflineMapChanged;
        _map.SizeChanged -= OnMapSizeChanged;
        GC.SuppressFinalize(this);
    }
}
