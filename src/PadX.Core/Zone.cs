using System.Text.Json.Serialization;

namespace PadX.Core;

/// <summary>A named rectangle in normalized touchpad coordinates.</summary>
/// <param name="Id">The ID referenced by bindings.</param>
/// <param name="X">The rectangle's left edge, from 0 to 1.</param>
/// <param name="Y">The rectangle's top edge, from 0 to 1.</param>
/// <param name="Width">Width as a fraction of the touchpad width.</param>
/// <param name="Height">Height as a fraction of the touchpad height.</param>
public sealed record Zone(
    string Id,
    double X,
    double Y,
    [property: JsonPropertyName("w")] double Width,
    [property: JsonPropertyName("h")] double Height);
