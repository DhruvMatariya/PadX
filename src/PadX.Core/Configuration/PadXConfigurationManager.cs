using System.Diagnostics;

namespace PadX.Core.Configuration;

/// <summary>Connects configuration persistence to the live version 2 gesture engine.</summary>
public sealed class PadXConfigurationManager : IPadXConfigurationManager
{
    private readonly ConfigurationService service;
    private readonly PadXEngine engine;
    private readonly SemaphoreSlim storeOperations = new(1, 1);
    private readonly object applyGate = new();
    private bool savingDraft;
    // Accessed under storeOperations. Null means never observed, empty means no saved file.
    private string? savedRevision;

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

        ConfigurationResult result;
        lock (applyGate)
        {
            if (savingDraft)
                return new(ConfigurationStatus.Busy, null, [new("", "$", "A configuration draft is being saved.")]);
            result = engine.ApplyManagedConfiguration(configuration!, expected);
        }
        Publish(result);
        return result;
    }

    public async Task<ConfigurationResult> ApplyAndSaveIfCurrentAsync(PadXConfiguration configuration,
        PadXConfiguration expected, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        await storeOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        ConfigurationResult applied;
        try
        {
            lock (applyGate)
            {
                if (engine.IsShuttingDown)
                    return new(ConfigurationStatus.Conflict, null, [new("", "$", "The gesture engine has shut down.")]);
                if (!ReferenceEquals(expected, GetCurrent()))
                    return new(ConfigurationStatus.Conflict, null,
                        [new("", "$", "The active configuration changed. Review the latest settings before applying.")]);
                savingDraft = true;
            }

            var saved = await service.SaveAsync(configuration, savedRevision, cancellationToken).ConfigureAwait(false);
            if (saved is not { Status: ConfigurationStatus.Success, Configuration: { } persisted })
                return saved;

            savedRevision = ConfigurationRevision.Compute(persisted);
            // Once the atomic write commits, complete desktop activation even if cancellation was requested.
            applied = engine.ApplyManagedConfiguration(persisted, expected);
            if (applied.Status != ConfigurationStatus.Success)
                return applied with { Diagnostics = [new("", "$", "Settings were saved but could not be activated on the desktop."),
                    .. applied.Diagnostics] };
        }
        finally
        {
            lock (applyGate)
                savingDraft = false;
            storeOperations.Release();
        }
        Publish(applied);
        return applied;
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
            var saved = await service.SaveAsync(snapshot, expected == null ? null : savedRevision, cancellationToken)
                .ConfigureAwait(false);
            if (saved is { Status: ConfigurationStatus.Success, Configuration: { } persisted })
                savedRevision = ConfigurationRevision.Compute(persisted);
            return saved;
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
            if (loaded.Status == ConfigurationStatus.NotFound)
                savedRevision = "";
            if (loaded.Status is not (ConfigurationStatus.Success or ConfigurationStatus.Recovered) ||
                loaded.Configuration is not { } configuration)
                return loaded;

            cancellationToken.ThrowIfCancellationRequested();
            var applied = engine.ApplyManagedConfiguration(configuration, expected);
            if (applied.Status == ConfigurationStatus.Success)
                savedRevision = ConfigurationRevision.Compute(configuration);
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
