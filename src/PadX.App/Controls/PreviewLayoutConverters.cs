using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PadX.App.Controls;

public sealed class ZoneCornerConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not PadX.Core.Zone zone || parameter is not CornerRadius pad)
            return new CornerRadius(0);

        double radius = pad.TopLeft;
        const double epsilon = 1e-9;
        bool left = zone.X <= epsilon, right = zone.X + zone.Width >= 1 - epsilon;
        bool top = zone.Y <= epsilon, bottom = zone.Y + zone.Height >= 1 - epsilon;
        return new CornerRadius(left && top ? radius : 0, right && top ? radius : 0,
            right && bottom ? radius : 0, left && bottom ? radius : 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ZoneMarkConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [PadX.Core.Zone z, string name])
            return "";
        if (z.Width < z.Height)
        {
            if (z.X < .001) return "L";
            if (z.X + z.Width > .999) return "R";
        }
        if (z.Width > z.Height)
        {
            if (z.Y < .001) return "T";
            if (z.Y + z.Height > .999) return "B";
        }
        var label = name.Trim();
        return label.Length == 0 ? "·" : StringInfo.GetNextTextElement(label).ToUpper(culture);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ZoneLabelVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [double width, double height] && width >= 112 && height >= 26
            ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DashboardMetricColumnsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width && width >= 650 ? 4 : 2;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
