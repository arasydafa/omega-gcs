using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// The twin card's one piece of allowed code-behind: hand the viewport to
/// <see cref="PayloadTwinHost"/> once the card has a visual tree and forward the
/// orbit / zoom gestures. Meshes, materials and attitude are the host's job, module
/// state is PayloadTwinViewModel's - there is no serial or parsing logic here.
/// </summary>
public partial class PayloadTwinView : UserControl
{
    private PayloadTwinHost? _host;

    private bool _orbiting;
    private Point _orbitLast;

    public PayloadTwinView() => InitializeComponent();

    private void OnSceneLoaded(object sender, RoutedEventArgs e)
    {
        if (_host is null && DataContext is PayloadTwinViewModel viewModel)
            _host = new PayloadTwinHost(TwinScene, viewModel);
    }

    private void OnSceneUnloaded(object sender, RoutedEventArgs e)
    {
        // The workspace switch drops the visual tree of this card: detach so a
        // re-select starts clean instead of stacking a second host on the control.
        _host?.Dispose();
        _host = null;
        _orbiting = false;
    }

    private void OnSceneMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        _orbiting = true;
        _orbitLast = e.GetPosition(TwinScene);
        TwinScene.CaptureMouse();
    }

    private void OnSceneMouseMove(object sender, MouseEventArgs e)
    {
        if (!_orbiting)
            return;

        Point current = e.GetPosition(TwinScene);
        _host?.Orbit(current.X - _orbitLast.X, current.Y - _orbitLast.Y);
        _orbitLast = current;
    }

    private void OnSceneMouseUp(object sender, MouseButtonEventArgs e)
    {
        _orbiting = false;
        TwinScene.ReleaseMouseCapture();
    }

    private void OnSceneWheel(object sender, MouseWheelEventArgs e)
        => _host?.Zoom(e.Delta);
}
