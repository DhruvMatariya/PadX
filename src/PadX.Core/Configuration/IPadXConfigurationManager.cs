namespace PadX.Core.Configuration;

/// <summary>Edits and persists the version 2 configuration of a live PadX engine.</summary>
public interface IPadXConfigurationManager
{
    /// <summary>
    /// Reports a successful runtime update and its immutable snapshot. Callbacks run on the
    /// publishing thread and can overlap when updates are concurrent.
    /// </summary>
    event EventHandler<PadXConfiguration>? ConfigurationChanged;

    /// <summary>Returns the immutable configuration that will be used on the next landing.</summary>
    PadXConfiguration GetCurrent();

    /// <summary>Checks a draft and returns diagnostics keyed by JSON path.</summary>
    IReadOnlyList<ConfigurationError> Validate(PadXConfiguration? configuration);

    /// <summary>Validates and applies a draft in memory. Keep the draft stable until this call returns.</summary>
    ConfigurationResult Apply(PadXConfiguration? configuration);

    /// <summary>Applies a draft only if the snapshot returned by GetCurrent is still active.</summary>
    ConfigurationResult ApplyIfCurrent(PadXConfiguration? configuration, PadXConfiguration expected);

    /// <summary>Persists and applies a validated draft if the expected snapshot is still current.</summary>
    Task<ConfigurationResult> ApplyAndSaveIfCurrentAsync(PadXConfiguration configuration,
        PadXConfiguration expected, CancellationToken cancellationToken = default);

    /// <summary>Saves a snapshot of the current runtime configuration to the active store.</summary>
    Task<ConfigurationResult> SaveAsync(CancellationToken cancellationToken = default);

    /// <summary>Persists the expected snapshot only if it is still current when the save begins.</summary>
    Task<ConfigurationResult> SaveIfCurrentAsync(PadXConfiguration expected, CancellationToken cancellationToken = default);

    /// <summary>Loads the active store and applies it if no runtime change superseded the reload.</summary>
    Task<ConfigurationResult> ReloadAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads and validates a selected file for review before a separate Apply call.</summary>
    Task<ConfigurationResult> ImportAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>Exports the current runtime snapshot to a new file at the selected path.</summary>
    Task<ConfigurationResult> ExportAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>Applies built-in defaults in memory. Saving is a separate operation.</summary>
    ConfigurationResult RestoreDefaults();
}
