using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using PadX.App.ViewModels;
using PadX.App.Services;

namespace PadX.App.Views;

public partial class MainWindow : Window
{
    public static string AppVersion => typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    private readonly SetupState tour = new(DesktopServices.LocalPreference("welcome-tour-seen"),
        Path.Combine(AppContext.BaseDirectory, ".padx-release"));
    internal bool TourPending => Tour.Visibility == Visibility.Visible;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += DesktopCaption.UseDarkCaption;
        if (!tour.Completed)
        {
            Tour.Visibility = Visibility.Visible;
            NavigationList.IsEnabled = PageScroll.IsEnabled = false;
            ContentRendered += StartWelcome;
            StateChanged += StartWelcome;
            PreviewKeyDown += DismissWelcome;
        }
        else
            Welcome.Visibility = Visibility.Collapsed;
    }

    private void StartWelcome(object? sender, EventArgs args)
    {
        if (!IsLoaded || WindowState == WindowState.Minimized || Welcome.ActualWidth == 0)
            return;

        ContentRendered -= StartWelcome;
        StateChanged -= StartWelcome;
        if (!SystemParameters.ClientAreaAnimation)
        {
            DismissWelcome(null, EventArgs.Empty);
            return;
        }
        var rise = new TranslateTransform();
        WelcomeTitle.RenderTransform = rise;
        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, duration)
        {
            EasingFunction = ease
        });
        WelcomeTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = ease
        });

        var zoom = new ScaleTransform();
        WelcomeMark.RenderTransform = zoom;
        var endScale = Math.Max(Welcome.ActualWidth, Welcome.ActualHeight) / WelcomeMark.Width * .85;
        var expand = new DoubleAnimation(1, endScale, TimeSpan.FromMilliseconds(780))
        {
            BeginTime = TimeSpan.FromMilliseconds(570),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, expand);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, expand);

        WelcomeLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(210))
        {
            BeginTime = TimeSpan.FromMilliseconds(500),
            EasingFunction = ease
        });
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(455))
        {
            BeginTime = TimeSpan.FromMilliseconds(895),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        fade.Completed += DismissWelcome;
        Welcome.BeginAnimation(OpacityProperty, fade);
    }

    private void DismissWelcome(object? sender, EventArgs args)
    {
        if (args is InputEventArgs input)
            input.Handled = true;
        ContentRendered -= StartWelcome;
        StateChanged -= StartWelcome;
        PreviewKeyDown -= DismissWelcome;
        Welcome.Visibility = Visibility.Collapsed;
        Welcome.BeginAnimation(OpacityProperty, null);
        Tour.Start();
        Tour.ContinueButton.Focus();
    }

    private void FinishTour(object sender, RoutedEventArgs args)
    {
        Tour.Visibility = Visibility.Collapsed;
        NavigationList.IsEnabled = PageScroll.IsEnabled = true;
        NavigationList.Focus();
        try { tour.Complete(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not save the welcome tour preference.");
        }
    }

    internal void SetTouchpadTestActive(bool active)
    {
        TouchpadTestHint.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        NavigationList.IsEnabled = !active;
    }

    internal void SetTestCursorHidden(bool hidden)
    {
        PointerLight.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ForceCursor = hidden;
        Cursor = hidden ? Cursors.None : null;
        Mouse.UpdateCursor();
    }

    private void OnPageChanged(object sender, DataTransferEventArgs e)
    {
        if (!ReferenceEquals(sender, e.TargetObject) || sender is not ContentControl page)
            return;

        PageScroll.VerticalScrollBarVisibility = page.Content is TestTouchpadViewModel
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        PageScroll.ScrollToTop();

        if (IsLoaded && SystemParameters.ClientAreaAnimation)
        {
            // Only the reveal is staggered. Navigation and focus are already active.
            var reveal = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            reveal.KeyFrames.Add(new DiscreteDoubleKeyFrame(.48, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            reveal.KeyFrames.Add(new DiscreteDoubleKeyFrame(.48, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(45))));
            reveal.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(290)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            page.BeginAnimation(OpacityProperty, reveal);
            page.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(285))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }
    }

    private void OnPageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PageScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
        {
            e.Handled = true;
            return;
        }

        ScrollViewer? destination = null;
        for (var node = e.OriginalSource as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (destination is null && node is ScrollViewer scroller && CanScroll(scroller, e.Delta))
                destination = scroller;

            if (!ReferenceEquals(node, PageScroll))
                continue;

            // Nested controls can consume wheel input even when their own content cannot scroll.
            e.Handled = true;
            destination?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = Mouse.MouseWheelEvent
            });
            return;
        }
    }

    private static bool CanScroll(ScrollViewer viewer, int delta) =>
        viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
        (delta > 0 ? viewer.VerticalOffset > 0 : delta < 0 && viewer.VerticalOffset < viewer.ScrollableHeight);

    private static DependencyObject? ParentOf(DependencyObject node) => node switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(node),
        ContentElement content => ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent,
        _ => LogicalTreeHelper.GetParent(node)
    };
}
