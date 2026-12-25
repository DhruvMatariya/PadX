using System.Windows;
using System.Windows.Controls;
using PadX.Core;

namespace PadX.App.Controls;

public sealed class ZoneMapPanel : Panel
{
    public static readonly DependencyProperty GeometryProperty = DependencyProperty.RegisterAttached(
        "Geometry", typeof(Zone), typeof(ZoneMapPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsParentMeasure |
            FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static Zone? GetGeometry(DependencyObject element) => (Zone?)element.GetValue(GeometryProperty);
    public static void SetGeometry(DependencyObject element, Zone? value) => element.SetValue(GeometryProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var (width, height) = TouchpadLayout.Fit(availableSize.Width, availableSize.Height);
        foreach (FrameworkElement child in InternalChildren)
        {
            if (GetGeometry(child) is { } zone)
            {
                var bounds = TouchpadLayout.Scale(zone, width, height);
                child.Measure(new Size(bounds.Width, bounds.Height));
            }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (width, height) = TouchpadLayout.Fit(finalSize.Width, finalSize.Height);
        foreach (FrameworkElement child in InternalChildren)
        {
            if (GetGeometry(child) is { } zone)
            {
                var bounds = TouchpadLayout.Scale(zone, width, height);
                child.Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            }
        }
        return finalSize;
    }
}
