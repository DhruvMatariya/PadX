using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record SettingsChoice<T>(T Value, string Label);
internal sealed record PaletteChoice(WidgetPalette Value, string Label, string Swatch);

internal sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private PadXConfiguration baseline;
    private readonly ConfigurationApplication application;
    private bool loading, saving, disposed;
    private PadXConfiguration proposed;
    private bool conflicted;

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
    [ObservableProperty] private bool practice;
    [ObservableProperty] private bool startReader;
    [ObservableProperty] private bool startMinimized;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private string? message;
    [ObservableProperty] private IReadOnlyList<string> errors = [];

    public SettingsViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ReaderControlsViewModel? reader = null,
        ConfigurationApplication? application = null)
    {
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
        [new(WidgetPalette.Midnight, "Midnight", "#555069"), new(WidgetPalette.Porcelain, "Porcelain", "#E5EAF7"),
         new(WidgetPalette.System, "Windows", "#8999B0"), new(WidgetPalette.Aurora, "Aurora", "#A486E8"),
         new(WidgetPalette.Lagoon, "Lagoon", "#79C7BE"), new(WidgetPalette.Ember, "Ember", "#E2A487")];

    public IReadOnlyList<SettingsChoice<string>> WidgetAccents { get; } =
        [new("#C4A7FF", "Lavender"), new("#8ABFFF", "Glacier"), new("#88E5CE", "Mint"),
         new("#FFD287", "Honey"), new("#FFAAA1", "Coral"), new("#F7A8DB", "Orchid")];

    [RelayCommand]
    private void SetWidgetAccent(string? color) => WidgetAccent = color ?? "";

    public IEnumerable<PaletteChoice> MoreWidgetPalettes => WidgetPalettes.Concat(
        [new(WidgetPalette.Rose, "Rose", "#DF8AA9"), new(WidgetPalette.Jade, "Jade", "#70D398"),
         new(WidgetPalette.Amber, "Amber", "#EABE65"), new(WidgetPalette.Glacier, "Glacier", "#8BBEFF"),
         new(WidgetPalette.Graphite, "Graphite", "#9A9DAA"), new(WidgetPalette.Lilac, "Lilac", "#D0B0F5")]);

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

    public bool CanEdit => !saving;
    public string Status => conflicted ? "Another editor applied changes. Reset Draft to reload them."
        : saving ? "Saving and synchronizing…" : IsDirty ? "Unapplied settings" : "Draft matches applied settings";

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

    private bool CanApply() => IsDirty && !conflicted && !saving && Errors.Count == 0;
    private bool CanReset() => (IsDirty || conflicted) && !saving;
    private bool CanRestore() => !saving && !conflicted;
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplySettingsAsync(CancellationToken token)
    {
        if (!CanApply())
            return;
        saving = true;
        NotifyState();
        try
        {
            var result = await application.ApplyAsync(proposed, baseline, token);
            if (disposed)
                return;
            if (result.Desktop is { Status: ConfigurationStatus.Success, Configuration: { } applied })
                Load(applied);
            Observe(manager.GetCurrent());
            Message = result.Desktop.Status == ConfigurationStatus.Success
                ? result.Message + " Desktop launch preferences take effect the next time PadX opens."
                : result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not apply settings: {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
                NotifyState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void ResetDraft()
    {
        if (!CanReset() || (IsDirty && !confirmation.Confirm("Reset settings draft", "Discard the unapplied settings?")))
            return;
        Load(manager.GetCurrent());
        Message = "Draft reloaded from applied settings.";
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void RestoreDefaults()
    {
        if (!CanRestore())
            return;
        var expected = baseline;
        if (!confirmation.Confirm("Restore global defaults", "Replace this draft with built-in global settings? Profiles and assignments are kept."))
            return;
        if (!ReferenceEquals(manager.GetCurrent(), expected) || !ReferenceEquals(baseline, expected))
        {
            Observe(manager.GetCurrent());
            return;
        }
        SetFields(PadXConfiguration.CreateDefault().Global);
        Refresh();
        Message = "Global defaults are in the draft. Use Apply and Save to keep them.";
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
        Refresh();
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
        Practice = settings.StartInPracticeMode;
        StartReader = !settings.DisableReaderAutoStart;
        StartMinimized = settings.StartMinimized;
        loading = false;
    }

    private void Refresh()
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
            PauseInFullscreen = PauseFullscreen, StartInPracticeMode = Practice,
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
        ApplySettingsCommand.NotifyCanExecuteChanged();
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
        ApplySettingsCommand.Cancel();
        manager.ConfigurationChanged -= OnConfigurationChanged;
    }
}
