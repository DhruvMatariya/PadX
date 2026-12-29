using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadX.Actions;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;
using PadX.Presentation;
using Forms = System.Windows.Forms;

namespace PadX.App.Views;

internal sealed class TrayLevelControls : IDesktopTray
{
    private readonly Window owner;
    private readonly IPadXConfigurationManager configuration;
    private readonly Forms.NotifyIcon icon;
    private readonly System.Drawing.Icon levelIcon;
    private Window? flyout;
    private bool disposed;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Forms.ToolStripMenuItem status = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem pause, practice, restart;
    private bool levels;
    private ReaderStatus currentStatus = new(ReaderState.Stopped, "");
    private bool busy;
    public event Action<TrayAction>? Requested;

    private Forms.ToolStripMenuItem Add(string text, TrayAction action)
    {
        var item = new Forms.ToolStripMenuItem(text);
        item.Click += (_, _) => Requested?.Invoke(action);
        menu.Items.Add(item);
        return item;
    }

    public void Update(ReaderStatus current, bool working)
    {
        if (disposed) return;
        currentStatus = current;
        busy = working;
        bool running = current.State == ReaderState.Running;
        bool show = !configuration.GetCurrent().Global.HideTrayStatus;
        string label = running ? current.PauseReason ?? "Reader running" :
            current.State == ReaderState.Failed ? "Reader unavailable · " + current.Detail : "Reader " + current.Label;
        status.Text = label.Length > 80 ? label[..79] + "…" : label;
        status.Available = show || !running;
        icon.Text = show ? "PadX · " + status.Text : "PadX";
        pause.Text = current.ManuallyPaused ? "Resume Gestures" : "Pause Gestures";
        pause.Enabled = practice.Enabled = running && !working;
        practice.Checked = running && current.PracticeMode;
        restart.Enabled = !working && current.State is ReaderState.Running or ReaderState.Failed or ReaderState.Stopped;
    }

    public void Report(string message)
    {
        if (!disposed)
            icon.ShowBalloonTip(5000, "PadX", message, Forms.ToolTipIcon.Warning);
    }

