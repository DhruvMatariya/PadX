#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.Reader.Overlay;

internal partial class LevelOverlayWindow : Window
{
    private const int ExtendedStyle = -20;
    private const int PassThrough = 0x00000020;
    private const int ToolWindow = 0x00000080;
    private const int NoActivate = 0x08000000;
    private static readonly Appearance Volume = new("Volume", "#A5C9FF", "#364560", "#1758AA", "#DCEBFE",
        "M 2,9 H 6 L 12,4 V 20 L 6,15 H 2 Z M 15,9 Q 18,12 15,15 M 18,6 Q 24,12 18,18");
    private static readonly Appearance Brightness = new("Brightness", "#FFD18B", "#594631", "#904A0D", "#FAE9D2",
        "M 16,12 A 4,4 0 1 1 8,12 A 4,4 0 1 1 16,12 M 12,2 V 5 M 12,19 V 22 M 2,12 H 5 M 19,12 H 22 M 5,5 L 7,7 M 17,17 L 19,19 M 5,19 L 7,17 M 17,7 L 19,5");
    private Appearance? current;
    private FeedbackConfiguration settings = new();
    private bool lightTheme;
    private bool observingDisplay;

    public LevelOverlayWindow() => InitializeComponent();

    internal void ShowLevel(LevelFeedback feedback)
    {
        var appearance = feedback.ActionType == DefaultSlideConfiguration.Brightness ? Brightness : Volume;
        var themeChanged = current is null || settings.Theme != feedback.Settings.Theme;
        settings = feedback.Settings;
        if (themeChanged)
            lightTheme = UsesLightTheme(settings.Theme);
        if (current != appearance || themeChanged)
        {
            current = appearance;
            Label.Text = appearance.Label;
            LevelIcon.Data = appearance.Geometry;
            LevelIcon.Stroke = Level.Foreground = lightTheme ? appearance.LightAccent : appearance.DarkAccent;
            IconTile.Background = lightTheme ? appearance.LightTile : appearance.DarkTile;
            Card.Background = lightTheme ? BrushFrom("#F9FFFFFF") : BrushFrom("#F423252B");
            Card.BorderBrush = lightTheme ? BrushFrom("#FFD6D9DF") : BrushFrom("#574B505C");
            Label.Foreground = Percent.Foreground = lightTheme ? Brushes.Black : BrushFrom("#F2F4F8");
            Level.Background = lightTheme ? BrushFrom("#FFDDE2E9") : BrushFrom("#454752");
        }

        Width = settings.Width ?? 264;
        Height = settings.Height ?? 78;
        Card.Padding = Height < 64 ? new Thickness(12, 5, 12, 5) : new Thickness(14, 12, 14, 12);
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
        const int margin = 24;
        Left = settings.Position switch
        {
            FeedbackPosition.BottomLeft => area.Left + Math.Min(margin, Math.Max(0, area.Width - Width)),
            FeedbackPosition.BottomRight => Math.Max(area.Left, area.Right - Width - margin),
            _ => area.Left + Math.Max(0, (area.Width - Width) / 2)
        };
        Top = settings.Position == FeedbackPosition.TopCenter ? area.Top + margin :
            Math.Max(area.Top, area.Bottom - Height - margin);
    }

    private static bool UsesLightTheme(FeedbackTheme theme)
    {
        if (theme != FeedbackTheme.System)
            return theme == FeedbackTheme.Light;
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is not 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    private static Brush BrushFrom(string color) => Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint window, int index, int value);

    private sealed class Appearance(string label, string darkAccent, string darkTile, string lightAccent,
        string lightTile, string geometry)
    {
        public string Label { get; } = label;
        public Brush DarkAccent { get; } = BrushFrom(darkAccent);
        public Brush DarkTile { get; } = BrushFrom(darkTile);
        public Brush LightAccent { get; } = BrushFrom(lightAccent);
        public Brush LightTile { get; } = BrushFrom(lightTile);
        public Geometry Geometry { get; } = Frozen(System.Windows.Media.Geometry.Parse(geometry));

    }

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
#endif
