using System.Windows;
using System.Windows.Controls;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// The single piece of code-behind glue allowed in this project: hand the GMapControl to
/// <see cref="GMapHost"/> once the tab has a visual tree. Provider, zoom, markers and
/// tooltips are GMapHost's job, positions and formats are MapViewModel's - there is no
/// serial or parsing logic here.
/// </summary>
public partial class MapView : UserControl
{
    private GMapHost? _host;

    public MapView() => InitializeComponent();

    private void OnMapLoaded(object sender, RoutedEventArgs e)
    {
        if (_host is null && DataContext is MapViewModel viewModel)
            _host = new GMapHost(Map, TrailLine, viewModel);
    }

    private void OnMapUnloaded(object sender, RoutedEventArgs e)
    {
        // TabControl drops the visual tree of an unselected tab: detach so a re-select
        // starts from a clean slate instead of stacking a second host on the same control.
        _host?.Dispose();
        _host = null;
    }
}
