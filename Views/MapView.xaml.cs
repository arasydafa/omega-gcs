using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// The single piece of code-behind glue allowed in this project: hand the GMapControl to
/// <see cref="GMapHost"/>, the 3D viewport to <see cref="Scene3DHost"/> and the globe
/// view to <see cref="GlobeHost"/> once the card has a visual tree, and forward the
/// scene's orbit / zoom gestures. Provider, zoom, markers, tooltips, meshes and the web
/// bridge are the hosts' job, positions and formats are MapViewModel's - there is no
/// serial or parsing logic here.
/// </summary>
public partial class MapView : UserControl
{
    private GMapHost? _host;
    private Scene3DHost? _scene;
    private GlobeHost? _globe;

    private bool _orbiting;
    private Point _orbitLast;

    public MapView() => InitializeComponent();

    private void OnMapLoaded(object sender, RoutedEventArgs e)
    {
        if (_host is null && DataContext is MapViewModel viewModel)
            _host = new GMapHost(Map, TrailLine, RouteLine, viewModel);

        if (_scene is null && DataContext is MapViewModel sceneModel)
            _scene = new Scene3DHost(Scene3D, sceneModel);

        if (_globe is null && DataContext is MapViewModel globeModel)
        {
            _globe = new GlobeHost(Globe, globeModel);
            _globe.StateChanged += globeModel.SetGlobeState;
        }
    }

    private void OnMapLink(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.Exception ex) when (ex is System.ComponentModel.Win32Exception or System.InvalidOperationException)
        {
            // No browser to open the link with; the attribution itself stays on screen.
        }

        e.Handled = true;
    }

    private void OnMapUnloaded(object sender, RoutedEventArgs e)
    {
        // The workspace switch drops the visual tree of this card: detach so a re-select
        // starts from a clean slate instead of stacking a second host on the same control.
        _host?.Dispose();
        _host = null;
        _scene?.Dispose();
        _scene = null;
        _globe?.Dispose();
        _globe = null;
        _orbiting = false;
    }

    private void OnMapPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MapViewModel viewModel || !(viewModel.IsWaypointPicking || viewModel.IsStationPicking))
            return;

        Point point = e.GetPosition(Map);
        var geo = Map.FromLocalToLatLng((int)point.X, (int)point.Y);
        if (viewModel.IsStationPicking)
            viewModel.SetStation(geo.Lat, geo.Lng);
        else
            viewModel.AddWaypointAt(geo.Lat, geo.Lng, viewModel.ContainerAltitude);
        e.Handled = true;
    }

    // Orbit gestures for the 3D scene - view interaction only; Scene3DHost owns the
    // camera maths and the meshes.

    private void OnSceneMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        _orbiting = true;
        _orbitLast = e.GetPosition(ScenePanel);
        ScenePanel.CaptureMouse();
    }

    private void OnSceneMouseMove(object sender, MouseEventArgs e)
    {
        if (!_orbiting)
            return;

        Point current = e.GetPosition(ScenePanel);
        _scene?.Orbit(current.X - _orbitLast.X, current.Y - _orbitLast.Y);
        _orbitLast = current;
    }

    private void OnSceneMouseUp(object sender, MouseButtonEventArgs e)
    {
        _orbiting = false;
        ScenePanel.ReleaseMouseCapture();
    }

    private void OnSceneWheel(object sender, MouseWheelEventArgs e)
        => _scene?.Zoom(e.Delta);
}
