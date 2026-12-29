using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record SettingsChoice<T>(T Value, string Label);
internal sealed record PaletteChoice(WidgetPalette Value, string Label, bool Extra = false);

internal sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private PadXConfiguration baseline;
    private readonly ConfigurationApplication application;
    private readonly PresetStore? presets;
    internal SharingViewModel CreateSharing(ISharingDialogs dialogs) =>
        new(manager, application, presets ?? throw new InvalidOperationException("Preset storage unavailable."), dialogs);
    private bool loading, saving, disposed;
    private PadXConfiguration proposed;
    private bool conflicted;
    private int editVersion;
    private Task write = Task.CompletedTask;
    internal Task AutoSave { get; private set; } = Task.CompletedTask;

    [ObservableProperty] private string brightness = "";
    [ObservableProperty] private string volume = "";
    [ObservableProperty] private bool feedbackEnabled;
    [ObservableProperty] private FeedbackPosition feedbackPosition;
    [ObservableProperty] private FeedbackTheme feedbackTheme;
    [ObservableProperty] private string widgetAction = DefaultSlideConfiguration.Volume;
    private WidgetDesign? volumeWidget;
    private WidgetDesign? brightnessWidget;
    [ObservableProperty] private string duration = "";
    [ObservableProperty] private string feedbackWidth = "";
    [ObservableProperty] private string feedbackHeight = "";
    [ObservableProperty] private bool cursorLock;
    [ObservableProperty] private bool pauseFullscreen;
    [ObservableProperty] private bool clipboardHistory;
    partial void OnClipboardHistoryChanged(bool value) => Refresh();
    [ObservableProperty] private bool screenshotSound;
    partial void OnScreenshotSoundChanged(bool value) => Refresh();
    [ObservableProperty] private bool practice;
    [ObservableProperty] private bool startReader;
    [ObservableProperty] private bool startMinimized;
    [ObservableProperty] private bool closeToTray;
    [ObservableProperty] private bool recoverReader;
    [ObservableProperty] private bool showTrayStatus;
    [ObservableProperty] private bool startWithWindows;
    [ObservableProperty] private string startupMessage = "Checking Windows registration…";
    [ObservableProperty] private bool startupMismatch;
    private readonly StartupRegistration? registration;
    private readonly SemaphoreSlim startupGate = new(1, 1);

    [RelayCommand]
    private Task RepairStartupAsync() => CheckStartupAsync(true);

    internal async Task CheckStartupAsync(bool repair)
    {
        if (registration == null) return;
        await startupGate.WaitAsync();
        try
        {
            if (disposed) return;
            var enabled = manager.GetCurrent().Global.StartWithWindows;
            var result = await Task.Run(() => registration.Check(enabled, repair));
            if (disposed) return;
            StartupMismatch = !result.Matches;
            StartupMessage = result.Message;
        }
        finally { startupGate.Release(); }
    }
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private string? message;
    [ObservableProperty] private IReadOnlyList<string> errors = [];

    public SettingsViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ReaderControlsViewModel? reader = null,
        ConfigurationApplication? application = null, PresetStore? presets = null, StartupRegistration? registration = null)
    {
        this.registration = registration;
        this.presets = presets;
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        Reader = reader;
        this.application = application ?? new(manager);
        baseline = proposed = manager.GetCurrent();
        manager.ConfigurationChanged += OnConfigurationChanged;
        Load(manager.GetCurrent());
    }

    public ReaderControlsViewModel? Reader { get; }
    public IReadOnlyList<SettingsChoice<string>> WidgetActions { get; } =
        [new(DefaultSlideConfiguration.Volume, "Volume"), new(DefaultSlideConfiguration.Brightness, "Brightness")];

    public IReadOnlyList<SettingsChoice<WidgetLayout>> FeaturedLayouts { get; } =
        [new(WidgetLayout.Card, "Card"), new(WidgetLayout.Capsule, "Capsule"),
         new(WidgetLayout.Tile, "Icon tile"), new(WidgetLayout.Ribbon, "Ribbon")];

    public IEnumerable<SettingsChoice<WidgetLayout>> WidgetLayouts => FeaturedLayouts.Concat(
        [new(WidgetLayout.Dial, "Dial"), new(WidgetLayout.Meter, "Segment meter"),
         new(WidgetLayout.Glass, "Liquid glass"), new(WidgetLayout.Brick, "Brick"),
         new(WidgetLayout.Pocket, "Pocket"), new(WidgetLayout.Halo, "Halo"),
         new(WidgetLayout.Frost, "Frost"), new(WidgetLayout.Twin, "Twin rail")]);

    public IReadOnlyList<PaletteChoice> WidgetPalettes { get; } =
        [new(WidgetPalette.Midnight, "Midnight"), new(WidgetPalette.Porcelain, "Porcelain"),
         new(WidgetPalette.System, "Windows"), new(WidgetPalette.Aurora, "Aurora"),
         new(WidgetPalette.Lagoon, "Lagoon"), new(WidgetPalette.Ember, "Ember"),
         new(WidgetPalette.Rose, "Rose", true), new(WidgetPalette.Jade, "Jade", true),
         new(WidgetPalette.Amber, "Amber", true), new(WidgetPalette.Glacier, "Glacier", true),
         new(WidgetPalette.Graphite, "Graphite", true), new(WidgetPalette.Lilac, "Lilac", true)];

    public IReadOnlyList<SettingsChoice<string>> WidgetAccents { get; } =
        [new("#C4A7FF", "Lavender"), new("#8ABFFF", "Glacier"), new("#88E5CE", "Mint"),
         new("#FFD287", "Honey"), new("#FFAAA1", "Coral"), new("#F7A8DB", "Orchid")];

    [RelayCommand]
    private void SetWidgetAccent(string? color) => WidgetAccent = color ?? "";

    public WidgetDesign? ActiveWidget => WidgetAction == DefaultSlideConfiguration.Brightness ? brightnessWidget : volumeWidget;

    public WidgetLayout ActiveWidgetLayout
    {
        get => ActiveWidget?.Layout ?? WidgetDesign.LegacyLayout(FeedbackTheme);
        set => ChangeWidget((ActiveWidget ?? new()) with { Layout = value });
    }

    public WidgetPalette ActiveWidgetPalette
    {
        get => ActiveWidget?.Palette ?? WidgetDesign.LegacyPalette(FeedbackTheme);
        set => ChangeWidget((ActiveWidget ?? new()) with { Palette = value });
    }

    public IReadOnlyList<WidgetEffect> WidgetEffects { get; } = Enum.GetValues<WidgetEffect>();
    public WidgetEffect ActiveEffect
    {
        get => ActiveWidget?.Effect ?? WidgetEffect.None;
        set => ChangeWidget((ActiveWidget ?? new()) with { Effect = value == WidgetEffect.None ? null : value });
    }

    public bool HasEffect => ActiveEffect != WidgetEffect.None;
    public int EffectStrength
    {
        get => ActiveWidget?.EffectStrength ?? 60;
        set => ChangeWidget((ActiveWidget ?? new()) with { EffectStrength = value });
    }

    public string WidgetAccent
    {
        get => ActiveWidget?.Accent ?? "";
        set => ChangeWidget((ActiveWidget ?? new()) with { Accent = string.IsNullOrWhiteSpace(value) ? null : value.Trim() });
    }

    public string? WidgetAccentError => WidgetAccent.Length == 0 || WidgetDesign.IsAccent(WidgetAccent)
        ? null : "Enter a color in #RRGGBB format.";

    public bool WidgetByTaskbar
    {
        get => ActiveWidget?.ByTaskbar == true;
        set => ChangeWidget((ActiveWidget ?? new()) with { ByTaskbar = value });
    }

    public bool WidgetInTray
    {
        get => ActiveWidget?.InTray == true;
        set => ChangeWidget((ActiveWidget ?? new()) with { InTray = value });
    }

    public string WidgetPlacementStatus => WidgetInTray ? "Opens from the PadX notification-area icon" : WidgetByTaskbar ? "Beside the Windows taskbar"
        : ActiveWidget?.Anchor is not null ? "Custom screen position" : "Default screen position";

    public void PlaceWidget(WidgetAnchor anchor, bool rotated, int? width = null, int? height = null) =>
        ChangeWidget((ActiveWidget ?? new()) with { Anchor = anchor, ByTaskbar = false, InTray = false, Rotated = rotated, Width = width ?? ActiveWidget?.Width, Height = height ?? ActiveWidget?.Height });

    private void ChangeWidget(WidgetDesign design)
    {
        WidgetDesign? value = design == new WidgetDesign() ? null : design;
        if (ActiveWidget == value)
            return;

        if (WidgetAction == DefaultSlideConfiguration.Brightness)
            brightnessWidget = value;
        else
            volumeWidget = value;
        NotifyWidget();
        Refresh();
    }

    private void NotifyWidget()
    {
        OnPropertyChanged(nameof(ActiveWidget));
        OnPropertyChanged(nameof(ActiveWidgetLayout));
        OnPropertyChanged(nameof(ActiveWidgetPalette));
        OnPropertyChanged(nameof(ActiveEffect));
        OnPropertyChanged(nameof(HasEffect));
        OnPropertyChanged(nameof(EffectStrength));
        OnPropertyChanged(nameof(WidgetAccent));
        OnPropertyChanged(nameof(WidgetAccentError));
        OnPropertyChanged(nameof(WidgetByTaskbar));
        OnPropertyChanged(nameof(WidgetInTray));
        OnPropertyChanged(nameof(WidgetPlacementStatus));
    }

    partial void OnWidgetActionChanged(string value) => NotifyWidget();

    public bool CanEdit => !conflicted;
    public bool NeedsReload => conflicted || Errors.Count > 0 || (Message != null && IsDirty);
    public string Status => conflicted ? "Settings changed elsewhere. Reload to continue."
        : saving ? "Saving…" : Errors.Count > 0 ? "Check the values below." : "";

    public const double SliderMinimum = 1;
    public const double SliderMaximum = 1500;

    public double BrightnessSlider
    {
        get => SensitivityForSlider(Brightness);
        set => Brightness = value.ToString("0", CultureInfo.CurrentCulture);
    }

    public double VolumeSlider
    {
        get => SensitivityForSlider(Volume);
        set => Volume = value.ToString("0", CultureInfo.CurrentCulture);
    }

    private static double SensitivityForSlider(string input) =>
        ParseDouble(input, out var value) && value is > 0
            ? Math.Clamp(value.Value, SliderMinimum, SliderMaximum)
            : SensitivityConfiguration.BuiltInDefault;

    public string BrightnessSource => DescribeSensitivity(Brightness);
    public string VolumeSource => DescribeSensitivity(Volume);

    private static string DescribeSensitivity(string value) =>
        string.IsNullOrWhiteSpace(value) ? $"{SensitivityConfiguration.BuiltInDefault:G} · built-in default"
        : ParseDouble(value, out var number) && number > 0 ? $"{number:G} · global default" : "Enter a positive number.";

    // Allow typing and slider drags to settle. A new edit supersedes the previous timer.
    private async Task SaveAfterEditAsync(int version)
    {
        await Task.Delay(300);
        if (!disposed && version == editVersion)
            await FlushAsync();
    }

    internal Task FlushAsync()
    {
        editVersion++;
        if (!disposed && !saving && !conflicted && IsDirty)
            write = SaveAsync();
        return write;
    }

    private static WidgetDesign? ValidAccent(WidgetDesign? widget, WidgetDesign? saved)
    {
        if (widget?.Accent is not { } color || WidgetDesign.IsAccent(color))
            return widget;
        var corrected = widget with { Accent = saved?.Accent };
        return corrected == new WidgetDesign() ? null : corrected;
    }

    // Keep incomplete text in the editor without blocking unrelated changes.
    private GlobalSettings SaveableSettings()
    {
        var next = proposed.Global;
        if (Errors.Count == 0) return next;
        var saved = baseline.Global;
        var feedback = next.Feedback;
        return next with
        {
            Sensitivity = new(
                ParseDouble(Brightness, out var b) && b is not <= 0 ? b : saved.Sensitivity.Brightness,
                ParseDouble(Volume, out var v) && v is not <= 0 ? v : saved.Sensitivity.Volume),
            Feedback = feedback with
            {
                DurationMilliseconds = feedback.DurationMilliseconds is >= 100 and <= 10000
                    ? feedback.DurationMilliseconds : saved.Feedback.DurationMilliseconds,
                VolumeWidget = ValidAccent(feedback.VolumeWidget, saved.Feedback.VolumeWidget),
                BrightnessWidget = ValidAccent(feedback.BrightnessWidget, saved.Feedback.BrightnessWidget)
            }
        };
    }

    private async Task SaveAsync()
    {
        saving = true;
        NotifyState();
        try
        {
            while (!disposed && !conflicted)
            {
                var next = SaveableSettings();
                if (next == baseline.Global) break;
                var snapshot = baseline with { Global = next };
                if (manager.Validate(snapshot).Any()) break;
                var result = await application.ApplyAsync(snapshot, baseline, CancellationToken.None);
                if (disposed) return;
                if (result.Desktop is not { Status: ConfigurationStatus.Success, Configuration: { } applied })
                {
                    Message = "Could not save settings. " + result.Message;
                    return;
                }
                var changeStartup = applied.Global.StartWithWindows != baseline.Global.StartWithWindows;
                baseline = applied;
                if (changeStartup)
                    await CheckStartupAsync(true);
                Message = result.Reader?.State == ReaderSyncState.Failed ? result.Message : null;
                // An edit may have arrived while Reader was synchronizing.
                if (next == SaveableSettings()) break;
            }
        }
        catch (Exception error)
        {
            if (!disposed) Message = $"Could not save settings. {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
            {
                Refresh(false);
                Observe(manager.GetCurrent());
            }
        }
    }

    private bool CanReset() => (IsDirty || conflicted) && !saving;
    private bool CanRestore() => !saving && !conflicted;
    [RelayCommand(CanExecute = nameof(CanReset))]
    private void ResetDraft()
    {
        if (!CanReset() || (IsDirty && !confirmation.Confirm("Reload settings", "Discard unsaved values and reload settings?")))
            return;
        Load(manager.GetCurrent());
        _ = CheckStartupAsync(false);
        Message = null;
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void RestoreDefaults()
    {
        if (!CanRestore())
            return;
        var expected = baseline;
        // A modal dialog keeps pumping the dispatcher, including pending save timers.
        editVersion++;
        if (!confirmation.Confirm("Restore global defaults", "Restore and save built-in global settings? Profiles and assignments are kept."))
        {
            AutoSave = FlushAsync();
            return;
        }
        if (!ReferenceEquals(manager.GetCurrent(), expected) || !ReferenceEquals(baseline, expected))
        {
            Observe(manager.GetCurrent());
            return;
        }
        SetFields(PadXConfiguration.CreateDefault().Global with { StartWithWindows = baseline.Global.StartWithWindows });
        Refresh();
        AutoSave = FlushAsync();
    }

    private void OnConfigurationChanged(object? sender, PadXConfiguration ignored) => dispatcher.Post(() =>
    {
        if (!disposed && !saving)
            Observe(manager.GetCurrent());
    });

    private void Observe(PadXConfiguration current)
    {
        if (ReferenceEquals(current, baseline))
            return;
        if (IsDirty)
        {
            conflicted = true;
            NotifyState();
        }
        else
            Load(current);
    }

    private void Load(PadXConfiguration current)
    {
        baseline = current;
        conflicted = false;
        SetFields(current.Global);
        Message = null;
        editVersion++;
        Refresh(false);
    }

    private void SetFields(GlobalSettings settings)
    {
        loading = true;
        Brightness = settings.Sensitivity.Brightness?.ToString("G", CultureInfo.CurrentCulture) ?? "";
        Volume = settings.Sensitivity.Volume?.ToString("G", CultureInfo.CurrentCulture) ?? "";
        FeedbackEnabled = settings.Feedback.Enabled;
        FeedbackPosition = settings.Feedback.Position;
        FeedbackTheme = settings.Feedback.Theme;
        volumeWidget = settings.Feedback.VolumeWidget;
        brightnessWidget = settings.Feedback.BrightnessWidget;
        NotifyWidget();
        Duration = settings.Feedback.DurationMilliseconds.ToString(CultureInfo.CurrentCulture);
        FeedbackWidth = settings.Feedback.Width?.ToString(CultureInfo.CurrentCulture) ?? "";
        FeedbackHeight = settings.Feedback.Height?.ToString(CultureInfo.CurrentCulture) ?? "";
        CursorLock = settings.CursorLock.Enabled;
        PauseFullscreen = settings.PauseInFullscreen;
        ClipboardHistory = settings.ClipboardHistoryEnabled;
        ScreenshotSound = settings.ScreenshotSoundEnabled;
        Practice = settings.StartInPracticeMode;
        StartReader = !settings.DisableReaderAutoStart;
        StartMinimized = settings.StartMinimized;
        CloseToTray = !settings.ExitOnClose;
        RecoverReader = !settings.DisableReaderRecovery;
        ShowTrayStatus = !settings.HideTrayStatus;
        StartWithWindows = settings.StartWithWindows;
        loading = false;
    }

    private void Refresh(bool edited = true)
    {
        if (loading)
            return;
        var problems = new List<string>();
        if (!ParseDouble(Brightness, out var b))
            problems.Add("Enter a finite brightness sensitivity or leave it blank.");
        if (!ParseDouble(Volume, out var v))
            problems.Add("Enter a finite volume sensitivity or leave it blank.");
        if (!int.TryParse(Duration, CultureInfo.CurrentCulture, out var duration))
            problems.Add("Enter a whole-number feedback duration.");
        if (!ParseInt(FeedbackWidth, out var width))
            problems.Add("Enter a whole-number feedback width or leave it blank.");
        if (!ParseInt(FeedbackHeight, out var height))
            problems.Add("Enter a whole-number feedback height or leave it blank.");

        var global = baseline.Global with
        {
            Sensitivity = new(b, v), CursorLock = baseline.Global.CursorLock with { Enabled = CursorLock },
            ClipboardHistoryEnabled = ClipboardHistory,
            ScreenshotSoundEnabled = ScreenshotSound,
            PauseInFullscreen = PauseFullscreen, StartInPracticeMode = Practice,
            ExitOnClose = !CloseToTray, DisableReaderRecovery = !RecoverReader,
            HideTrayStatus = !ShowTrayStatus, StartWithWindows = StartWithWindows,
            DisableReaderAutoStart = !StartReader, StartMinimized = StartMinimized,
            Feedback = new()
            {
                Enabled = FeedbackEnabled, Position = FeedbackPosition, Theme = FeedbackTheme,
                DurationMilliseconds = duration, Width = width, Height = height,
                VolumeWidget = volumeWidget, BrightnessWidget = brightnessWidget
            }
        };
        proposed = baseline with { Global = global };
        if (problems.Count == 0)
            problems.AddRange(manager.Validate(proposed).Select(error =>
                error.Path.EndsWith(".brightness", StringComparison.Ordinal) ? "Brightness: " + error.Message
                : error.Path.EndsWith(".volume", StringComparison.Ordinal) ? "Volume: " + error.Message : error.Message));
        Errors = problems.AsReadOnly();
        IsDirty = problems.Count != 0 || global != baseline.Global;
        if (edited)
        {
            Message = null;
            AutoSave = SaveAfterEditAsync(++editVersion);
        }
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(BrightnessSlider));
        OnPropertyChanged(nameof(VolumeSlider));
        OnPropertyChanged(nameof(BrightnessSource));
        OnPropertyChanged(nameof(VolumeSource));
        OnPropertyChanged(nameof(NeedsReload));
        ResetDraftCommand.NotifyCanExecuteChanged();
        RestoreDefaultsCommand.NotifyCanExecuteChanged();
    }

    partial void OnBrightnessChanged(string value) => Refresh();
    partial void OnVolumeChanged(string value) => Refresh();
    partial void OnFeedbackEnabledChanged(bool value) => Refresh();
    partial void OnFeedbackPositionChanged(FeedbackPosition value) => Refresh();
    partial void OnFeedbackThemeChanged(FeedbackTheme value)
    {
        if (!loading)
            NotifyWidget();
        Refresh();
    }
    partial void OnDurationChanged(string value) => Refresh();
    partial void OnFeedbackWidthChanged(string value) => Refresh();
    partial void OnFeedbackHeightChanged(string value) => Refresh();
    partial void OnCursorLockChanged(bool value) => Refresh();
    partial void OnPauseFullscreenChanged(bool value) => Refresh();
    partial void OnPracticeChanged(bool value) => Refresh();
    partial void OnStartReaderChanged(bool value) => Refresh();
    partial void OnCloseToTrayChanged(bool value) => Refresh();
    partial void OnRecoverReaderChanged(bool value) => Refresh();
    partial void OnShowTrayStatusChanged(bool value) => Refresh();
    partial void OnStartWithWindowsChanged(bool value)
    {
        if (!loading) StartupMessage = "Waiting for saved preference and Windows verification…";
        Refresh();
    }
    partial void OnStartMinimizedChanged(bool value) => Refresh();

    private static bool ParseDouble(string text, out double? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || !double.IsFinite(value))
            return false;
        result = value;
        return true;
    }

    private static bool ParseInt(string text, out int? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!int.TryParse(text, CultureInfo.CurrentCulture, out var value))
            return false;
        result = value;
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        manager.ConfigurationChanged -= OnConfigurationChanged;
    }
}
