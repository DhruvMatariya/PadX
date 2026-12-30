#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PadX.Core;
using PadX.Core.Configuration;
using PadX.Presentation;

namespace PadX.Reader.Overlay;

internal partial class LevelOverlayWindow : Window
{
    private const int ExtendedStyle = -20;
    private const int PassThrough = 0x00000020;
    private const int ToolWindow = 0x00000080;
    private const int NoActivate = 0x08000000;
    private FeedbackConfiguration settings = new();
    private WidgetDesign? design;
    private string? actionType;
    private bool observingDisplay;

    private readonly ScaleTransform scale = new();

    public LevelOverlayWindow()
    {
        InitializeComponent();
        Widget.RenderTransformOrigin = new Point(.5, .5);
        Widget.RenderTransform = scale;
    }

    internal void ShowLevel(LevelFeedback feedback, TimeSpan remaining)
    {
        var appearanceChanged = actionType != feedback.ActionType || settings != feedback.Settings;
        if (appearanceChanged)
        {
            actionType = feedback.ActionType;
            settings = feedback.Settings;
            design = settings.DesignFor(feedback.ActionType);
            Widget.Theme = settings.Theme;
            Widget.Design = design;
            var size = LevelWidget.DefaultSize(design?.Layout ?? WidgetDesign.LegacyLayout(settings.Theme));
            var contentSize = new Size(design?.Width ?? settings.Width ?? size.Width, design?.Height ?? settings.Height ?? size.Height);
            var footprint = LevelWidget.Footprint(contentSize, design?.Rotated == true);
            Width = footprint.Width;
            Height = footprint.Height;
            Widget.SetCompact(contentSize.Height < 64 || contentSize.Width < 160);
        }
        Widget.UpdateLevel(feedback.ActionType, feedback.Percent);
        if (appearanceChanged || !IsVisible)
            Position();
        AnimateVisibility(remaining);
        if (!IsVisible)
            Show();
    }

    private void AnimateVisibility(TimeSpan remaining)
    {
        if (!SystemParameters.ClientAreaAnimation || remaining.TotalMilliseconds < 80)
        {
            Widget.BeginAnimation(OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            return;
        }

        // Retarget the fade on fresh input without replaying the entrance.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        bool brightness = actionType == DefaultSlideConfiguration.Brightness;
        if (!IsVisible)
        {
            var pop = new DoubleAnimation(brightness ? .98 : .92, 1,
                TimeSpan.FromMilliseconds(Math.Min(brightness ? 90 : 190, remaining.TotalMilliseconds * .4)))
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        var fade = new DoubleAnimationUsingKeyFrames();
        var rise = TimeSpan.FromMilliseconds(Math.Min(brightness ? 45 : IsVisible ? 65 : 120, remaining.TotalMilliseconds * .25));
        var fall = TimeSpan.FromMilliseconds(Math.Min(155, remaining.TotalMilliseconds * .3));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(IsVisible ? Widget.Opacity : brightness ? .90 : .15,
            KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(rise), ease));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(remaining - fall)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(remaining),
            new CubicEase { EasingMode = EasingMode.EaseInOut }));
        Widget.BeginAnimation(OpacityProperty, fade);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var required = PassThrough | ToolWindow | NoActivate;
        var style = GetWindowLongW(hwnd, ExtendedStyle);
        SetWindowLongW(hwnd, ExtendedStyle, style | required);
        if ((GetWindowLongW(hwnd, ExtendedStyle) & required) != required)
            throw new InvalidOperationException("Windows could not make the level overlay click-through and non-activating.");

        SystemParameters.StaticPropertyChanged += DisplayChanged;
        observingDisplay = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (observingDisplay)
            SystemParameters.StaticPropertyChanged -= DisplayChanged;
        base.OnClosed(e);
    }

    private void DisplayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.WorkArea) &&
            e.PropertyName != nameof(SystemParameters.PrimaryScreenWidth) &&
            e.PropertyName != nameof(SystemParameters.PrimaryScreenHeight))
            return;
        if (Dispatcher.CheckAccess())
            Position();
        else
            Dispatcher.BeginInvoke(Position);
    }

    private void Position()
    {
        var point = WidgetPlacement.Resolve(SystemParameters.WorkArea, new Size(Width, Height), settings.Position, design);
        Left = point.X;
        Top = point.Y;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint window, int index, int value);

}
#endif
