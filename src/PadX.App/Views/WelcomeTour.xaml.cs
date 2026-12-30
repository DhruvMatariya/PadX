using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PadX.App.Views;

public partial class WelcomeTour : UserControl
{
    private static readonly (string Heading, string Description)[] Steps =
    [
        ("Start the gesture reader", "On Dashboard, select Start Reader. If the status already says Running, you’re ready to try your first swipe."),
        ("Swipe along the edges", "By default, the left edge controls brightness and the right controls volume. Slide one finger up to increase or down to decrease."),
        ("Shape your own zone", "In Zone Editor, choose a profile and select + Add zone. Drag the zone into place, resize it with the handles, then select Apply and save."),
        ("Give your swipe an action", "In Gestures & Actions, select the same profile and zone. Choose a swipe, pick an action, then select Apply and save.")
    ];

    private readonly List<Action> stopAnimations = [];
    private int step;
    public event RoutedEventHandler? Completed;

    public WelcomeTour() => InitializeComponent();

    internal void Start() => ShowStep(0);

    private void ShowStep(int next)
    {
        var direction = next < step ? -1 : 1;
        StopMotion();
        step = next;
        Heading.Text = Steps[step].Heading;
        Description.Text = Steps[step].Description;
        Counter.Text = $"STEP  {step + 1:00}   /   {Steps.Length:00}";
        ContinueButton.Content = step == Steps.Length - 1 ? "Get started" : "Next   →";
        Back.Visibility = step > 0 ? Visibility.Visible : Visibility.Hidden;
        if (step == 0 && IsKeyboardFocusWithin) ContinueButton.Focus();
        ReaderCard.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Pad.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;
        EdgeDemo.Visibility = EdgeLabels.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Zone.Visibility = step >= 2 ? Visibility.Visible : Visibility.Collapsed;
        Pointer.Visibility = step is 0 or 2 ? Visibility.Visible : Visibility.Collapsed;
        Assignment.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        CursorMove.X = step == 0 ? 548 : 486;
        CursorMove.Y = step == 0 ? 201 : 108;

        bool motion = SystemParameters.ClientAreaAnimation;
        for (int i = 0; i < Indicators.Children.Count; i++)
        {
            var dot = (Border)Indicators.Children[i];
            var width = dot.ActualWidth;
            double targetWidth = i == step ? 27 : 7;
            dot.Width = targetWidth;
            dot.Background = i == step ? Brushes.White : (Brush)FindResource("BorderBrush");
            if (motion && width > 0) Enter(dot, WidthProperty, width, targetWidth);
        }
        if (!motion) return;

        Enter(SceneShift, TranslateTransform.XProperty, direction * 44, 0);
        Enter(Scene, OpacityProperty, 0, 1);
        Enter(CopyShift, TranslateTransform.YProperty, 12, 0);
        Enter(Copy, OpacityProperty, 0, 1);
        Enter(Sky, TranslateTransform.XProperty, Sky.X, -step * 9, 720);
        Enter(Hills, TranslateTransform.XProperty, Hills.X, -step * 24, 660);

        switch (step)
        {
            case 0:
                Loop(CursorMove, TranslateTransform.XProperty, (0, 663), (.25, 546), (.5, 546), (.72, 630));
                Loop(CursorMove, TranslateTransform.YProperty, (0, 262), (.25, 198), (.5, 198), (.72, 241));
                Loop(Press, ScaleTransform.ScaleXProperty, (0, 1), (.25, 1), (.29, .94), (.34, 1));
                Loop(Press, ScaleTransform.ScaleYProperty, (0, 1), (.25, 1), (.29, .94), (.34, 1));
                foreach (var item in new UIElement[] { StopFace, Running, ActiveDot })
                    Loop(item, OpacityProperty, (0, 0), (.29, 0), (.35, 1), (.86, 1), (.96, 0));
                foreach (var item in new UIElement[] { Stopped, StartFace })
                    Loop(item, OpacityProperty, (0, 1), (.29, 1), (.35, 0), (.86, 0), (.96, 1));
                Loop(Pointer, OpacityProperty, (0, 0), (.09, 1), (.54, 1), (.7, 0));
                break;
            case 1:
                Loop(Swipe, TranslateTransform.XProperty, (0, 0), (.46, 0), (.5, 308), (.96, 308), (1, 0));
                Loop(Finger, OpacityProperty, (0, 0), (.06, 1), (.4, 1), (.46, 0), (.5, 0), (.56, 1), (.9, 1), (.96, 0));
                Loop(Swipe, TranslateTransform.YProperty, (0, 65), (.06, 65), (.24, -65), (.43, 65), (.56, 65), (.74, -65), (.93, 65));
                Loop(Fill, WidthProperty, (0, 30), (.06, 30), (.24, 115), (.43, 30), (.56, 30), (.74, 115), (.93, 30));
                Loop(Sun, OpacityProperty, (0, 1), (.45, 1), (.5, 0), (.95, 0), (1, 1));
                Loop(Speaker, OpacityProperty, (0, 0), (.45, 0), (.5, 1), (.95, 1), (1, 0));
                break;
            case 2:
                Loop(Zone, WidthProperty, (0, 105), (.2, 105), (.56, 227), (.78, 227), (1, 105));
                Loop(Zone, HeightProperty, (0, 48), (.2, 48), (.56, 94), (.78, 94), (1, 48));
                Loop(CursorMove, TranslateTransform.XProperty, (0, 421), (.2, 421), (.56, 543), (.78, 543), (1, 421));
                Loop(CursorMove, TranslateTransform.YProperty, (0, 101), (.2, 101), (.56, 147), (.78, 147), (1, 101));
                break;
            case 3:
                Loop(Assignment, OpacityProperty, (0, 0), (.18, 0), (.3, 1), (.9, 1), (1, 0));
                Loop(ActionSlide, TranslateTransform.YProperty, (0, 15), (.18, 15), (.32, 0), (.9, 0), (1, 15));
                Loop(ZoneStroke, WidthProperty, (0, 0), (.08, 0), (.26, 118), (.88, 118), (1, 0));
                break;
        }
    }

    private static void Enter(IAnimatable target, DependencyProperty property, double from, double to, int ms = 350)
    {
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void Loop(IAnimatable target, DependencyProperty property, params (double Time, double Value)[] frames)
    {
        var duration = TimeSpan.FromSeconds(step == 1 ? 5.2 : 3.6);
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration, RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (time, value) in frames)
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromTimeSpan(duration * time),
                new KeySpline(.42, 0, .25, 1)));
        target.BeginAnimation(property, animation);
        stopAnimations.Add(() => target.BeginAnimation(property, null));
    }

    private void StopMotion()
    {
        foreach (var stop in stopAnimations) stop();
        stopAnimations.Clear();
    }

    private void Previous(object sender, RoutedEventArgs e)
    {
        if (step > 0) ShowStep(step - 1);
    }

    private void Advance(object sender, RoutedEventArgs e)
    {
        if (step < Steps.Length - 1) ShowStep(step + 1);
        else Finish(sender, e);
    }

    private void OnTourKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Finish(sender, e); break;
            case Key.Left: Previous(sender, e); break;
            case Key.Right: Advance(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Finish(object sender, RoutedEventArgs e)
    {
        StopMotion();
        Completed?.Invoke(this, e);
    }
}
