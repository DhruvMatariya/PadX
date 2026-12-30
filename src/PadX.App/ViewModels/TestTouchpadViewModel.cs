using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record FingerDot(double Left, double Top, int Id, double Opacity, bool IsHead)
{
    public static FingerDot Map(DiagnosticFinger finger) =>
        new(Math.Clamp(finger.X, 0, 1) * 568, Math.Clamp(finger.Y, 0, 1) * 328, finger.Id, 1, true);
}

internal sealed class SetupState(string path, string? installationReceipt = null)
{
    // Setup writes a fresh receipt even when reinstalling the same version.
    // Portable builds and the Dashboard checklist keep their per-user behavior.
    public bool Completed => File.Exists(path) &&
        (installationReceipt == null || !File.Exists(installationReceipt) ||
         File.GetLastWriteTimeUtc(path) >= File.GetLastWriteTimeUtc(installationReceipt));

    public void Complete()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var marker = File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        if (installationReceipt != null)
            File.SetLastWriteTimeUtc(marker.SafeFileHandle, DateTime.UtcNow);
    }
}

internal sealed partial class TestTouchpadViewModel : ObservableObject, IDisposable
{
    private readonly TouchMonitor monitor;
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly SetupState setup;
    private readonly Dictionary<int, Queue<FingerDot>> trails = [];
    private bool disposed;
    private bool receiving;
    private bool connected;
    public ReaderControlsViewModel Reader { get; }
    public ObservableCollection<string> Events { get; } = [];
    [ObservableProperty] private bool showSetup;
    [ObservableProperty] private string? setupError;
    [ObservableProperty] private string connection = "Touchpad status unavailable";
    [ObservableProperty] private string profile = "Waiting for Reader";
    [ObservableProperty] private string recognition = "Waiting for Reader";
    [ObservableProperty] private string assignment = "";
    [ObservableProperty] private string execution = "";
    [ObservableProperty] private string landing = "";
    [ObservableProperty] private string count = "No fingers detected";
    [ObservableProperty] private IReadOnlyList<FingerDot> dots = [];
    [ObservableProperty] private IReadOnlyList<string> positions = [];
    [ObservableProperty] private bool configurationTest;
    [ObservableProperty] private bool previewReady;
    [ObservableProperty] private IReadOnlyList<ProfileConfiguration> profiles = [];
    [ObservableProperty] private ProfileConfiguration? selectedProfile;
    [ObservableProperty] private ZoneConfiguration? selectedZone;
    [ObservableProperty] private GestureDirection direction;
    public string Mode => ConfigurationTest
        ? PreviewReady ? "Preview only · hardware actions suspended" : "Waiting for preview confirmation. Lift your fingers before testing."
        : "Live Test · normal gesture settings apply";
    public GestureDirection[] Directions => SelectedZone is not { } zone ? [] :
        zone.Geometry.Width >= zone.Geometry.Height ? [GestureDirection.Left, GestureDirection.Right] :
        [GestureDirection.Up, GestureDirection.Down];

    public string Prediction
    {
        get
        {
            if (SelectedProfile is not { Enabled: true } || SelectedZone is not { Enabled: true } zone)
                return "Choose an enabled profile and zone.";
            var binding = zone.FindBinding(GestureKind.Slide, Direction);
            if (binding is { Enabled: true, Action.Type: ActionConfig.ClipboardType })
                return manager.GetCurrent().Global.ClipboardHistoryEnabled
                    ? $"Preview · {Direction} would open Clipboard History · " +
                      ((binding.Operation ?? GestureBinding.ClipboardDefault(Direction)) == LevelOperation.Increase
                          ? "Next item" : "Previous item") : "Clipboard History gestures disabled";
            return binding is { Enabled: true, IsSuppressed: false }
                ? $"Preview · {Direction} would trigger {binding.Action.Type} · {binding.Operation ?? GestureBinding.DefaultOperation(Direction)}"
                : "Preview · no enabled action";
        }
    }

    public TestTouchpadViewModel(TouchMonitor monitor, IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        ReaderControlsViewModel reader, SetupState setup)
    {
        this.monitor = monitor;
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.setup = setup;
        Reader = reader;
        ShowSetup = !setup.Completed;
        monitor.Changed += Receive;
        manager.ConfigurationChanged += Changed;
        Load();
    }

    [RelayCommand]
    private void DismissSetup()
    {
        try { setup.Complete(); ShowSetup = false; }
        catch (Exception error) { SetupError = error.Message; }
    }

