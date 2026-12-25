namespace PadX.Core;

/// <summary>The contacts reported together at one instant.</summary>
/// <param name="Timestamp">The capture time of the frame.</param>
/// <param name="Contacts">The contacts belonging to the frame.</param>
public sealed record ContactFrame(DateTimeOffset Timestamp, IReadOnlyList<Contact> Contacts);
