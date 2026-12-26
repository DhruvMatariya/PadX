using System.Text.Json.Serialization;

namespace PadX.Core;

/// <summary>Identifies a configured action and optional level settings.</summary>
public sealed record ActionConfig(string Type)
{
    public const string ShortcutType = "keyboardShortcut";
    public const string ClipboardType = "clipboardHistory";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KeyboardShortcut? Shortcut { get; init; }

    /// <summary>Percentage points per usable long-axis length of the zone. Defaults to 500.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Sensitivity { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Minimum { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Maximum { get; init; }

    /// <summary>Overrides the default cursor-lock policy for this binding when globally enabled.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LockCursor { get; init; }
}
