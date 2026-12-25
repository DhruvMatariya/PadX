using PadX.Core;

namespace PadX.App.Controls;

internal static class TouchpadLayout
{
    // V2 describes normalized coordinates. The preview supplies its own display aspect ratio.
    public const double AspectRatio = 1.5;
    public const double MaximumWidth = 480;

    public static (double Width, double Height) Fit(double availableWidth, double availableHeight)
    {
        var width = Math.Min(MaximumWidth, Math.Min(availableWidth, availableHeight * AspectRatio));
        return (width, width / AspectRatio);
    }

    public static (double X, double Y, double Width, double Height) Scale(Zone zone, double width, double height) =>
        (zone.X * width, zone.Y * height, zone.Width * width, zone.Height * height);
}
