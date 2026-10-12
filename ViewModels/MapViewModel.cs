using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Geo;
using Gcs.Core.Models;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>Which Google layer is on screen (legacy MapSatellite/MapDefault/MapTerrain buttons).</summary>
public enum MapLayer
{
    Satellite,
    Default,
    Terrain,
}

/// <summary>
/// Map tab: container marker, GCS marker, the GCS fix status, the distance read-out and
/// the zoom / layer controls.
///
/// <para>
/// Legacy parity (Form1.cs):
/// <list type="bullet">
/// <item><c>watcher_StatusChanged</c> L734-751 - "Can't get GCS location" vs
/// "GCS location founded" plus GCS Latitude <c>{0:00.0000}</c> / GCS Longitude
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

    public MapViewModel(GcsAppServices services)
    {
        _services = services;
        _services.FrameAccepted += OnFrameAccepted;

        // Legacy started a GeoCoordinateWatcher in Form1_Load (L236-238).
        _ = ResolveGcsLocationAsync();
    }

    /// <summary>Container (payload) position of the last frame - legacy gpsLatitude/gpsLongitude.</summary>
    [ObservableProperty]
    private double _containerLatitude;

    [ObservableProperty]
    private double _containerLongitude;

    /// <summary>GCS position from the Windows location service.</summary>
    [ObservableProperty]
    private double _gcsLatitude;

    [ObservableProperty]
    private double _gcsLongitude;

    /// <summary>True once the location service returned a real position.</summary>
    [ObservableProperty]
    private bool _locationOk;

    /// <summary>Legacy status strings, unchanged: red until the service answers.</summary>
    [ObservableProperty]
    private string _locationStatus = "Can't get GCS location";

    [ObservableProperty]
    private string _gcsLatitudeText = "00.0000";

    [ObservableProperty]
    private string _gcsLongitudeText = "000.0000";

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

    /// <summary>True when the container marker has a position worth centring on.</summary>
    public bool HasContainerFix => GeoDistance.HasFix(ContainerLatitude, ContainerLongitude);

    /// <summary>
    /// Raised once per frame after both coordinates landed, so the marker (and the "centre
    /// on first fix" fallback) never sees a half-updated position.
    /// </summary>
    public event EventHandler? ContainerFixChanged;

    [RelayCommand]
    private void SelectSatellite() => Layer = MapLayer.Satellite;

    [RelayCommand]
    private void SelectDefault() => Layer = MapLayer.Default;

    [RelayCommand]
    private void SelectTerrain() => Layer = MapLayer.Terrain;

    /// <summary>Legacy Map_Region (L873-910): the container marker follows every frame.</summary>
    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        ContainerLatitude = packet.Container.Latitude;
        ContainerLongitude = packet.Container.Longitude;
        UpdateDistance();
        ContainerFixChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Legacy <c>watcher_StatusChanged</c> (L734-751): report the GCS position or the
    /// failure text. A denied/disabled location service lands in the same "can't get"
    /// state the legacy app showed when the watcher returned an unknown position.
    /// </summary>
    private async Task ResolveGcsLocationAsync()
    {
        try
        {
            var locator = new Windows.Devices.Geolocation.Geolocator
            {
                DesiredAccuracyInMeters = 50,
            };

            var position = await locator.GetGeopositionAsync();
            var point = position.Coordinate.Point.Position;

            GcsLatitude = point.Latitude;
            GcsLongitude = point.Longitude;
            GcsLatitudeText = GeoDistance.FormatLatitude(point.Latitude);
            GcsLongitudeText = GeoDistance.FormatLongitude(point.Longitude);
            LocationOk = true;
            LocationStatus = "GCS location founded";
        }
        catch (Exception)
        {
            // Legacy swallowed watcher failures too and kept the red default text.
            GcsLatitude = 0;
            GcsLongitude = 0;
            GcsLatitudeText = GeoDistance.FormatLatitude(0);
            GcsLongitudeText = GeoDistance.FormatLongitude(0);
            LocationOk = false;
            LocationStatus = "Can't get GCS location";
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
        if (!HasContainerFix || !LocationOk)
        {
            DistanceText = "Unknown";
            DistanceUnit = string.Empty;
            return;
        }

        double metres = GeoDistance.HaversineMetres(
            GcsLatitude, GcsLongitude, ContainerLatitude, ContainerLongitude);

        DistanceText = GeoDistance.FormatMetres(metres);
        DistanceUnit = "m";
    }

    public void Dispose()
    {
        _services.FrameAccepted -= OnFrameAccepted;
        GC.SuppressFinalize(this);
    }
}
