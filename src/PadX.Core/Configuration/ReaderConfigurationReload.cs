namespace PadX.Core.Configuration;

/// <summary>Checks the saved primary against a requested revision before activating it, without recovering another revision.</summary>
public static class ReaderConfigurationReload
{
    public static async Task<(string Code, PadXConfiguration? Snapshot)> ActivateAsync(ConfigurationService service,
        string primaryPath, string expectedRevision,
        PadXEngine engine, CancellationToken cancellationToken = default)
    {
        var loaded = await service.ReadSavedAsync(primaryPath, cancellationToken).ConfigureAwait(false);
        if (loaded is not { Status: ConfigurationStatus.Success, Configuration: { } snapshot })
            return ("INVALID", null);
        if (!string.Equals(expectedRevision, ConfigurationRevision.Compute(snapshot), StringComparison.Ordinal))
            return ("MISMATCH", null);
        cancellationToken.ThrowIfCancellationRequested();
        engine.ApplyConfiguration(snapshot);
        return ("OK", snapshot);
    }
}
