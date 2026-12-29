namespace PadX.Core.Configuration;

/// <summary>Profile-based configuration, separate from the version 1 runtime document.</summary>
public sealed record PadXConfiguration(
    int SchemaVersion,
    GlobalSettings Global,
    ProfileConfiguration DefaultProfile,
    IReadOnlyList<ProfileConfiguration> ApplicationProfiles)
{
    public const int CurrentSchemaVersion = 2;

    public static PadXConfiguration CreateDefault()
    {
        var existing = DefaultSlideConfiguration.Create();
        var fallback = existing.Profiles.Single();
        var zones = existing.Zones.Select(zone => new ZoneConfiguration(
            zone,
            zone.Id == "left" ? "Left edge" : "Right edge",
            fallback.Bindings.Where(binding => binding.ZoneId == zone.Id)
                .Select(binding => new GestureBinding(binding.Gesture, binding.Actions.Single())).ToArray())).ToArray();

        return new(CurrentSchemaVersion, new GlobalSettings
        {
            PauseInFullscreen = existing.PauseInFullscreen,
            CursorLock = existing.CursorLock ?? new()
        }, new ProfileConfiguration("default", fallback.Name, zones), []);
    }
}

public sealed record GlobalSettings
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClipboardHistoryEnabled { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ScreenshotSoundEnabled { get; init; }
    public bool PauseInFullscreen { get; init; } = true;
    public bool StartInPracticeMode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisableReaderAutoStart { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StartMinimized { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StartWithWindows { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExitOnClose { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisableReaderRecovery { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideTrayStatus { get; init; }
    public CursorLockSettings CursorLock { get; init; } = new();
    public SensitivityConfiguration Sensitivity { get; init; } = new();
    public FeedbackConfiguration Feedback { get; init; } = new();
}

public sealed record ProfileConfiguration(string Id, string DisplayName, IReadOnlyList<ZoneConfiguration> Zones)
{
    public bool Enabled { get; init; } = true;
    public IReadOnlyList<ApplicationMatchRule> ApplicationRules { get; init; } = [];
    public SensitivityConfiguration? Sensitivity { get; init; }

    /// <summary>Selects the first enabled zone containing the normalized coordinates, including its boundary.</summary>
    public ZoneConfiguration? FindLandingZone(double x, double y) =>
        Zones.FirstOrDefault(zone => zone.Enabled &&
            x >= zone.Geometry.X && x <= zone.Geometry.X + zone.Geometry.Width &&
            y >= zone.Geometry.Y && y <= zone.Geometry.Y + zone.Geometry.Height);
}

/// <summary>Matches an executable basename, case-insensitively, for example editor.exe.</summary>
public sealed record ApplicationMatchRule(string? ProcessName = null)
{
    public string? ApplicationId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Identity => ApplicationId ?? ProcessName ?? "";
}

public sealed record ZoneConfiguration(Zone Geometry, string DisplayName, IReadOnlyList<GestureBinding> Bindings)
{
    public bool Enabled { get; init; } = true;
    public SensitivityConfiguration? Sensitivity { get; init; }

    /// <summary>Prefers an exact direction before an undirected binding for the same gesture.</summary>
    public GestureBinding? FindBinding(GestureKind gesture, GestureDirection direction = GestureDirection.None) =>
        Bindings.FirstOrDefault(binding => binding.Gesture == gesture && binding.Direction == direction) ??
        Bindings.FirstOrDefault(binding => binding.Gesture == gesture && binding.Direction == GestureDirection.None);
}

public enum LevelOperation { Increase, Decrease }

public sealed record GestureBinding(GestureKind Gesture, ActionConfig Action)
{
    public LevelOperation? Operation { get; init; }

    public static LevelOperation DefaultOperation(GestureDirection direction) =>
        direction is GestureDirection.Left or GestureDirection.Up ? LevelOperation.Increase : LevelOperation.Decrease;

    // History rows increase down the list. Older bindings omit operation.
    public static LevelOperation ClipboardDefault(GestureDirection direction) =>
        direction is GestureDirection.Left or GestureDirection.Up ? LevelOperation.Decrease : LevelOperation.Increase;

    public const string NoAction = "none";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSuppressed => Action?.Type == NoAction;
    public bool Enabled { get; init; } = true;
    /// <summary>None represents either direction for a slide and is required for other gestures.</summary>
    public GestureDirection Direction { get; init; }
    public FeedbackConfiguration? Feedback { get; init; }
}
