#if WINDOWS
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
using Microsoft.Win32;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.Presentation;

public partial class LevelWidget : UserControl
{
    private static PropertyMetadata AppearanceMetadata(object? value) =>
        new(value, (target, _) => ((LevelWidget)target).ApplyAppearance());

    public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
        nameof(Theme), typeof(FeedbackTheme), typeof(LevelWidget), AppearanceMetadata(FeedbackTheme.Dark));
    public static readonly DependencyProperty DesignProperty = DependencyProperty.Register(
        nameof(Design), typeof(WidgetDesign), typeof(LevelWidget), AppearanceMetadata(null));
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
        nameof(Layout), typeof(WidgetLayout?), typeof(LevelWidget), AppearanceMetadata(null));
    public static readonly DependencyProperty IsThumbnailProperty = DependencyProperty.Register(
        nameof(IsThumbnail), typeof(bool), typeof(LevelWidget), AppearanceMetadata(false));
    public static readonly DependencyProperty ActionTypeProperty = DependencyProperty.Register(
        nameof(ActionType), typeof(string), typeof(LevelWidget), AppearanceMetadata(DefaultSlideConfiguration.Volume));

    private static readonly DependencyProperty DisplayLevelProperty = DependencyProperty.Register(
        "DisplayLevel", typeof(double), typeof(LevelWidget),
        new PropertyMetadata(64d, (target, args) => ((LevelWidget)target).RenderLevel((double)args.NewValue)));

    private const int TileSegments = 16;
    private readonly ScaleTransform sunScale = new(1, 1, 32, 32);
    private readonly ScaleTransform coreScale = new(1, 1, 32, 32);
    private bool vertical;
    private bool pill;
    private bool compact;
    private const int MeterSegments = 12;
    private Brush fill = Brushes.White;
    private Brush rail = Brushes.Gray;
    private static readonly CubicEase EaseOut = CreateEase();
    private readonly Path[] waves;
    private int percent = 64;
    private int waveCount = -1;
    private DispatcherTimer? previewTimer;
    private int previewFrame;
    private static readonly int[] PreviewLevels = [30, 60, 86, 100, 54, 0];

    public LevelWidget()
    {
        InitializeComponent();
        waves = [WaveOne, WaveTwo, WaveThree];
        for (int i = 0; i < MeterSegments; i++)
        {
            Meter.Children.Add(new Border());
            VerticalMeter.Children.Add(new Border());
        }
        foreach (var layer in waves.Append(MuteMark))
            layer.RenderTransform = new ScaleTransform(1, 1, 32, 32);
        Rays.RenderTransform = sunScale;
        Glow.RenderTransform = Core.RenderTransform = coreScale;
        for (int i = 0; i < TileSegments; i++)
        {
            double gap = i == TileSegments - 1 ? 0 : .85;
            TileDots.Children.Add(new Border { Margin = new Thickness(0, 0, gap, 0) });
            VerticalDots.Children.Add(new Border { Margin = new Thickness(0, 0, 0, gap) });
        }
        MouseEnter += (_, _) =>
        {
            if (!IsThumbnail || !SystemParameters.ClientAreaAnimation)
                return;
            previewTimer ??= CreatePreviewTimer();
            previewFrame = 0;
            previewTimer.Start();
        };
        MouseLeave += (_, _) => { previewTimer?.Stop(); if (IsThumbnail) UpdateLevel(ActionType, 64); };
        Unloaded += (_, _) => previewTimer?.Stop();
        ApplyAppearance();
    }

    private DispatcherTimer CreatePreviewTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(370) };
        timer.Tick += (_, _) => UpdateLevel(ActionType, PreviewLevels[previewFrame++ % PreviewLevels.Length]);
        return timer;
    }

    public FeedbackTheme Theme { get => (FeedbackTheme)GetValue(ThemeProperty); set => SetValue(ThemeProperty, value); }
    public WidgetDesign? Design { get => (WidgetDesign?)GetValue(DesignProperty); set => SetValue(DesignProperty, value); }
    public WidgetLayout? Layout { get => (WidgetLayout?)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }
    public bool IsThumbnail { get => (bool)GetValue(IsThumbnailProperty); set => SetValue(IsThumbnailProperty, value); }
    public string ActionType { get => (string)GetValue(ActionTypeProperty); set => SetValue(ActionTypeProperty, value); }
    private WidgetLayout EffectiveLayout => Layout ?? Design?.Layout ?? WidgetDesign.LegacyLayout(Theme);

    public static Size DefaultSize(WidgetLayout layout) => layout switch
    {
        WidgetLayout.Tile => new Size(148, 148),
        WidgetLayout.Capsule => new Size(236, 60),
        WidgetLayout.Ribbon => new Size(286, 56),
        WidgetLayout.Dial => new Size(180, 78),
        WidgetLayout.Halo => new Size(152, 98),
        WidgetLayout.Pocket => new Size(132, 236),
        WidgetLayout.Glass => new Size(245, 92),
        WidgetLayout.Brick => new Size(192, 98),
        WidgetLayout.Frost => new Size(272, 64),
        WidgetLayout.Twin => new Size(210, 108),
        _ => new Size(264, 78)
    };

    public static Size Footprint(Size size, bool rotated) =>
        rotated ? new Size(size.Height, size.Width) : size;

    public void UpdateLevel(string actionType, int value)
    {
        bool sameAction = ActionType == actionType;
        if (!sameAction)
            ActionType = actionType;
        value = Math.Clamp(value, 0, 100);
        if (sameAction && percent == value)
            return;
        double previous = (double)GetValue(DisplayLevelProperty);
        percent = value;
        bool animate = sameAction && IsVisible && SystemParameters.ClientAreaAnimation;
        int duration = IsThumbnail ? 310 : actionType == DefaultSlideConfiguration.Brightness ? 65 : 125;
        if (animate)
            BeginAnimation(DisplayLevelProperty, Motion(previous, value, duration));
        SetValue(DisplayLevelProperty, (double)value);
        if (!animate)
            BeginAnimation(DisplayLevelProperty, null);
        UpdateReadout(animate);
    }

    public void SetCompact(bool compact)
    {
        this.compact = compact;
        Card.Padding = pill ? new Thickness(0) : compact ? new Thickness(10, 4, 10, 4) : new Thickness(14, 10, 14, 10);
        IconTile.Width = IconTile.Height = compact ? 25 : 32;
        InlineHost.Width = InlineHost.Height = compact ? 20 : 24;
    }

    internal static (string Start, string End, string Edge, string Text, string Rail, string Tile, string Accent, bool Light)
        PaletteColors(WidgetPalette palette, bool brightness)
    {
        bool light = palette == WidgetPalette.Porcelain || (palette == WidgetPalette.System && WindowsUsesLightMode());
        return palette switch
        {
            WidgetPalette.Aurora => ("#F2302156", "#F327395D", "#BAA98CEE", "#FCF6FF", "#695484", "#5B437E", "#BC9AFF", light),
            WidgetPalette.Lagoon => ("#F2244248", "#F219303C", "#9E66BCBE", "#F1FFFD", "#476A72", "#335D65", "#83E7D7", light),
            WidgetPalette.Ember => ("#F2522B3A", "#F23A2639", "#A7D18A82", "#FFF4F2", "#6C4955", "#774555", "#FFC19A", light),
            WidgetPalette.Rose => ("#DF51293F", "#EE36223D", "#D38B9F", "#FFF2F7", "#795166", "#68364B", "#F5ABC7", light),
            WidgetPalette.Jade => ("#E72E5040", "#EE1D3934", "#77BB91", "#F1FFF7", "#527663", "#3D674E", "#8FF0B3", light),
            WidgetPalette.Amber => ("#E7543C23", "#EE332B24", "#B7864D", "#FFF7E6", "#806648", "#684B30", "#FFCE79", light),
            WidgetPalette.Glacier => ("#DB304668", "#ED253147", "#87B3DC", "#F2FAFF", "#547094", "#345475", "#A3D4FF", light),
            WidgetPalette.Graphite => ("#F1333640", "#F1202229", "#777D8E", "#F5F7FD", "#575B68", "#3E4250", "#BFC8DA", light),
            WidgetPalette.Lilac => ("#E8513B68", "#EE302640", "#B28ACD", "#FCF2FF", "#79618B", "#603D78", "#E1B7FF", light),
            _ when light => ("#FAFFFFFF", "#F4E9ECF6", "#FFD6D9DF", "#202331", "#FFDDE2E9",
                brightness ? "#FAE9D2" : "#DCEBFE", brightness ? "#904A0D" : "#1758AA", light),
            _ => ("#F42B2639", "#F420202E", "#90776B90", "#F5F2FC", "#50475E",
                brightness ? "#594631" : "#364560", brightness ? "#FFD18B" : "#A5C9FF", light)
        };
    }

    private void ApplyAppearance()
    {
        var layout = EffectiveLayout;
        pill = layout is WidgetLayout.Pocket or WidgetLayout.Capsule;
        // Gallery items have an explicit layout. Tray previews use the saved orientation.
        bool rotated = !(IsThumbnail && Layout.HasValue) && Design?.Rotated == true;
        vertical = layout == WidgetLayout.Pocket ? !rotated : rotated;
        bool dial = layout is WidgetLayout.Dial or WidgetLayout.Halo;
        bool segments = layout is WidgetLayout.Meter or WidgetLayout.Brick or WidgetLayout.Twin;
        if (IsThumbnail)
        {
            var size = Footprint(DefaultSize(layout), rotated);
            Width = size.Width;
            Height = size.Height;
        }

        var palette = Design?.Palette ?? WidgetDesign.LegacyPalette(Theme);
        bool brightness = ActionType == DefaultSlideConfiguration.Brightness;
        var colors = PaletteColors(palette, brightness);
        var accentColor = WidgetDesign.IsAccent(Design?.Accent) ? Design!.Accent! : colors.Accent;
        var accent = BrushFrom(accentColor);
        fill = palette == WidgetPalette.Aurora && Design?.Accent is null ? Gradient(accentColor, "#73E4E4") : accent;
        rail = BrushFrom(colors.Rail);
        Surface.Background = Gradient(colors.Start, colors.End);
        if (layout == WidgetLayout.Brick)
            Surface.Background = BrickSurface(Surface.Background, accent, vertical);
        Surface.Background.Opacity = layout is WidgetLayout.Glass or WidgetLayout.Frost ? .72 : 1;
        Card.BorderBrush = BrushFrom(colors.Edge);
        Card.BorderThickness = new Thickness(layout == WidgetLayout.Halo ? 2 : 1);
        Card.CornerRadius = new CornerRadius(layout switch { WidgetLayout.Brick => 16, WidgetLayout.Capsule or WidgetLayout.Ribbon or WidgetLayout.Pocket or WidgetLayout.Frost => 28, WidgetLayout.Glass => 22, _ => 13 });
        IconTile.CornerRadius = new CornerRadius(layout == WidgetLayout.Capsule ? 16 : 7);
        IconTile.Background = BrushFrom(colors.Tile);
        SetCompact(compact);
        Pill.Visibility = pill ? Visibility.Visible : Visibility.Collapsed;
        Liquid.Background = fill;
        PillHost.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        PillHost.VerticalAlignment = vertical ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        PillHost.Margin = vertical ? new Thickness(0, 0, 0, 15) : new Thickness(13, 0, 0, 0);
        PillHost.Width = PillHost.Height = layout == WidgetLayout.Pocket ? 35 : 26;
        if (pill)
            Card.CornerRadius = new CornerRadius(36);
        ApplyFinish(accent);
        var host = pill ? PillHost : dial ? DialHost : layout == WidgetLayout.Tile ? TileHost :
            vertical ? VerticalHost : InlineHost;
        if (Glyph.Parent != host)
        {
            ((Grid)Glyph.Parent).Children.Remove(Glyph);
            host.Children.Add(Glyph);
        }
        Speaker.Visibility = brightness ? Visibility.Collapsed : Visibility.Visible;
        Sun.Visibility = brightness ? Visibility.Visible : Visibility.Collapsed;
        SetInk(accent);
        TileTrack.Background = VerticalTrack.Background = BrushFrom(colors.Light ? "#BAAEB6C4" : "#A0000000");
        foreach (Border cell in TileDots.Children)
            cell.Background = fill;
        foreach (Border cell in VerticalDots.Children)
            cell.Background = fill;
        Label.Text = DialLabel.Text = brightness ? "Brightness" : "Volume";
        var text = BrushFrom(colors.Text);
        VerticalPercent.Foreground = Label.Foreground = Percent.Foreground = DialLabel.Foreground = DialPercent.Foreground = text;

        HorizontalWidget.Visibility = pill || vertical || layout == WidgetLayout.Tile || dial ? Visibility.Collapsed : Visibility.Visible;
        VerticalTrack.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        TileTrack.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        TileHost.Margin = vertical ? new Thickness(0, 4, 14, 4) : new Thickness(4, 3, 4, 6);
        VerticalLevel.Visibility = segments ? Visibility.Collapsed : Visibility.Visible;
        VerticalMeter.Visibility = segments ? Visibility.Visible : Visibility.Collapsed;
        VerticalWidget.Visibility = !pill && vertical && !dial && layout != WidgetLayout.Tile ? Visibility.Visible : Visibility.Collapsed;
        SquareWidget.Visibility = layout == WidgetLayout.Tile ? Visibility.Visible : Visibility.Collapsed;
        DialWidget.Visibility = dial ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(Ring, vertical ? 2 : 1);
        Grid.SetColumn(DialReading, vertical ? 0 : 1);
        Grid.SetColumnSpan(DialReading, vertical ? 2 : 1);
        Grid.SetRow(DialReading, vertical ? 1 : 0);
        Ring.Margin = vertical ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        DialReading.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        DialLabel.Visibility = vertical || layout == WidgetLayout.Halo ? Visibility.Collapsed : Visibility.Visible;
        DialPercent.FontSize = vertical ? 17 : 21;
        Label.Visibility = layout == WidgetLayout.Ribbon ? Visibility.Collapsed : Visibility.Visible;
        Percent.Margin = new Thickness(0, 0, 0, 5);
        Level.Visibility = segments ? Visibility.Collapsed : Visibility.Visible;
        Meter.Visibility = segments ? Visibility.Visible : Visibility.Collapsed;
        VerticalMeter.Rows = Meter.Rows = layout == WidgetLayout.Twin ? 2 : 1;
        VerticalMeter.Height = Meter.Height = layout == WidgetLayout.Twin ? 19 : layout == WidgetLayout.Brick ? 14 : 9;
        foreach (Border segment in Meter.Children.Cast<Border>().Concat(VerticalMeter.Children.Cast<Border>()))
        {
            segment.CornerRadius = new CornerRadius(layout == WidgetLayout.Brick ? 0 : 3);
            segment.Margin = layout == WidgetLayout.Twin ? new Thickness(0, 0, 2, 2) : new Thickness(0, 0, 2, 0);
        }
        VerticalLevel.Background = Level.Background = DialRail.Stroke = rail;
        VerticalLevel.Foreground = Level.Foreground = DialArc.Stroke = fill;
        PillPercent.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        PillPercent.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        PillPercent.Margin = vertical ? new Thickness(0, 15, 0, 0) : new Thickness(0, 0, 15, 0);
        var color = accent.Color;
        contrast = color.R * .299 + color.G * .587 + color.B * .114 > 145 ? Brushes.Black : Brushes.White;
        UpdateReadout(false);
        RenderLevel((double)GetValue(DisplayLevelProperty));
    }

    private void ApplyFinish(SolidColorBrush accent)
    {
        var effect = Design?.Effect ?? WidgetEffect.None;
        double strength = Math.Clamp(Design?.EffectStrength ?? 60, 0, 100) / 100d;
        Finish.Background = null;
        Finish.BorderBrush = null;
        Finish.Opacity = strength;
        Glyph.Effect = null;
        Liquid.Opacity = 1;
        if (strength == 0 || effect == WidgetEffect.None)
            return;

        switch (effect)
        {
            case WidgetEffect.Glass:
                Surface.Background.Opacity *= 1 - .38 * strength;
                Liquid.Opacity = 1 - .22 * strength;
                Finish.Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new(Colors.White with { A = 100 }, 0),
                    new(Colors.White with { A = 18 }, .45),
                    new(Colors.Transparent, .46),
                    new(accent.Color with { A = 52 }, 1)
                }, new Point(.2, 0), new Point(.8, 1));
                Finish.BorderThickness = new Thickness(1, 2, 1, 0);
                Finish.BorderBrush = Gradient("#E6FFFFFF", "#00FFFFFF");
                break;
            case WidgetEffect.Translucent:
                Surface.Background.Opacity *= 1 - .68 * strength;
                Liquid.Opacity = 1 - .42 * strength;
                break;
            case WidgetEffect.Radium:
                Finish.BorderThickness = new Thickness(2);
                Finish.BorderBrush = accent;
                Finish.Background = new RadialGradientBrush(Colors.Transparent, accent.Color with { A = 105 })
                    { RadiusX = .65, RadiusY = .65 };
                break;
            case WidgetEffect.Glow:
                Finish.Background = new RadialGradientBrush(accent.Color with { A = 155 }, accent.Color with { A = 0 })
                    { Center = new Point(.18, .5), GradientOrigin = new Point(.18, .5), RadiusX = .78, RadiusY = .85 };
                Glyph.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = accent.Color, ShadowDepth = 0, BlurRadius = 16, Opacity = strength
                };
                break;
        }
    }

    private Brush contrast = Brushes.Black;

    private void PillSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var size = args.NewSize;
        double radius = Math.Min(35, Math.Min(size.Width, size.Height) / 2);
        Pill.Clip = new RectangleGeometry(new Rect(size), radius, radius);
        if (pill) RenderLevel((double)GetValue(DisplayLevelProperty));
    }

    private void SetInk(Brush brush)
    {
        Body.Fill = Glow.Fill = Core.Stroke = Rays.Stroke = MuteMark.Stroke = brush;
        foreach (var wave in waves)
            wave.Stroke = brush;
    }

    private void UpdateReadout(bool animate)
    {
        VerticalPercent.Text = Percent.Text = PillPercent.Text = DialPercent.Text = $"{percent}%";
        if (ActionType == DefaultSlideConfiguration.Brightness)
            return;

        int count = percent switch { 0 => 0, <= 33 => 1, <= 66 => 2, _ => 3 };
        if (count == waveCount && animate)
            return;
        for (int i = 0; i < waves.Length; i++)
            SetIconLayer(waves[i], i < count, animate);
        SetIconLayer(MuteMark, count == 0, animate);
        waveCount = count;
    }

    private void RenderLevel(double value)
    {
        double fraction = value / 100;
        if (ActionType == DefaultSlideConfiguration.Brightness)
        {
            sunScale.ScaleX = sunScale.ScaleY = .63 + .37 * fraction;
            coreScale.ScaleX = coreScale.ScaleY = .68 + .32 * fraction;
            Rays.Opacity = .35 + .65 * fraction;
            Glow.Opacity = fraction * fraction;
        }
        if (pill)
        {
            LiquidScale.ScaleX = vertical ? 1 : fraction;
            LiquidScale.ScaleY = vertical ? fraction : 1;
            double length = vertical ? Pill.ActualHeight : Pill.ActualWidth;
            SetInk(length * fraction > 14 + PillHost.Width / 2 ? contrast : Percent.Foreground);
            PillPercent.Foreground = length * (1 - fraction) < 30 ? contrast : Percent.Foreground;
        }
        else if (EffectiveLayout == WidgetLayout.Tile)
        {
            var cells = vertical ? VerticalDots : TileDots;
            for (int i = 0; i < TileSegments; i++)
                cells.Children[vertical ? TileSegments - 1 - i : i].Opacity = Math.Clamp(fraction * TileSegments - i, 0, 1);
        }
        else if (EffectiveLayout is WidgetLayout.Dial or WidgetLayout.Halo)
        {
            DialArc.Visibility = value > 0 ? Visibility.Visible : Visibility.Hidden;
            DialArc.StrokeDashArray = value >= 100 ? null : new DoubleCollection { value * .33, 34 };
        }
        else if (EffectiveLayout is WidgetLayout.Meter or WidgetLayout.Brick or WidgetLayout.Twin)
        {
            int columns = MeterSegments / Meter.Rows;
            for (int i = 0; i < MeterSegments; i++)
            {
                double progress = fraction * columns - i % columns;
                var cell = (Border)(vertical ? VerticalMeter : Meter).Children[i];
                cell.Background = progress > 0 ? fill : rail;
                cell.Opacity = progress > 0 ? .4 + .6 * Math.Min(1, progress) : 1;
            }
        }
        else if (vertical)
            VerticalLevel.Value = value;
        else
            Level.Value = value;
    }

    private static void SetIconLayer(Path path, bool visible, bool animate)
    {
        double targetOpacity = visible ? 1 : 0;
        double targetScale = visible ? 1 : .72;
        var scale = (ScaleTransform)path.RenderTransform;
        if (scale.IsFrozen)
        {
            scale = scale.Clone();
            path.RenderTransform = scale;
        }
        double fromOpacity = path.Opacity;
        double fromScale = scale.ScaleY;
        path.Opacity = targetOpacity;
        scale.ScaleY = targetScale;
        path.BeginAnimation(OpacityProperty, animate ? Motion(fromOpacity, targetOpacity, 145) : null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animate ? Motion(fromScale, targetScale, 165) : null);
    }

    private static CubicEase CreateEase()
    {
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        easing.Freeze();
        return easing;
    }

    private static DoubleAnimation Motion(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };

    private static bool WindowsUsesLightMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    private static DrawingBrush BrickSurface(Brush background, SolidColorBrush accent, bool vertical)
    {
        // Two staggered courses with recessed joints and a thin lit upper edge.
        var tile = new Rect(0, 0, 72, 32);
        var masonry = new DrawingGroup();
        using (var dc = masonry.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, tile);
            dc.PushClip(new RectangleGeometry(tile));
            var bevel = new Pen(BrushFrom("#38FFFFFF"), .8);
            var shade = new Pen(BrushFrom("#60000000"), 1);
            for (int row = 0; row < 2; row++)
            for (int column = 0; column <= 2; column++)
            {
                double x = column * 36 - row * 18 + 1;
                double y = row * 16 + 1;
                var tint = new SolidColorBrush(accent.Color) { Opacity = .09 + .045 * ((column + row) % 2) };
                dc.DrawRoundedRectangle(tint, shade, new Rect(x, y, 34, 14), 2, 2);
                dc.DrawLine(bevel, new Point(x + 2, y + .5), new Point(x + 32, y + .5));
            }
            dc.Pop();
        }
        var pattern = new DrawingBrush(masonry)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = tile,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = tile
        };
        var surface = new DrawingGroup();
        using (var dc = surface.Open())
        {
            var bounds = vertical ? new Rect(0, 0, 98, 192) : new Rect(0, 0, 192, 98);
            dc.DrawRectangle(background, null, bounds);
            dc.DrawRectangle(pattern, null, bounds);
        }
        surface.Freeze();
        return new DrawingBrush(surface);
    }

    private static SolidColorBrush BrushFrom(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

    private static Brush Gradient(string start, string end) =>
        new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start),
            (Color)ColorConverter.ConvertFromString(end), new Point(0, 0), new Point(1, 1));
}

