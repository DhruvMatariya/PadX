using System.Text.Json.Serialization;

namespace PadX.Core;

/// <summary>Maps a gesture in one zone to an ordered list of configured actions.</summary>
public sealed record Binding(
    [property: JsonPropertyName("zone")] string ZoneId,
    GestureKind Gesture,
    IReadOnlyList<ActionConfig> Actions);
