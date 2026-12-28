using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PadX.App.ViewModels;

namespace PadX.App.Views;

public sealed class TouchTrailBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not IReadOnlyList<FingerDot> dots || dots.Count < 2)
            return Brushes.Transparent;

        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            FingerDot? previous = null;
            foreach (var dot in dots)
            {
                if (previous is { IsHead: false } start && start.Id == dot.Id)
                {
                    // The model reports the upper-left corner of the 32 px contact marker.
                    var from = new Point(start.Left + 16, start.Top + 16);
                    var to = new Point(dot.Left + 16, dot.Top + 16);
                    if ((to - from).LengthSquared > .25)
                    {
                        var tint = new SolidColorBrush(Color.FromArgb((byte)(start.Opacity * 145), 202, 222, 250));
                        var pen = new Pen(tint, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                        context.DrawLine(pen, from, to);
                    }
                }
                previous = dot;
            }
        }

        var brush = new DrawingBrush(drawing)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 600, 360),
            Stretch = Stretch.Fill
        };
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
