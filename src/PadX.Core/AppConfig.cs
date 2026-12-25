namespace PadX.Core;

/// <summary>The versioned application settings shared by the engine and frontend.</summary>
public sealed record AppConfig(
    int Version,
    bool PauseInFullscreen,
    IReadOnlyList<Zone> Zones,
    IReadOnlyList<Profile> Profiles);
