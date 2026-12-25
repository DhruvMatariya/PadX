using System.Diagnostics;

namespace PadX.Core.Configuration;

/// <summary>Connects configuration persistence to the live version 2 gesture engine.</summary>
public sealed class PadXConfigurationManager : IPadXConfigurationManager
{
    private readonly ConfigurationService service;
    private readonly PadXEngine engine;
    private readonly SemaphoreSlim storeOperations = new(1, 1);

    public PadXConfigurationManager(ConfigurationService service, PadXEngine engine)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _ = engine.GetVersion2Configuration();
    }

    public event EventHandler<PadXConfiguration>? ConfigurationChanged;

    public PadXConfiguration GetCurrent() => engine.GetVersion2Configuration();

    public IReadOnlyList<ConfigurationError> Validate(PadXConfiguration? configuration) =>
        service.Validate(configuration);

    public ConfigurationResult Apply(PadXConfiguration? configuration)
    {
        var errors = Validate(configuration);
        if (errors.Count > 0)
            return new(
                configuration is not null && configuration.SchemaVersion != PadXConfiguration.CurrentSchemaVersion
                    ? ConfigurationStatus.UnsupportedSchemaVersion : ConfigurationStatus.InvalidConfiguration,
                null, errors.Select(error => new ConfigurationDiagnostic("", error.Path, error.Message)).ToArray());

        var result = engine.ApplyManagedConfiguration(configuration!, expected: null);
        Publish(result);
        return result;
    }

    public async Task<ConfigurationResult> SaveAsync(CancellationToken cancellationToken = default)
    {
        await storeOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await service.SaveAsync(GetCurrent(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            storeOperations.Release();
        }
    }

    public async Task<ConfigurationResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        var expected = GetCurrent();
        await storeOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        ConfigurationResult result;
        try
        {
            var loaded = await service.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (loaded.Status is not (ConfigurationStatus.Success or ConfigurationStatus.Recovered) ||
                loaded.Configuration is not { } configuration)
                return loaded;

            cancellationToken.ThrowIfCancellationRequested();
            var applied = engine.ApplyManagedConfiguration(configuration, expected);
            result = applied.Status == ConfigurationStatus.Success
                ? loaded with { Configuration = applied.Configuration }
                : applied with { Diagnostics = [.. loaded.Diagnostics, .. applied.Diagnostics] };
        }
        finally
        {
            storeOperations.Release();
        }
        Publish(result);
        return result;
    }

    public Task<ConfigurationResult> ImportAsync(string filePath, CancellationToken cancellationToken = default) =>
        service.ImportAsync(filePath, cancellationToken);

    public Task<ConfigurationResult> ExportAsync(string filePath, CancellationToken cancellationToken = default) =>
        service.ExportAsync(GetCurrent(), filePath, cancellationToken);

    public ConfigurationResult RestoreDefaults() => Apply(service.CreateDefault());

    private void Publish(ConfigurationResult result)
    {
        if (result.Configuration is not { } configuration || ConfigurationChanged is not { } handlers)
            return;

        foreach (EventHandler<PadXConfiguration> handler in handlers.GetInvocationList())
        {
            try { handler(this, configuration); }
            catch (Exception ex)
            {
                Trace.TraceError("A PadX configuration change subscriber failed: {0}", ex);
            }
        }
    }
}
