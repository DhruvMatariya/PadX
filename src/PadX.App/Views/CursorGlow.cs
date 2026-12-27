using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PadX.App.Views;

/// <summary>Moves a small, non-interactive light within its host without remeasuring the page.</summary>
public sealed class CursorGlow : Canvas
{
    private const double Radius = 96;
    private readonly TranslateTransform offset = new();
    private UIElement? host;
    private bool showing;

    public CursorGlow()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Opacity = 0;
        var light = new RadialGradientBrush();
        light.GradientStops.Add(new(Color.FromArgb(20, 121, 228, 206), 0));
        light.GradientStops.Add(new(Color.FromArgb(8, 121, 228, 206), .46));
        light.GradientStops.Add(new(Color.FromArgb(0, 121, 228, 206), 1));
        light.Freeze();
        Children.Add(new Border
        {
            Background = light, Width = Radius * 2, Height = Radius * 2, RenderTransform = offset
        });

        Loaded += (_, _) =>
        {
            host = (UIElement)VisualTreeHelper.GetParent(this);
            host.PreviewMouseMove += MoveLight;
            host.MouseLeave += Leave;
        };
        Unloaded += (_, _) =>
        {
            if (host == null) return;
            host.PreviewMouseMove -= MoveLight;
            host.MouseLeave -= Leave;
            host = null;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) ShowLight(false);
        };
    }

    private void MoveLight(object sender, MouseEventArgs args)
    {
        if (!IsVisible) return;
        var point = args.GetPosition(this);
        offset.X = point.X - Radius;
        offset.Y = point.Y - Radius;
        ShowLight(true);
    }

    private void Leave(object sender, MouseEventArgs args) => ShowLight(false);

    private void ShowLight(bool visible)
    {
        if (visible == showing) return;
        showing = visible;
        double from = Opacity;
        Opacity = visible ? 1 : 0;
        BeginAnimation(OpacityProperty, IsVisible && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(from, visible ? 1 : 0, TimeSpan.FromMilliseconds(visible ? 110 : 170))
                { FillBehavior = FillBehavior.Stop }
            : null);
    }
}
