namespace PadX.Core.Configuration;

public enum ConfigurationStatus
{
    Success,
    Recovered,
    NotFound,
    InvalidJson,
    InvalidConfiguration,
    UnsupportedSchemaVersion,
    RecoveryRequired,
    Conflict,
    AccessDenied,
    Busy,
    IoFailure
}

public sealed record ConfigurationDiagnostic(string FilePath, string JsonPath, string Message);

public sealed record ConfigurationResult(
    ConfigurationStatus Status,
    PadXConfiguration? Configuration,
    IReadOnlyList<ConfigurationDiagnostic> Diagnostics);
