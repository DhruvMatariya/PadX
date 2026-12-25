using System.Text.Json.Serialization;

namespace PadX.Core;

/// <summary>The versioned application settings shared by the engine and frontend.</summary>
public sealed record AppConfig(
    int Version,
    bool PauseInFullscreen,
    IReadOnlyList<Zone> Zones,
    IReadOnlyList<Profile> Profiles)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CursorLockSettings? CursorLock { get; init; }
}

public sealed record CursorLockSettings(bool Enabled = true);
