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

    public ConfigurationResult Apply(PadXConfiguration? configuration) => ApplyCore(configuration, expected: null);

    public ConfigurationResult ApplyIfCurrent(PadXConfiguration? configuration, PadXConfiguration expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return ApplyCore(configuration, expected);
    }

    private ConfigurationResult ApplyCore(PadXConfiguration? configuration, PadXConfiguration? expected)
    {
        var errors = Validate(configuration);
        if (errors.Count > 0)
            return new(
                configuration is not null && configuration.SchemaVersion != PadXConfiguration.CurrentSchemaVersion
                    ? ConfigurationStatus.UnsupportedSchemaVersion : ConfigurationStatus.InvalidConfiguration,
                null, errors.Select(error => new ConfigurationDiagnostic("", error.Path, error.Message)).ToArray());

        var result = engine.ApplyManagedConfiguration(configuration!, expected);
        Publish(result);
        return result;
    }

    public Task<ConfigurationResult> SaveAsync(CancellationToken cancellationToken = default) =>
        SaveCoreAsync(expected: null, cancellationToken);

    public Task<ConfigurationResult> SaveIfCurrentAsync(PadXConfiguration expected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return SaveCoreAsync(expected, cancellationToken);
    }

    private async Task<ConfigurationResult> SaveCoreAsync(PadXConfiguration? expected, CancellationToken cancellationToken)
    {
        await storeOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = GetCurrent();
            if (expected is not null && !ReferenceEquals(expected, snapshot))
                return new(ConfigurationStatus.Conflict, null,
                    [new("", "$", "The applied configuration changed before the save began.")]);
            return await service.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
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
