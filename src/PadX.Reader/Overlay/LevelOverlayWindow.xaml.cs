#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PadX.Core;

namespace PadX.Reader.Overlay;

internal partial class LevelOverlayWindow : Window
{
    private const int ExtendedStyle = -20;
    private const int PassThrough = 0x00000020;
    private const int ToolWindow = 0x00000080;
    private const int NoActivate = 0x08000000;
    private static readonly Appearance Volume = new("Volume", "#A5C9FF", "#364560",
        "M 2,9 H 6 L 12,4 V 20 L 6,15 H 2 Z M 15,9 Q 18,12 15,15 M 18,6 Q 24,12 18,18");
    private static readonly Appearance Brightness = new("Brightness", "#FFD18B", "#594631",
        "M 16,12 A 4,4 0 1 1 8,12 A 4,4 0 1 1 16,12 M 12,2 V 5 M 12,19 V 22 M 2,12 H 5 M 19,12 H 22 M 5,5 L 7,7 M 17,17 L 19,19 M 5,19 L 7,17 M 17,7 L 19,5");
    private Appearance? current;
    private bool observingDisplay;

    public LevelOverlayWindow() => InitializeComponent();

    internal void ShowLevel(LevelFeedback feedback)
    {
        var appearance = feedback.ActionType == DefaultSlideConfiguration.Brightness ? Brightness : Volume;
        if (current != appearance)
        {
            current = appearance;
            Label.Text = appearance.Label;
            LevelIcon.Data = appearance.Geometry;
            LevelIcon.Stroke = appearance.Accent;
            Level.Foreground = appearance.Accent;
            IconTile.Background = appearance.Tile;
        }

        Level.Value = feedback.Percent;
        Percent.Text = $"{feedback.Percent}%";
        Position();
        if (!IsVisible)
            Show();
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
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = Math.Max(area.Top, area.Bottom - Height - 24);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint window, int index, int value);

    private sealed class Appearance(string label, string accent, string tile, string geometry)
    {
        public string Label { get; } = label;
        public Brush Accent { get; } = Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(accent)));
        public Brush Tile { get; } = Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(tile)));
        public Geometry Geometry { get; } = Frozen(System.Windows.Media.Geometry.Parse(geometry));

        private static T Frozen<T>(T value) where T : Freezable
        {
            value.Freeze();
            return value;
        }
    }
}
#endif
