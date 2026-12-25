using System.Windows;
using System.Windows.Media;
using Gcs.Core.Health;

namespace Omega_Ground_Control_Station.Views;

/// <summary>Draws a <see cref="TrendShape"/> as a plain line; no axes, no animation.</summary>
public sealed class TrendLine : FrameworkElement
{
    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(
        nameof(Shape), typeof(TrendShape), typeof(TrendLine),
        new FrameworkPropertyMetadata(TrendShape.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(TrendLine),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public TrendShape Shape
    {
        get => (TrendShape)GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        const double inset = 2;
        double width = ActualWidth - (2 * inset);
        double height = ActualHeight - (2 * inset);
        if (width <= 0 || height <= 0 || Shape is null)
            return;

        var pen = new Pen(Stroke, 2);
        Point At(TrendPoint point) => new(inset + (point.X * width), inset + ((1 - point.Y) * height));

        foreach (IReadOnlyList<TrendPoint> segment in Shape.Segments)
        {
            for (int i = 1; i < segment.Count; i++)
                drawingContext.DrawLine(pen, At(segment[i - 1]), At(segment[i]));
        }
    }
}
