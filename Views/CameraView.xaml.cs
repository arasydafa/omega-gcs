using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// Floating camera panel. All this file does is drag the panel: the header captures the
/// mouse and translates the panel, clamped so it can never leave the map slot it floats
/// over (the panel is anchored top-right by its OperateView layout, so the transform
/// ranges are 0 down/right from the anchor minus the edge margin). Stream state and
/// frames stay in CameraViewModel - no link or decode logic here.
/// </summary>
public partial class CameraView : UserControl
{
    /// <summary>Gap kept between the panel and the map slot edges while dragging (matches the layout margin).</summary>
    private const double Edge = 12;

    private bool _dragging;
    private Point _origin;
    private Point _start;

    public CameraView()
    {
        InitializeComponent();
    }

    private void OnHeaderDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement header || Root.RenderTransform is not TranslateTransform drag)
            return;

        if (VisualTreeHelper.GetParent(this) is not FrameworkElement parent)
            return;

        _origin = new Point(drag.X, drag.Y);
        _start = e.GetPosition(parent);
        _dragging = true;
        header.CaptureMouse();
        e.Handled = true;
    }

    private void OnHeaderMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || Root.RenderTransform is not TranslateTransform drag)
            return;

        if (VisualTreeHelper.GetParent(this) is not FrameworkElement parent)
            return;

        var pos = e.GetPosition(parent);

        // Anchored at the slot's top-right corner: X can only move left (down to the
        // opposite edge), Y only down (up to the opposite edge). Guard the degenerate
        // case where the slot is smaller than the panel so min never exceeds max.
        var minX = 2 * Edge + Root.ActualWidth - parent.ActualWidth;
        if (minX > 0)
            minX = 0;

        var maxY = parent.ActualHeight - Root.ActualHeight - 2 * Edge;
        if (maxY < 0)
            maxY = 0;

        drag.X = Math.Clamp(_origin.X + (pos.X - _start.X), minX, 0);
        drag.Y = Math.Clamp(_origin.Y + (pos.Y - _start.Y), 0, maxY);
    }

    private void OnHeaderUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;

        if (sender is UIElement header && header.IsMouseCaptured)
            header.ReleaseMouseCapture();

        e.Handled = true;
    }

    private void OnHeaderLostCapture(object sender, MouseEventArgs e) => _dragging = false;
}