public static class WidgetPlacement
{
    public static Point Resolve(Rect area, Size size, FeedbackPosition legacyPosition, WidgetDesign? design)
    {
        double dx = Math.Max(0, area.Width - size.Width);
        double dy = Math.Max(0, area.Height - size.Height);
        if (design?.ByTaskbar == true)
        {
            const double gap = 6;
            var left = area.Left > gap;
            var right = SystemParameters.PrimaryScreenWidth - area.Right > gap;
            var top = area.Top > gap;
            if (left || right)
                return new Point(area.Left + (left ? Math.Min(gap, dx) : Math.Max(0, dx - gap)), area.Top + dy / 2);
            return new Point(area.Left + dx / 2, area.Top + (top ? Math.Min(gap, dy) : Math.Max(0, dy - gap)));
        }

        if (design?.Anchor is { } anchor)
            return new Point(area.Left + dx * anchor.X, area.Top + dy * anchor.Y);

        const double margin = 24;
        double x = legacyPosition switch
        {
            FeedbackPosition.BottomLeft => Math.Min(margin, dx),
            FeedbackPosition.BottomRight => Math.Max(0, dx - margin),
            _ => dx / 2
        };
        return new Point(area.Left + x, area.Top + (legacyPosition == FeedbackPosition.TopCenter
            ? Math.Min(margin, dy) : Math.Max(0, dy - margin)));
    }
}
#endif
