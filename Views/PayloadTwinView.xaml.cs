using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// The twin card's one piece of allowed code-behind: one <see cref="PayloadTwinHost"/>
/// per pane viewport (attached on Loaded, torn down on Unloaded), the shared orbit -
/// drag in any pane, every pane follows - and the per-pane wheel zoom. Meshes,
/// materials and attitude are the hosts' job, module state is PayloadTwinViewModel's -
/// there is no serial or parsing logic here.
/// </summary>
public partial class PayloadTwinView : UserControl
{
    private readonly Dictionary<Viewport3D, PayloadTwinHost> _hosts = new();

    private bool _orbiting;
    private Point _orbitLast;

    public PayloadTwinView() => InitializeComponent();

    private void OnPaneLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Viewport3D scene || _hosts.ContainsKey(scene))
            return;

        if (DataContext is not PayloadTwinViewModel card
            || scene.DataContext is not PayloadTwinModuleViewModel pane)
            return;

        _hosts[scene] = new PayloadTwinHost(scene, card, pane);
    }

    private void OnPaneUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Viewport3D scene || !_hosts.TryGetValue(scene, out PayloadTwinHost? host))
            return;

        // A profile swap rebuilds the pane list: the departing viewport takes its host.
        host.Dispose();
        _hosts.Remove(scene);
    }

    private void OnSceneUnloaded(object sender, RoutedEventArgs e)
    {
        // The workspace switch drops the visual tree of this card: sweep anything the
        // pane unloads did not catch so a re-select starts clean instead of stacking a
        // second set of hosts on the control.
        foreach (PayloadTwinHost host in _hosts.Values)
            host.Dispose();

        _hosts.Clear();
        _orbiting = false;
    }

    private void OnPaneMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender is not Viewport3D scene)
            return;

        _orbiting = true;
        _orbitLast = e.GetPosition(scene);
        scene.CaptureMouse();
    }

    private void OnPaneMouseMove(object sender, MouseEventArgs e)
    {
        if (!_orbiting || sender is not Viewport3D scene)
            return;

        // A capture can be lost without a mouse-up on this viewport (alt-tab, popup):
        // stop orbiting instead of following the bare hover afterwards.
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _orbiting = false;
            scene.ReleaseMouseCapture();
            return;
        }

        Point current = e.GetPosition(scene);

        // One shared angle: every pane host re-applies its camera on this step.
        if (DataContext is PayloadTwinViewModel card)
            card.Camera.Orbit(current.X - _orbitLast.X, current.Y - _orbitLast.Y);

        _orbitLast = current;
    }

    private void OnPaneMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Viewport3D scene)
            return;

        _orbiting = false;
        scene.ReleaseMouseCapture();
    }

    private void OnPaneWheel(object sender, MouseWheelEventArgs e)
    {
        // Zoom is per pane (model scales differ) and consumes the wheel, so the
        // card's ScrollViewer does not scroll at the same time.
        if (sender is Viewport3D scene && _hosts.TryGetValue(scene, out PayloadTwinHost? host))
        {
            host.Zoom(e.Delta);
            e.Handled = true;
        }
    }
}
