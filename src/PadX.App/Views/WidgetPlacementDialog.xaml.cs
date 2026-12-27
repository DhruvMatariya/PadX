using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PadX.App.ViewModels;
using PadX.Core.Configuration;
using PadX.Presentation;

namespace PadX.App.Views;

internal partial class WidgetPlacementDialog : Window
{
    private readonly Rect area;
    private Size widgetSize;
    private bool resized;
    private WidgetDesign design;

    public WidgetPlacementDialog(SettingsViewModel settings)
    {
        InitializeComponent();
        DataContext = settings;
        design = settings.ActiveWidget ?? new WidgetDesign();
        area = SystemParameters.WorkArea;
        Left = area.Left;
        Top = area.Top;
        Width = area.Width;
        Height = area.Height;

        var defaultSize = LevelWidget.DefaultSize(settings.ActiveWidgetLayout);
        widgetSize = new Size(
            design.Width ?? (int.TryParse(settings.FeedbackWidth, out int w) && w is >= 120 and <= 1024 ? w : defaultSize.Width),
            design.Height ?? (int.TryParse(settings.FeedbackHeight, out int h) && h is >= 48 and <= 512 ? h : defaultSize.Height));
        Widget.SetCompact(widgetSize.Height < 64 || widgetSize.Width < 160);
        UpdateFootprint();
        var startingPoint = WidgetPlacement.Resolve(area, new Size(Preview.Width, Preview.Height), settings.FeedbackPosition, design);
        Loaded += (_, _) =>
        {
            SetPosition(startingPoint.X - area.Left, startingPoint.Y - area.Top);
            Handle.Focus();
        };
    }

    internal WidgetAnchor? Anchor { get; private set; }
    internal int? SavedWidth => resized ? (int)Math.Round(widgetSize.Width) : null;
    internal int? SavedHeight => resized ? (int)Math.Round(widgetSize.Height) : null;
    internal bool Rotated => design.Rotated;

    private double HorizontalTravel => Math.Max(0, area.Width - Preview.Width);
    private double VerticalTravel => Math.Max(0, area.Height - Preview.Height);

    private void UpdateFootprint()
    {
        var footprint = LevelWidget.Footprint(widgetSize, Rotated);
        Preview.Width = Math.Min(footprint.Width, area.Width);
        Preview.Height = Math.Min(footprint.Height, area.Height);
        Widget.Design = design;
    }

    private void SetPosition(double x, double y)
    {
        x = Math.Clamp(x, 0, HorizontalTravel);
        y = Math.Clamp(y, 0, VerticalTravel);
        Canvas.SetLeft(Preview, x);
        Canvas.SetTop(Preview, y);

        const double gap = 9;
        double below = y + Preview.Height + gap;
        double controlsTop = below + Actions.ActualHeight <= area.Height
            ? below : y - gap - Actions.ActualHeight;
        Canvas.SetLeft(Actions, Math.Clamp(x + (Preview.Width - Actions.ActualWidth) / 2,
            0, Math.Max(0, area.Width - Actions.ActualWidth)));
        Canvas.SetTop(Actions, Math.Clamp(controlsTop, 0, Math.Max(0, area.Height - Actions.ActualHeight)));
    }

    private void MoveWithPointer(object sender, DragDeltaEventArgs e) =>
        SetPosition(Canvas.GetLeft(Preview) + e.HorizontalChange, Canvas.GetTop(Preview) + e.VerticalChange);

    private void ResizePreview(object sender, DragDeltaEventArgs e)
    {
        var axis = (sender as Thumb)?.Tag as string;
        double x = axis == "Height" ? 0 : e.HorizontalChange;
        double y = axis == "Width" ? 0 : e.VerticalChange;
        widgetSize = new Size(Math.Clamp(widgetSize.Width + (Rotated ? y : x), 120, 1024),
            Math.Clamp(widgetSize.Height + (Rotated ? x : y), 48, 512));
        resized = true;
        UpdateFootprint();
        Widget.SetCompact(Preview.Height < 64 || Preview.Width < 160);
        SetPosition(Canvas.GetLeft(Preview), Canvas.GetTop(Preview));
    }

    private void RotatePreview(object sender, RoutedEventArgs e)
    {
        double centerX = Canvas.GetLeft(Preview) + Preview.Width / 2;
        double centerY = Canvas.GetTop(Preview) + Preview.Height / 2;
        design = design with { Rotated = !Rotated };
        UpdateFootprint();
        SetPosition(centerX - Preview.Width / 2, centerY - Preview.Height / 2);
    }

    private void MoveWithKeyboard(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                RotatePreview(sender, e);
            e.Handled = true;
            return;
        }

        var move = e.Key switch
        {
            Key.Left => new Vector(-1, 0),
            Key.Right => new Vector(1, 0),
            Key.Up => new Vector(0, -1),
            Key.Down => new Vector(0, 1),
            _ => new Vector()
        };
        if (move.LengthSquared == 0)
            return;

        e.Handled = true;
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 12;
        SetPosition(Canvas.GetLeft(Preview) + move.X * step, Canvas.GetTop(Preview) + move.Y * step);
    }

    private void AcceptPosition(object sender, RoutedEventArgs e)
    {
        Anchor = new WidgetAnchor(
            HorizontalTravel == 0 ? 0 : Canvas.GetLeft(Preview) / HorizontalTravel,
            VerticalTravel == 0 ? 0 : Canvas.GetTop(Preview) / VerticalTravel);
        DialogResult = true;
    }
}
