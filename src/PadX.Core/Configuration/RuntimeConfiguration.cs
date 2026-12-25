namespace PadX.Core.Configuration;

/// <summary>Startup selection for callers that use version 2. A fallback stays in memory.</summary>
public sealed record RuntimeConfiguration(PadXConfiguration Configuration, ConfigurationResult StoreResult)
{
    public static async Task<RuntimeConfiguration> LoadAsync(ConfigurationService service,
        CancellationToken cancellationToken = default)
    {
        var loaded = await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        var configuration = loaded.Status is ConfigurationStatus.Success or ConfigurationStatus.Recovered
            ? loaded.Configuration : null;
        return new(configuration ?? service.CreateDefault(), loaded);
    }
}
