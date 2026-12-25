using PadX.Core.Configuration;

namespace PadX.Core;

/// <summary>Notification that the engine recognized a gesture in a zone.</summary>
/// <param name="ZoneId">The ID of the zone where the gesture began.</param>
/// <param name="Gesture">The recognized gesture.</param>
/// <param name="Delta">Signed movement on the slide axis since the last update, or total axis movement on lock.</param>
public sealed record GestureEvent(string ZoneId, GestureKind Gesture, double Delta)
{
    public GestureDirection Direction { get; init; }
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Time of release, hold recognition, or the current slide update.</summary>
    public DateTimeOffset EndedAt { get; init; }

    /// <summary>The tracked contact ID. For a double tap this is the second contact ID.</summary>
    public int ContactId { get; init; }

    /// <summary>Horizontal movement from the current contact's landing.</summary>
    public double MovementX { get; init; }

    /// <summary>Vertical movement from the current contact's landing.</summary>
    public double MovementY { get; init; }

    /// <summary>The selected profile as it was at landing.</summary>
    public Profile? Profile { get; init; }

    /// <summary>The landing profile's binding for this zone and gesture, if any.</summary>
    public Binding? Binding { get; init; }

    /// <summary>The version 2 action pinned when the slide locks.</summary>
    public ResolvedBinding? ResolvedBinding { get; init; }
}
