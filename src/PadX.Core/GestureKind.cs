using System.Text.Json.Serialization;

namespace PadX.Core;

/// <summary>A gesture that can be assigned to a zone.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GestureKind>))]
public enum GestureKind
{
    [JsonStringEnumMemberName("tap")]
    Tap,

    [JsonStringEnumMemberName("doubleTap")]
    DoubleTap,

    [JsonStringEnumMemberName("hold")]
    Hold,

    [JsonStringEnumMemberName("slide")]
    Slide
}
