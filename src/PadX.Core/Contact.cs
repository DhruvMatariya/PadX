namespace PadX.Core;

/// <summary>One finger contact in normalized touchpad coordinates.</summary>
/// <param name="Id">The contact identifier reported by the device.</param>
/// <param name="X">Horizontal position from 0 to 1.</param>
/// <param name="Y">Vertical position from 0 to 1.</param>
/// <param name="IsTipDown">Whether the finger is touching the pad.</param>
/// <param name="IsConfident">Whether the device considers this a valid finger contact.</param>
public readonly record struct Contact(int Id, double X, double Y, bool IsTipDown, bool IsConfident);
