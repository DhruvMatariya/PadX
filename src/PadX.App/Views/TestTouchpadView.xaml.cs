using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadX.App.ViewModels;

namespace PadX.App.Views;

public partial class TestTouchpadView : UserControl
{
    private MainWindow? testWindow;
    private TestTouchpadViewModel? testModel;
    private CursorBounds? confinedBounds;
    private CursorBounds originalBounds;

    public TestTouchpadView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) EndTest(); };
        Unloaded += (_, _) => EndTest();
    }

    private void StartTest(object sender, RoutedEventArgs e)
    {
        if (testWindow is not null || Window.GetWindow(this) is not MainWindow window ||
            DataContext is not TestTouchpadViewModel model)
            return;

        testWindow = window;
        testModel = model;
        window.PreviewKeyDown += OnTestKeyDown;
        window.Activated += OnTestWindowActivated;
        window.Deactivated += OnTestWindowDeactivated;
        window.LocationChanged += OnTestBoundsChanged;
        TestOutput.LayoutUpdated += OnTestBoundsChanged;
        model.ConfigurationTest = PreviewMode.IsChecked == true;
        TestSetup.Visibility = Visibility.Collapsed;
        TestStatus.Visibility = Visibility.Visible;
        TestOutput.Visibility = Visibility.Visible;
        window.SetTouchpadTestActive(true);
        TestOutput.Focus();
        ConfineTestCursor();

        if (model.Reader.StartCommand.CanExecute(null))
            model.Reader.StartCommand.Execute(null);
    }

    private void OnTestKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        EndTest();
        StartTestButton.Focus();
    }

    private void OnTestWindowActivated(object? sender, EventArgs e) => ConfineTestCursor();

    private void OnTestWindowDeactivated(object? sender, EventArgs e) => ReleaseTestCursor();

    private void OnTestBoundsChanged(object? sender, EventArgs e) => ConfineTestCursor();

    private void ConfineTestCursor()
    {
        if (testWindow is not { IsActive: true } window || !TestOutput.IsVisible ||
            TestOutput.ActualWidth < 4 || TestOutput.ActualHeight < 4)
            return;

        var topLeft = TestOutput.PointToScreen(new Point(1, 1));
        var bottomRight = TestOutput.PointToScreen(new Point(TestOutput.ActualWidth - 1, TestOutput.ActualHeight - 1));
        if (confinedBounds is not null || GetClipCursor(out originalBounds))
        {
            var bounds = new CursorBounds(
                Math.Max(originalBounds.Left, (int)Math.Ceiling(topLeft.X)),
                Math.Max(originalBounds.Top, (int)Math.Ceiling(topLeft.Y)),
                Math.Min(originalBounds.Right, (int)Math.Floor(bottomRight.X)),
                Math.Min(originalBounds.Bottom, (int)Math.Floor(bottomRight.Y)));

            if (bounds.Left < bounds.Right && bounds.Top < bounds.Bottom &&
                confinedBounds != bounds && ClipCursor(in bounds))
                confinedBounds = bounds;
        }

        if (!window.ForceCursor)
        {
            if (confinedBounds is null)
                TestOutput.CaptureMouse();
            window.SetTestCursorHidden(true);
        }
    }

    private void ReleaseTestCursor()
    {
        if (confinedBounds is { } bounds && GetClipCursor(out var currentBounds) && currentBounds == bounds)
            ClipCursor(in originalBounds);

        confinedBounds = null;
        if (TestOutput.IsMouseCaptured)
            TestOutput.ReleaseMouseCapture();
        testWindow?.SetTestCursorHidden(false);
    }

    private void EndTest()
    {
        if (testWindow is not { } window)
            return;

        window.PreviewKeyDown -= OnTestKeyDown;
        window.Activated -= OnTestWindowActivated;
        window.Deactivated -= OnTestWindowDeactivated;
        window.LocationChanged -= OnTestBoundsChanged;
        TestOutput.LayoutUpdated -= OnTestBoundsChanged;
        ReleaseTestCursor();
        window.SetTouchpadTestActive(false);
        testWindow = null;
        if (testModel is { } model)
            model.ConfigurationTest = false;
        testModel = null;
        TestOutput.Visibility = Visibility.Collapsed;
        TestStatus.Visibility = Visibility.Collapsed;
        TestSetup.Visibility = Visibility.Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CursorBounds(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(in CursorBounds bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClipCursor(out CursorBounds bounds);
}
