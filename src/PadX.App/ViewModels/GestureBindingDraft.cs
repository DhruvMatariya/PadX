using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record ActionChoice(string? Id, string Name, string Description, string Category)
{
    public static ActionChoice Unassigned { get; } =
        new(GestureBinding.NoAction, "Unassigned · do nothing", "Blocks this gesture, including any shared slide action.", "");
    public string Display => Id is null ? Name : $"{Category} · {Name}";

    public static ActionChoice From(LevelActionRegistration registration) => registration.Id switch
    {
        DefaultSlideConfiguration.Volume => new(registration.Id, "Volume", "Adjust the Windows default playback device’s master volume.", "System levels"),
        DefaultSlideConfiguration.Brightness => new(registration.Id, "Brightness", "Adjust the built-in display’s brightness.", "System levels"),
        var id => new(id, id, "Registered level control.", "System levels")
    };
}

internal sealed record HistoryChoice(LevelOperation Value, string Label);

internal sealed record CursorChoice(string Label, bool? Value);

internal sealed partial class GestureBindingDraft : ObservableObject
{
    private readonly GlobalSettings global;
    private readonly ProfileConfiguration profile;
    private readonly ZoneConfiguration zone;
    private readonly GestureBinding? original;
    public GestureKind Gesture { get; }
    public GestureDirection Direction { get; }
    public string Label { get; }
    public bool IsCompatible { get; }
    public string Behavior { get; }
    public bool HasAction => Action?.Id is not (null or GestureBinding.NoAction);
    public bool BlocksFallback => Action?.Id == GestureBinding.NoAction;
    public IReadOnlyList<ActionChoice> Choices { get; }
    public bool ShowShortcut => Action?.Id == ActionConfig.ShortcutType;
    public IReadOnlyList<HistoryChoice> HistoryChoices { get; } =
        [new(LevelOperation.Decrease, "Previous item"), new(LevelOperation.Increase, "Next item")];
    private HistoryChoice historyDirection;
    public HistoryChoice HistoryDirection
    {
        get => historyDirection;
        set
        {
            if (value != null && SetProperty(ref historyDirection, value))
                OnPropertyChanged(nameof(RowStatus));
        }
    }
    public bool ShowClipboard => Action?.Id == ActionConfig.ClipboardType;
    public string ClipboardNote => global.ClipboardHistoryEnabled ? "Lift to copy. Two fingers cancel." :
        "Enable Clipboard History gestures in Settings to use this action.";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RowStatus))]
    private KeyboardShortcut? shortcut;
    [ObservableProperty] private string clipboardSpeed;
    public bool ShowLevelSettings => !ShowClipboard && HasAction && IsCompatible && Gesture == GestureKind.Slide;
    public bool ShowOperation => ShowLevelSettings && Direction != GestureDirection.None &&
        Action?.Id is DefaultSlideConfiguration.Volume or DefaultSlideConfiguration.Brightness;
    public LevelOperation[] Operations { get; } = Enum.GetValues<LevelOperation>();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RowStatus))]
    private LevelOperation operation;
    public bool IsSavedOnly => Gesture != GestureKind.Slide && !ShowShortcut;
    [ObservableProperty] private string? fallbackStatus;
    public string RowStatus => !IsCompatible ? "Unavailable on this axis" :
        BlocksFallback ? "Unassigned · no action" : !HasAction ? FallbackStatus ?? "No assignment"
        : !Enabled ? $"{Action!.Name} · Disabled"
        : ShowShortcut ? Shortcut?.ToString() ?? "Record a shortcut"
        : ShowClipboard ? $"Clipboard History · {HistoryDirection.Label}"
        : IsSavedOnly ? $"{Action!.Name} · Stored only" : ShowOperation ? $"{Action!.Name} · {Operation}" : $"{Action!.Name} · Enabled";
    private static readonly IReadOnlyList<CursorChoice> CursorOptions = [new("Inherit action default", null), new("On", true), new("Off", false)];
    public IReadOnlyList<CursorChoice> CursorChoices => CursorOptions;
    public FeedbackPosition[] FeedbackPositions { get; } = Enum.GetValues<FeedbackPosition>();
    public FeedbackTheme[] FeedbackThemes { get; } = Enum.GetValues<FeedbackTheme>();

    private ActionChoice action;
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private string sensitivity;
    [ObservableProperty] private string minimum;
    [ObservableProperty] private string maximum;
    [ObservableProperty] private bool customFeedback;
    [ObservableProperty] private bool feedbackEnabled;
    [ObservableProperty] private string feedbackDuration;
    [ObservableProperty] private string feedbackWidth;
    [ObservableProperty] private string feedbackHeight;
    [ObservableProperty] private FeedbackPosition feedbackPosition;
    [ObservableProperty] private FeedbackTheme feedbackTheme;
    [ObservableProperty] private CursorChoice cursor;

    public ActionChoice? Action
    {
        get => action;
        set
        {
            // A selector can transiently clear its selection during rebinding. The named choices encode edits.
            if (value is not null && SetProperty(ref action, value))
                OnActionChanged();
        }
    }

    public GestureBindingDraft(GlobalSettings global, ProfileConfiguration profile, ZoneConfiguration zone,
        GestureKind gesture, GestureDirection direction, IReadOnlyList<ActionChoice> actions)
    {
        this.global = global;
        this.profile = profile;
        this.zone = zone;
        Gesture = gesture;
        Direction = direction;
        original = zone.Bindings.FirstOrDefault(binding => binding.Gesture == gesture && binding.Direction == direction);
        Label = (gesture, direction) switch
        {
            (GestureKind.Tap, _) => "Single tap",
            (GestureKind.DoubleTap, _) => "Double tap",
            (GestureKind.Hold, _) => "Hold",
            (_, GestureDirection.Up) => "↑ Slide up",
            (_, GestureDirection.Down) => "↓ Slide down",
            (_, GestureDirection.Left) => "← Slide left",
            (_, GestureDirection.Right) => "→ Slide right",
            _ => "Zone default"
        };
        var horizontal = zone.Geometry.Width >= zone.Geometry.Height;
        IsCompatible = ConfigurationValidator.SupportsDirection(gesture, direction, zone.Geometry);
        Behavior = gesture != GestureKind.Slide
            ? "Level controls work on slides only. Record a shortcut for a tap or double tap."
            : !IsCompatible ? $"This zone locks to its {(horizontal ? "horizontal" : "vertical")} long axis."
            : direction == GestureDirection.None ? "Fallback for either direction along the zone’s long axis."
            : "Choose what this swipe does.";
        Choices = actions.Where(choice => choice.Id switch
        {
            ActionConfig.ShortcutType => gesture is GestureKind.Tap or GestureKind.DoubleTap,
            ActionConfig.ClipboardType => gesture == GestureKind.Slide && IsCompatible && direction != GestureDirection.None,
            _ => true
        }).ToArray();
        var historyOperation = original?.Action.Type == ActionConfig.ClipboardType ? original.Operation : null;
        historyDirection = HistoryChoices.Single(choice => choice.Value == (historyOperation ?? GestureBinding.ClipboardDefault(direction)));
        shortcut = original?.Action.Shortcut;
        clipboardSpeed = original?.Action.Type == ActionConfig.ClipboardType ? Format(original.Action.Sensitivity) : "";
        action = actions.FirstOrDefault(choice => choice.Id == original?.Action.Type) ?? actions[0];
        operation = (!ShowClipboard ? original?.Operation : null) ?? GestureBinding.DefaultOperation(direction);
        enabled = original is { IsSuppressed: false } ? original.Enabled : true;
        sensitivity = ShowClipboard ? "" : Format(original?.Action.Sensitivity);
        minimum = Format(original?.Action.Minimum);
        maximum = Format(original?.Action.Maximum);
        cursor = CursorChoices.First(choice => choice.Value == original?.Action.LockCursor);
        var feedback = original?.Feedback ?? global.Feedback;
        customFeedback = original?.Feedback is not null;
        feedbackEnabled = feedback.Enabled;
        feedbackDuration = Format<int>(feedback.DurationMilliseconds);
        feedbackWidth = Format(feedback.Width);
        feedbackHeight = Format(feedback.Height);
        feedbackPosition = feedback.Position;
        feedbackTheme = feedback.Theme;
    }

    public string EffectiveSensitivity
    {
        get
        {
            if (!HasAction || Action?.Id is not { } id || !TrySensitivity(Sensitivity, out var points))
                return "";
            var template = new GestureBinding(Gesture, new ActionConfig(id) { Sensitivity = points });
            var effective = ConfigurationPrecedence.ResolveSensitivitySetting(global, profile, zone, template);
            var source = effective.Source == SensitivitySource.BuiltIn ? "built-in default" : effective.Source.ToString().ToLowerInvariant();
            return $"{effective.Value:G} percentage points per usable zone length · {source}";
        }
    }

    public string FeedbackInheritance => CustomFeedback ? "Using this binding’s feedback settings."
        : $"Global feedback · {(global.Feedback.Enabled ? "on" : "off")} · {global.Feedback.DurationMilliseconds} ms · {global.Feedback.Position}";

    public string CursorNote => global.CursorLock.Enabled
        ? "Cursor locking is available while an eligible slide runs."
        : "Global cursor lock is off. This binding’s override has no effect until it is enabled.";

    private void OnActionChanged()
    {
        OnPropertyChanged(nameof(HasAction));
        OnPropertyChanged(nameof(BlocksFallback));
        OnPropertyChanged(nameof(ShowShortcut));
        OnPropertyChanged(nameof(IsSavedOnly));
        OnPropertyChanged(nameof(ShowClipboard));
        OnPropertyChanged(nameof(ShowLevelSettings));
        OnPropertyChanged(nameof(ShowOperation));
        OnPropertyChanged(nameof(EffectiveSensitivity));
        OnPropertyChanged(nameof(RowStatus));
    }

    partial void OnSensitivityChanged(string value) => OnPropertyChanged(nameof(EffectiveSensitivity));
    partial void OnEnabledChanged(bool value) => OnPropertyChanged(nameof(RowStatus));
    partial void OnFallbackStatusChanged(string? value) => OnPropertyChanged(nameof(RowStatus));
    partial void OnCustomFeedbackChanged(bool value) => OnPropertyChanged(nameof(FeedbackInheritance));

    [RelayCommand]
    private void ClearAssignment() => Action = ActionChoice.Unassigned;

    public GestureBinding? Build(out string? error)
    {
        error = null;
        if (Action?.Id is not { } id)
            return null;
        if (BlocksFallback)
            return new(Gesture, new(GestureBinding.NoAction)) { Direction = Direction, Enabled = false };

        if (ShowShortcut)
        {
            if (Shortcut?.Valid() != true)
                error = "Record a valid shortcut.";
            return new(Gesture, new(id) { Shortcut = Shortcut }) { Enabled = Enabled };
        }
        if (ShowClipboard)
        {
            if (!TrySensitivity(ClipboardSpeed, out var speed) || speed is < 1 or > 50)
                error = "Choose a speed between 1 and 50.";
            return new(Gesture, new(id) { Sensitivity = speed, LockCursor = Cursor?.Value })
            {
                Direction = Direction, Enabled = Enabled,
                Operation = original?.Operation == null && HistoryDirection.Value == GestureBinding.ClipboardDefault(Direction)
                    ? null : HistoryDirection.Value
            };
        }

        if (!TrySensitivity(Sensitivity, out var points) ||
            !TryOptionalInteger(Minimum, out var min) || !TryOptionalInteger(Maximum, out var max))
        {
            error = "Enter finite sensitivity and whole-number level limits, or leave them blank to inherit defaults.";
            return original;
        }

        FeedbackConfiguration? feedback = null;
        if (CustomFeedback)
        {
            if (!int.TryParse(FeedbackDuration, CultureInfo.CurrentCulture, out var duration) ||
                !TryOptionalInteger(FeedbackWidth, out var width) || !TryOptionalInteger(FeedbackHeight, out var height))
            {
                error = "Enter a whole-number feedback duration and optional whole-number dimensions.";
                return original;
            }
            feedback = new()
            {
                Enabled = FeedbackEnabled, DurationMilliseconds = duration, Width = width, Height = height,
                Position = FeedbackPosition, Theme = FeedbackTheme,
                VolumeWidget = original?.Feedback?.VolumeWidget, BrightnessWidget = original?.Feedback?.BrightnessWidget
            };
        }

        return new GestureBinding(Gesture, new(id)
        {
            Sensitivity = points, Minimum = min, Maximum = max, LockCursor = Cursor?.Value
        })
        {
            Direction = Direction, Enabled = Enabled, Feedback = feedback,
            Operation = ShowOperation && (original?.Operation != null || original?.Action.Type != id ||
                Operation != GestureBinding.DefaultOperation(Direction)) ? Operation : null
        };
    }

    private static string Format<T>(T? value) where T : struct, IFormattable =>
        value?.ToString(null, CultureInfo.CurrentCulture) ?? "";

    private static bool TryOptionalInteger(string text, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!int.TryParse(text, CultureInfo.CurrentCulture, out var number))
            return false;
        value = number;
        return true;
    }

    private static bool TrySensitivity(string text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) || !double.IsFinite(number))
            return false;
        value = number;
        return true;
    }
}