    private void Changed(object? sender, PadXConfiguration snapshot) => dispatcher.Post(() =>
    {
        if (!disposed)
            Load();
    });

    private void Load()
    {
        var config = manager.GetCurrent();
        var id = SelectedProfile?.Id;
        Profiles = [config.DefaultProfile, .. config.ApplicationProfiles];
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == id) ?? Profiles[0];
    }

    partial void OnSelectedProfileChanged(ProfileConfiguration? value) => SelectedZone = value?.Zones.FirstOrDefault();
    partial void OnSelectedZoneChanged(ZoneConfiguration? value)
    {
        OnPropertyChanged(nameof(Directions));
        Direction = Directions.FirstOrDefault();
        OnPropertyChanged(nameof(Prediction));
    }
    partial void OnDirectionChanged(GestureDirection value) => OnPropertyChanged(nameof(Prediction));
    partial void OnConfigurationTestChanged(bool value)
    {
        monitor.Preview = value;
        PreviewReady = false;
        OnPropertyChanged(nameof(Mode));
    }
    partial void OnPreviewReadyChanged(bool value) => OnPropertyChanged(nameof(Mode));

    private void Log(string message, DateTimeOffset time)
    {
        Events.Insert(0, $"{time.ToLocalTime():HH:mm:ss}   {message}");
        if (Events.Count > 50)
            Events.RemoveAt(50);
    }

    internal void Receive(TouchDiagnostics? packet)
    {
        if (disposed)
            return;
        if (packet == null)
        {
            if (receiving)
                Log("Reader diagnostics disconnected", DateTimeOffset.Now);
            receiving = connected = PreviewReady = false;
            Connection = "Touchpad status unavailable";
            Recognition = Profile = "Waiting for Reader";
            Landing = Assignment = Execution = "";
            UpdateFingers([]);
            return;
        }
        if (!receiving)
            Log("Reader started · diagnostics connected", packet.Time);
        if (connected != packet.Connected || !receiving)
        {
            connected = packet.Connected;
            Connection = connected ? "Touchpad connected" : "No supported touchpad detected";
            Log(Connection, packet.Time);
        }
        receiving = true;
        if (Profile != packet.Profile)
            Log("Profile · " + packet.Profile, packet.Time);
        Profile = packet.Profile;
        PreviewReady = ConfigurationTest && packet.Preview;
        Recognition = packet.Recognition;
        Landing = packet.Landing;
        Assignment = packet.Assignment;
        foreach (var item in packet.Events)
        {
            if (item.Message == "Contact detected")
                Execution = "";
            if (item.Message.Contains(" applied · ", StringComparison.Ordinal) ||
                item.Message.StartsWith("Action failed", StringComparison.Ordinal))
                Execution = item.Message;
            Log(item.Message, item.Time);
        }
        UpdateFingers(packet.Fingers);
    }

    private void UpdateFingers(DiagnosticFinger[] fingers)
    {
        if (fingers.Length == 0 && trails.Count == 0)
            return;
        foreach (var id in trails.Keys.Where(id => !fingers.Any(f => f.Id == id)).ToArray())
            trails.Remove(id);
        var dots = new List<FingerDot>();
        var positions = new List<string>();
        foreach (var finger in fingers)
        {
            var head = FingerDot.Map(finger);
            if (!trails.TryGetValue(finger.Id, out var trail))
                trails[finger.Id] = trail = new();
            var direction = "Still";
            if (trail.Count > 0)
            {
                var previous = trail.Last();
                var dx = head.Left - previous.Left;
                var dy = head.Top - previous.Top;
                if (Math.Abs(dx) + Math.Abs(dy) > .5)
                    direction = Math.Abs(dx) > Math.Abs(dy) ? dx > 0 ? "Right" : "Left" : dy > 0 ? "Down" : "Up";
            }
            trail.Enqueue(head);
            if (trail.Count > 12)
                trail.Dequeue();
            var opacity = .05;
            foreach (var dot in trail)
                dots.Add(dot with { IsHead = false, Opacity = opacity += .035 });
            dots.Add(head);
            positions.Add($"Finger {finger.Id}   ·   X {finger.X:P0}   Y {finger.Y:P0}   ·   {finger.Zone}   ·   {direction}");
        }
        Count = fingers.Length switch { 0 => "No fingers detected", 1 => "1 finger detected", _ => $"{fingers.Length} fingers detected" };
        Dots = dots;
        Positions = positions;
    }

    public void Dispose()
    {
        disposed = true;
        monitor.Preview = false;
        monitor.Changed -= Receive;
        manager.ConfigurationChanged -= Changed;
    }
}
