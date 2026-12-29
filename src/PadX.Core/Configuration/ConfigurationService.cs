using System.Text.Json;

namespace PadX.Core.Configuration;

/// <summary>Manages version 2 configuration documents without loading them into the gesture engine.</summary>
public sealed class ConfigurationService(IConfigurationStorage storage, bool createOnMissing = false)
{
    public const int LocalByteLimit = 16 * 1024 * 1024;
    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false, MaxDepth = 32 };
    private static readonly JsonSerializerOptions WriteOptions = new(ConfigurationJson.Options) { WriteIndented = true };
    private readonly IConfigurationStorage storage = storage ?? throw new ArgumentNullException(nameof(storage));

    public PadXConfiguration CreateDefault() => PadXConfiguration.CreateDefault();

    public IReadOnlyList<ConfigurationError> Validate(PadXConfiguration? configuration) =>
        ConfigurationValidator.Validate(configuration);

    public Task<ConfigurationResult> LoadAsync(CancellationToken cancellationToken = default) =>
        WithStoreLockAsync(LoadPrimaryAsync, cancellationToken);

    public Task<ConfigurationResult> SaveAsync(PadXConfiguration configuration,
        CancellationToken cancellationToken = default) => SaveAsync(configuration, null, cancellationToken);

    internal Task<ConfigurationResult> SaveAsync(PadXConfiguration configuration, string? expectedRevision,
        CancellationToken cancellationToken)
    {
        var snapshot = Prepare(configuration, storage.PrimaryPath, cancellationToken);
        return snapshot.Result.Status == ConfigurationStatus.Success
            ? WithStoreLockAsync(token => SavePrimaryAsync(snapshot, expectedRevision, token), cancellationToken)
            : Task.FromResult(snapshot.Result);
    }

    /// <summary>Creates defaults for a fresh or damaged store after preserving any unreadable documents.</summary>
    public Task<ConfigurationResult> InitializeDefaultAsync(CancellationToken cancellationToken = default) =>
        WithStoreLockAsync(InitializePrimaryAsync, cancellationToken);

    /// <summary>Reads a portable document for review without writing to the active store.</summary>
    public async Task<ConfigurationResult> ImportAsync(string filePath, CancellationToken cancellationToken = default) =>
        (await ReadDocumentAsync(filePath, cancellationToken, portable: true).ConfigureAwait(false)).Result;

    /// <summary>Validate a local V2 file without recovery, initialization or writes.</summary>
    public async Task<ConfigurationResult> ReadSavedAsync(string path, CancellationToken cancellationToken) =>
        (await ReadDocumentAsync(path, cancellationToken).ConfigureAwait(false)).Result;

    /// <summary>Writes a new portable document. An existing destination is preserved.</summary>
    public async Task<ConfigurationResult> ExportAsync(PadXConfiguration configuration, string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string destination;
        try
        {
            destination = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return FileFailure(filePath, ex);
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(destination, storage.PrimaryPath, comparison) ||
            string.Equals(destination, storage.BackupPath, comparison))
            return Failure(ConfigurationStatus.Conflict, destination, "$", "Choose a separate export destination.");

        var snapshot = Prepare(configuration, destination, cancellationToken, portable: true);
        if (snapshot.Result.Status != ConfigurationStatus.Success)
            return snapshot.Result;
        return await TryWriteAsync(destination, snapshot.Bytes!, overwrite: false, cancellationToken)
            .ConfigureAwait(false) ?? snapshot.Result;
    }

    private async Task<ConfigurationResult> LoadPrimaryAsync(CancellationToken cancellationToken)
    {
        var primary = await ReadDocumentAsync(storage.PrimaryPath, cancellationToken).ConfigureAwait(false);
        if (!CanRecover(primary.Result.Status))
            return primary.Result;

        var backup = await ReadDocumentAsync(storage.BackupPath, cancellationToken).ConfigureAwait(false);
        if (primary.Result.Status == ConfigurationStatus.NotFound && backup.Result.Status == ConfigurationStatus.NotFound)
        {
            // Only the desktop opts in. Both reads and the create-only write share one lease.
            if (!createOnMissing)
                return primary.Result;
            var fresh = Prepare(CreateDefault(), storage.PrimaryPath, cancellationToken);
            if (fresh.Result.Status != ConfigurationStatus.Success)
                return fresh.Result;
            return await TryWriteAsync(storage.PrimaryPath, fresh.Bytes!, overwrite: false, cancellationToken)
                .ConfigureAwait(false) ?? fresh.Result;
        }
        if (backup.Result.Status != ConfigurationStatus.Success)
            return CanRecover(backup.Result.Status) ? RecoveryUnavailable(primary, backup) :
                new(backup.Result.Status, null, [.. primary.Result.Diagnostics, .. backup.Result.Diagnostics]);

        var diagnostics = new List<ConfigurationDiagnostic>(primary.Result.Diagnostics);
        if (primary.Bytes is { } original)
        {
            var archive = await ArchiveAsync(storage.PrimaryPath, original, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (archive is not null)
                return archive;
        }

        var failure = await TryWriteAsync(storage.PrimaryPath, backup.Bytes!, overwrite: primary.Bytes is not null,
            cancellationToken).ConfigureAwait(false);
        if (failure is not null)
            return failure;

        diagnostics.Add(new(storage.BackupPath, "$", $"Restored the validated backup to '{storage.PrimaryPath}'."));
        return new(ConfigurationStatus.Recovered, backup.Result.Configuration, diagnostics.AsReadOnly());
    }

    private async Task<ConfigurationResult> SavePrimaryAsync(Document snapshot, string? expectedRevision, CancellationToken cancellationToken)
    {
        var primary = await ReadDocumentAsync(storage.PrimaryPath, cancellationToken).ConfigureAwait(false);
        // Compare while holding the same interprocess lease as backup and replacement.
        if (expectedRevision != null && primary.Result.Status is ConfigurationStatus.Success or ConfigurationStatus.NotFound)
        {
            var actual = primary.Result.Configuration is { } current ? ConfigurationRevision.Compute(current) : "";
            if (actual != expectedRevision)
                return Failure(ConfigurationStatus.Conflict, storage.PrimaryPath, "$",
                    "The saved configuration changed outside PadX. Reopen PadX and review the latest settings.");
        }
        if (primary.Result.Status == ConfigurationStatus.Success)
        {
            var backup = await ReadDocumentAsync(storage.BackupPath, cancellationToken).ConfigureAwait(false);
            if (backup.Result.Status is not (ConfigurationStatus.Success or ConfigurationStatus.NotFound))
            {
                if (!CanRecover(backup.Result.Status))
                    return backup.Result;
                var archive = await ArchiveAsync(storage.BackupPath, backup.Bytes!, [], cancellationToken)
                    .ConfigureAwait(false);
                if (archive is not null)
                    return archive;
            }
            var failure = await TryWriteAsync(storage.BackupPath, primary.Bytes!, overwrite: true, cancellationToken)
                .ConfigureAwait(false);
            if (failure is not null)
                return failure;
        }
        else if (primary.Result.Status == ConfigurationStatus.NotFound)
        {
            var backup = await ReadDocumentAsync(storage.BackupPath, cancellationToken).ConfigureAwait(false);
            if (backup.Result.Status != ConfigurationStatus.NotFound)
                return CanRecover(backup.Result.Status) || backup.Result.Status == ConfigurationStatus.Success
                    ? RecoveryUnavailable(primary, backup)
                    : backup.Result;
        }
        else if (CanRecover(primary.Result.Status))
        {
            return new(ConfigurationStatus.RecoveryRequired, null, [.. primary.Result.Diagnostics,
                new(storage.PrimaryPath, "$", "Load the backup or explicitly initialize defaults before saving.")]);
        }
        else
            return primary.Result;

        return await TryWriteAsync(storage.PrimaryPath, snapshot.Bytes!,
            overwrite: primary.Result.Status == ConfigurationStatus.Success, cancellationToken)
            .ConfigureAwait(false) ?? snapshot.Result;
    }

    private async Task<ConfigurationResult> InitializePrimaryAsync(CancellationToken cancellationToken)
    {
        var primary = await ReadDocumentAsync(storage.PrimaryPath, cancellationToken).ConfigureAwait(false);
        if (primary.Result.Status == ConfigurationStatus.Success)
            return Failure(ConfigurationStatus.Conflict, storage.PrimaryPath, "$", "The primary configuration is already valid.");
        if (!CanRecover(primary.Result.Status))
            return primary.Result;

        var backup = await ReadDocumentAsync(storage.BackupPath, cancellationToken).ConfigureAwait(false);
        if (backup.Result.Status == ConfigurationStatus.Success)
            return Failure(ConfigurationStatus.Conflict, storage.BackupPath, "$", "A valid backup exists. Load it to recover the configuration.");
        if (!CanRecover(backup.Result.Status))
            return backup.Result;

        var fresh = Prepare(CreateDefault(), storage.PrimaryPath, cancellationToken);
        if (fresh.Result.Status != ConfigurationStatus.Success)
            return fresh.Result;

        var diagnostics = new List<ConfigurationDiagnostic>();
        if (primary.Bytes is { } originalPrimary)
        {
            var failure = await ArchiveAsync(storage.PrimaryPath, originalPrimary, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (failure is not null)
                return failure;
        }
        if (backup.Bytes is { } originalBackup)
        {
            var failure = await ArchiveAsync(storage.BackupPath, originalBackup, diagnostics, cancellationToken)
                .ConfigureAwait(false);
            if (failure is not null)
                return failure;
        }

        return await TryWriteAsync(storage.PrimaryPath, fresh.Bytes!, overwrite: primary.Bytes is not null,
            cancellationToken).ConfigureAwait(false) ??
            new(ConfigurationStatus.Success, fresh.Result.Configuration, diagnostics.AsReadOnly());
    }

    private async Task<ConfigurationResult?> ArchiveAsync(string source, byte[] bytes,
        List<ConfigurationDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        // Use the primary's directory and prefix so an interrupted archive uses the same cleanup policy.
        var origin = string.Equals(source, storage.PrimaryPath, StringComparison.Ordinal) ? "primary" : "backup";
        var suffix = origin == "backup"
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            : Guid.NewGuid().ToString("N");
        var archive = $"{storage.PrimaryPath}.invalid-{origin}-{suffix}.json";
        // Explicit initialization can leave the same damaged backup until the next rotation.
        if (origin == "backup")
        {
            try
            {
                var saved = await storage.ReadAsync(archive, cancellationToken).ConfigureAwait(false);
                if (saved.AsSpan().SequenceEqual(bytes))
                {
                    diagnostics.Add(new(archive, "$", $"Original contents from '{source}' already preserved."));
                    return null;
                }
                archive = $"{storage.PrimaryPath}.invalid-backup-{Guid.NewGuid():N}.json";
            }
            catch (FileNotFoundException) { } // First preservation of these bytes.
        }
        var failure = await TryWriteAsync(archive, bytes, overwrite: false, cancellationToken).ConfigureAwait(false);
        if (failure is null)
            diagnostics.Add(new(archive, "$", $"Preserved original contents from '{source}'."));
        return failure;
    }

    private async Task<Document> ReadDocumentAsync(string path, CancellationToken cancellationToken, bool portable = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var bytes = portable
                ? await storage.ReadPortableAsync(path, PortableConfiguration.MaxBytes, cancellationToken).ConfigureAwait(false)
                : await storage.ReadAsync(path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new(Parse(path, bytes, portable), bytes);
        }
        catch (InvalidDataException ex)
        {
            // A rejected read has no bytes to archive. Never replace that file during recovery.
            return new(Failure(portable ? ConfigurationStatus.InvalidConfiguration : ConfigurationStatus.IoFailure,
                path, "$", ex.Message));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(Failure(ConfigurationStatus.NotFound, path, "$", "The configuration file was not found."));
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return new(FileFailure(path, ex));
        }
    }

    private async Task<ConfigurationResult?> TryWriteAsync(string path, byte[] bytes, bool overwrite,
        CancellationToken cancellationToken)
    {
        try
        {
            await storage.WriteAtomicallyAsync(path, bytes, overwrite, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return FileFailure(path, ex);
        }
    }

    private async Task<ConfigurationResult> WithStoreLockAsync(
        Func<CancellationToken, Task<ConfigurationResult>> operation, CancellationToken cancellationToken)
    {
        try
        {
            using var transaction = await storage.AcquireAsync(cancellationToken).ConfigureAwait(false);
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return FileFailure(storage.PrimaryPath, ex);
        }
    }

    private Document Prepare(PadXConfiguration configuration, string path, CancellationToken cancellationToken, bool portable = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = Validate(configuration);
        if (validation.Count > 0)
            return new(InvalidConfiguration(path, validation));

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(configuration, WriteOptions);
            cancellationToken.ThrowIfCancellationRequested();
            // Validate the serialized snapshot as well, since callers may supply mutable collections.
            return new(Parse(path, bytes, portable), bytes);
        }
        catch (InvalidOperationException ex)
        {
            return new(Failure(ConfigurationStatus.InvalidConfiguration, path, "$", ex.Message));
        }
    }

    internal static ConfigurationResult Parse(string path, ReadOnlyMemory<byte> bytes, bool portable = false)
    {
        try
        {
            if (bytes.Length > LocalByteLimit)
                return Failure(ConfigurationStatus.IoFailure, path, "$", "Local configuration exceeds 16 MiB.");
            // Windows editors may add a UTF-8 BOM. Archives preserve the original bytes.
            if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
                bytes = bytes[3..];
            var computed = !portable && ConfigurationJson.HasComputedFields(bytes.Span);
            using var document = JsonDocument.Parse(bytes, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Failure(ConfigurationStatus.InvalidConfiguration, path, "$", "Expected a configuration object.");
            if (!root.TryGetProperty("schemaVersion", out var version))
            {
                if (root.TryGetProperty("version", out _))
                    return Failure(ConfigurationStatus.UnsupportedSchemaVersion, path, "$.version",
                        "This is the legacy format. Use the version 1 live reader or supply a version 2 configuration.");
                return Failure(ConfigurationStatus.InvalidConfiguration, path, "$.schemaVersion", "A schema version is required.");
            }
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number))
                return Failure(ConfigurationStatus.InvalidConfiguration, path, "$.schemaVersion", "Use an integer schema version.");
            if (number != PadXConfiguration.CurrentSchemaVersion)
                return Failure(ConfigurationStatus.UnsupportedSchemaVersion, path, "$.schemaVersion",
                    $"Schema version {number} is unsupported. Use PadX with support for that version or supply schema version {PadXConfiguration.CurrentSchemaVersion}.");

            if (computed)
                return Failure(ConfigurationStatus.InvalidConfiguration, path, "$", "Remove computed properties from the configuration.");
            if (portable && PortableConfiguration.Check(root, bytes.Length) is { } issue)
                return Failure(ConfigurationStatus.InvalidConfiguration, path, "$", issue);
            var configuration = root.Deserialize<PadXConfiguration>(ConfigurationJson.Options);
            var errors = ConfigurationValidator.Validate(configuration);
            return errors.Count == 0 ? new(ConfigurationStatus.Success, configuration, []) :
                InvalidConfiguration(path, errors);
        }
        catch (InvalidDataException ex)
        {
            return Failure(ConfigurationStatus.IoFailure, path, "$", ex.Message);
        }
        catch (InvalidOperationException)
        {
            return Failure(ConfigurationStatus.InvalidJson, path, "$", "Invalid text or JSON value in the configuration.");
        }
        catch (JsonException ex)
        {
            return Failure(ConfigurationStatus.InvalidJson, path, ex.Path ?? "$", ex.Message);
        }
    }

    private ConfigurationResult RecoveryUnavailable(Document primary, Document backup)
    {
        var diagnostic = backup.Result.Status == ConfigurationStatus.Success
            ? "A valid backup is available. Load it to recover the store before saving."
            : "No usable configuration was loaded. Review the file diagnostics before initializing defaults.";
        return new(ConfigurationStatus.RecoveryRequired, null,
            [.. primary.Result.Diagnostics, .. backup.Result.Diagnostics, new(storage.PrimaryPath, "$", diagnostic)]);
    }

    private static bool CanRecover(ConfigurationStatus status) => status is ConfigurationStatus.NotFound
        or ConfigurationStatus.InvalidJson or ConfigurationStatus.InvalidConfiguration;

    private static bool IsFileError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static ConfigurationResult FileFailure(string path, Exception exception) =>
        Failure(exception switch
        {
            ConfigurationStorageBusyException => ConfigurationStatus.Busy,
            UnauthorizedAccessException => ConfigurationStatus.AccessDenied,
            _ => ConfigurationStatus.IoFailure
        }, path, "$", exception is UnauthorizedAccessException
            ? $"Check read/write permissions for '{path}'. {exception.Message}" : exception.Message);

    private static ConfigurationResult InvalidConfiguration(string path, IReadOnlyList<ConfigurationError> errors) =>
        new(ConfigurationStatus.InvalidConfiguration, null,
            errors.Select(error => new ConfigurationDiagnostic(path, error.Path, error.Message)).ToArray());

    private static ConfigurationResult Failure(ConfigurationStatus status, string path, string jsonPath, string message) =>
        new(status, null, [new(path, jsonPath, message)]);

    private sealed record Document(ConfigurationResult Result, byte[]? Bytes = null);
}