    public TrayLevelControls(Window owner, IPadXConfigurationManager configuration)
    {
        this.owner = owner;
        this.configuration = configuration;
        menu.Items.Add(status);
        Add("Open PadX", TrayAction.Open);
        menu.Items.Add(new Forms.ToolStripSeparator());
        pause = Add("Pause Gestures", TrayAction.Pause);
        practice = Add("Practice Mode", TrayAction.Practice);
        restart = Add("Restart Reader", TrayAction.Restart);
        menu.Items.Add(new Forms.ToolStripSeparator());
        Add("Settings", TrayAction.Settings);
        Add("Exit PadX", TrayAction.Exit);
        levelIcon = CreateLevelIcon();
        icon = new Forms.NotifyIcon
        {
            Icon = levelIcon,
            ContextMenuStrip = menu, Text = "PadX", Visible = true
        };
        icon.MouseClick += OnIconClick;
        icon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button != Forms.MouseButtons.Left) return;
            flyout?.Close();
            Requested?.Invoke(TrayAction.Open);
        };
        configuration.ConfigurationChanged += OnConfigurationChanged;
        UpdateIcon(configuration.GetCurrent());
    }

    private void OnConfigurationChanged(object? sender, PadXConfiguration current) =>
        owner.Dispatcher.BeginInvoke(() => UpdateIcon(current));

    private void UpdateIcon(PadXConfiguration current)
    {
        if (disposed)
            return;
        var feedback = current.Global.Feedback;
        Update(currentStatus, busy);
        levels = feedback.Enabled && (feedback.VolumeWidget?.InTray == true || feedback.BrightnessWidget?.InTray == true);
        flyout?.Close();
    }

    private void OnIconClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left)
            return;
        if (!levels)
        {
            Requested?.Invoke(TrayAction.Open);
            return;
        }
        if (flyout is not null)
        {
            flyout.Close();
            return;
        }

        var feedback = configuration.GetCurrent().Global.Feedback;
        var panel = new StackPanel { Margin = new Thickness(14) };
        if (feedback.VolumeWidget?.InTray == true)
            panel.Children.Add(CreateControl(DefaultSlideConfiguration.Volume, "Volume", feedback));
        if (feedback.BrightnessWidget?.InTray == true)
            panel.Children.Add(CreateControl(DefaultSlideConfiguration.Brightness, "Brightness", feedback));
        var window = new Window
        {
            Title = "PadX level controls", Width = 292, SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Topmost = true, Background = (System.Windows.Media.Brush)owner.FindResource("SurfaceBrush"),
            FontFamily = (System.Windows.Media.FontFamily)owner.FindResource("InterfaceFont"), Content = panel
        };
        window.PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) window.Close(); };
        bool closing = false;
        window.Closing += (_, _) => closing = true;
        window.Deactivated += (_, _) => { if (!closing) window.Close(); };
        window.Closed += (_, _) => flyout = null;
        flyout = window;
        window.Measure(new Size(window.Width, double.PositiveInfinity));
        var area = SystemParameters.WorkArea;
        var point = WidgetPlacement.Resolve(area, new Size(window.Width, window.DesiredSize.Height),
            FeedbackPosition.BottomRight, new WidgetDesign { ByTaskbar = true });
        var cursor = Forms.Cursor.Position;
        var transform = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var cursorPosition = transform.Transform(new Point(cursor.X, cursor.Y));
        bool verticalTaskbar = area.Left > 6 || SystemParameters.PrimaryScreenWidth - area.Right > 6;
        window.Left = verticalTaskbar ? point.X : Math.Clamp(cursorPosition.X - window.Width / 2,
            area.Left, Math.Max(area.Left, area.Right - window.Width));
        window.Top = !verticalTaskbar ? point.Y : Math.Clamp(cursorPosition.Y - window.DesiredSize.Height / 2,
            area.Top, Math.Max(area.Top, area.Bottom - window.DesiredSize.Height));
        window.Show();
        window.Activate();
    }

    private FrameworkElement CreateControl(string action, string label, FeedbackConfiguration feedback)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var status = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) };
        panel.Children.Add(status);
        var widget = new LevelWidget
        {
            Theme = feedback.Theme, Design = feedback.DesignFor(action), ActionType = action, IsThumbnail = true
        };
        var slider = new Slider { Maximum = 100, SmallChange = 1, LargeChange = 10, IsMoveToPointEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        panel.Children.Add(new Viewbox { Child = widget, MaxHeight = 100, StretchDirection = StretchDirection.DownOnly });
        panel.Children.Add(slider);

        void Update(bool write)
        {
            try
            {
                using var control = WindowsLevelControls.Open(action);
                int level = write ? control.SetLevel((int)Math.Round(slider.Value)).After : control.ReadLevel();
                slider.Value = level;
                widget.UpdateLevel(action, level);
                status.Text = label;
            }
            catch (Exception error)
            {
                Trace.TraceWarning("PadX tray control: {0}", error.Message);
                status.Text = label + " unavailable";
                slider.IsEnabled = false;
            }
        }

        slider.PreviewMouseLeftButtonUp += (_, _) => Update(true);
        slider.KeyUp += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                Update(true);
        };
        slider.ValueChanged += (_, _) => widget.UpdateLevel(action, (int)Math.Round(slider.Value));
        Update(false);
        return panel;
    }

    private static System.Drawing.Icon CreateLevelIcon()
    {
        using var stream = Application.GetResourceStream(
            new Uri("/PadX.App;component/Resources/PadX.ico", UriKind.Relative)).Stream;
        return new System.Drawing.Icon(stream, 32, 32);
    }

    public void Dispose()
    {
        disposed = true;
        configuration.ConfigurationChanged -= OnConfigurationChanged;
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        levelIcon.Dispose();
        flyout?.Close();
    }
}
