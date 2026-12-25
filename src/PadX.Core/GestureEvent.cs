namespace PadX.Core;

/// <summary>Notification that the engine recognized a gesture in a zone.</summary>
/// <param name="ZoneId">The ID of the zone where the gesture began.</param>
/// <param name="Gesture">The recognized gesture.</param>
/// <param name="Delta">The gesture's signed adjustment, used by continuous actions such as slides.</param>
public sealed record GestureEvent(string ZoneId, GestureKind Gesture, double Delta);
