using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record SettingsChoice<T>(T Value, string Label);

internal sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private PadXConfiguration baseline;
    private PadXConfiguration? pendingSave;
    private bool loading, saving, disposed;
    private PadXConfiguration proposed;
    private bool conflicted;

    [ObservableProperty] private string brightness = "";
    [ObservableProperty] private string volume = "";
    [ObservableProperty] private bool feedbackEnabled;
    [ObservableProperty] private FeedbackPosition feedbackPosition;
    [ObservableProperty] private FeedbackTheme feedbackTheme;
    [ObservableProperty] private string duration = "";
    [ObservableProperty] private string feedbackWidth = "";
    [ObservableProperty] private string feedbackHeight = "";
    [ObservableProperty] private bool cursorLock;
    [ObservableProperty] private bool pauseFullscreen;
    [ObservableProperty] private bool practice;
    [ObservableProperty] private bool startReader;
    [ObservableProperty] private bool startMinimized;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private string? message;
    [ObservableProperty] private IReadOnlyList<string> errors = [];

    public SettingsViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ReaderControlsViewModel? reader = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        Reader = reader;
        baseline = proposed = manager.GetCurrent();
        manager.ConfigurationChanged += OnConfigurationChanged;
        Load(manager.GetCurrent());
    }

    public ReaderControlsViewModel? Reader { get; }
    public IReadOnlyList<SettingsChoice<FeedbackPosition>> Positions { get; } =
        [new(FeedbackPosition.BottomCenter, "Bottom center"), new(FeedbackPosition.TopCenter, "Top center"),
         new(FeedbackPosition.BottomLeft, "Bottom left"), new(FeedbackPosition.BottomRight, "Bottom right")];
    public IReadOnlyList<SettingsChoice<FeedbackTheme>> Themes { get; } =
        [new(FeedbackTheme.Dark, "Dark"), new(FeedbackTheme.Light, "Light"), new(FeedbackTheme.System, "Follow Windows")];
    public bool CanEdit => !saving;
    public string Status => conflicted ? "Another editor applied changes. Reset Draft to reload them."
        : saving ? "Saving applied settings…" : IsDirty ? "Unapplied settings"
        : pendingSave is not null ? "Applied settings need saving" : "Draft matches applied settings";

    public string BrightnessSource => DescribeSensitivity(Brightness);
    public string VolumeSource => DescribeSensitivity(Volume);

    private static string DescribeSensitivity(string value) =>
        string.IsNullOrWhiteSpace(value) ? $"{SensitivityConfiguration.BuiltInDefault:G} · built-in default"
        : ParseDouble(value, out var number) && number > 0 ? $"{number:G} · global default" : "Enter a positive number.";

    private bool CanApply() => IsDirty && !conflicted && !saving && Errors.Count == 0;
    private bool CanReset() => (IsDirty || conflicted) && !saving;
    private bool CanRestore() => !saving && !conflicted;
    private bool CanSave() => pendingSave is not null && !conflicted && !saving;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void ApplySettings()
    {
        if (!CanApply())
            return;
        var result = manager.ApplyIfCurrent(proposed, baseline);
        if (result is { Status: ConfigurationStatus.Success, Configuration: { } applied })
        {
            pendingSave = applied;
            Load(applied);
            Message = "Applied. Save and restart Reader to use these settings for live gestures.";
        }
        else
        {
            conflicted = !ReferenceEquals(manager.GetCurrent(), baseline);
            Message = DescribeFailure(result);
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveSettingsAsync(CancellationToken token)
    {
        if (!CanSave() || pendingSave is not { } applied)
            return;
        saving = true;
        NotifyState();
        try
        {
            var result = await Task.Run(() => manager.SaveIfCurrentAsync(applied, token), token);
            if (disposed)
                return;
            if (result.Status == ConfigurationStatus.Success)
            {
                pendingSave = null;
                Reader?.MarkConfigurationSaved(applied);
                Message = "Settings saved. Restart Reader for live changes. Launch preferences apply next time PadX opens.";
            }
            else
                Message = DescribeFailure(result);
            Observe(manager.GetCurrent());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not save settings: {error.Message}";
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
        Message = "Global defaults are in the draft. Apply and Save to keep them.";
    }

    private static string DescribeFailure(ConfigurationResult result) =>
        result.Diagnostics.FirstOrDefault()?.Message ?? result.Status.ToString();

    private void OnConfigurationChanged(object? sender, PadXConfiguration ignored) => dispatcher.Post(() =>
    {
        if (!disposed)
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
        if (!ReferenceEquals(pendingSave, current))
            pendingSave = null;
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
        Duration = settings.Feedback.DurationMilliseconds.ToString(CultureInfo.CurrentCulture);
        FeedbackWidth = settings.Feedback.Width?.ToString(CultureInfo.CurrentCulture) ?? "";
        FeedbackHeight = settings.Feedback.Height?.ToString(CultureInfo.CurrentCulture) ?? "";
        CursorLock = settings.CursorLock.Enabled;
        PauseFullscreen = settings.PauseInFullscreen;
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
            PauseInFullscreen = PauseFullscreen, StartInPracticeMode = Practice,
            DisableReaderAutoStart = !StartReader, StartMinimized = StartMinimized,
            Feedback = new()
            {
                Enabled = FeedbackEnabled, Position = FeedbackPosition, Theme = FeedbackTheme,
                DurationMilliseconds = duration, Width = width, Height = height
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
        OnPropertyChanged(nameof(BrightnessSource));
        OnPropertyChanged(nameof(VolumeSource));
        ApplySettingsCommand.NotifyCanExecuteChanged();
        SaveSettingsCommand.NotifyCanExecuteChanged();
        ResetDraftCommand.NotifyCanExecuteChanged();
        RestoreDefaultsCommand.NotifyCanExecuteChanged();
    }

    partial void OnBrightnessChanged(string value) => Refresh();
    partial void OnVolumeChanged(string value) => Refresh();
    partial void OnFeedbackEnabledChanged(bool value) => Refresh();
    partial void OnFeedbackPositionChanged(FeedbackPosition value) => Refresh();
    partial void OnFeedbackThemeChanged(FeedbackTheme value) => Refresh();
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
        SaveSettingsCommand.Cancel();
        manager.ConfigurationChanged -= OnConfigurationChanged;
    }
}
