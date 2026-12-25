namespace PadX.Core;

/// <summary>Gesture bindings for a process or the global fallback.</summary>
/// <param name="Name">The display name of the profile.</param>
/// <param name="Process">The process name, or null for the global fallback.</param>
/// <param name="Bindings">The bindings defined by this profile. Per-app profiles inherit other bindings from Global.</param>
public sealed record Profile(string Name, string? Process, IReadOnlyList<Binding> Bindings);
