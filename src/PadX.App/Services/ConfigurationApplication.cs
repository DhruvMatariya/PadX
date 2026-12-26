using PadX.Core.Configuration;

namespace PadX.App.Services;

internal sealed record ConfigurationApplicationResult(ConfigurationResult Desktop, ReaderSyncResult? Reader)
{
    public string Message => Desktop.Status != ConfigurationStatus.Success
        ? string.Join(" ", Desktop.Diagnostics.Select(item => item.Message).DefaultIfEmpty(Desktop.Status.ToString()))
        : Reader?.State switch
        {
            ReaderSyncState.Acknowledged => "Saved and applied. Reader acknowledged the configuration for new contacts.",
            ReaderSyncState.Failed => $"Saved and applied on the desktop. Reader is not synchronized. {Reader.Detail} Use Retry Sync.",
            _ => "Saved and applied on the desktop. Reader will load this configuration when it starts."
        };
}

/// <summary>Serializes desktop commits and Reader acknowledgements across all editors.</summary>
internal sealed class ConfigurationApplication(IPadXConfigurationManager manager, IReaderProcessManager? reader = null)
{
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private string? savedRevision;
    public string? SavedRevision => Volatile.Read(ref savedRevision);
    public event Action? SavedChanged;

    public async Task<ConfigurationApplicationResult> ApplyAsync(PadXConfiguration draft, PadXConfiguration expected,
        CancellationToken cancellationToken)
    {
        using var token = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
        await operations.WaitAsync(token.Token).ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() => manager.ApplyAndSaveIfCurrentAsync(draft, expected, token.Token), token.Token)
                .ConfigureAwait(false);
            if (result is not { Status: ConfigurationStatus.Success, Configuration: { } applied })
                return new(result, null);

            var revision = ConfigurationRevision.Compute(applied);
            Volatile.Write(ref savedRevision, revision);
            SavedChanged?.Invoke();
            return new(result, await SendAsync(revision, token.Token).ConfigureAwait(false));
        }
        finally { operations.Release(); }
    }

    public async Task<ReaderSyncResult> RetryAsync(CancellationToken cancellationToken)
    {
        using var token = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
        await operations.WaitAsync(token.Token).ConfigureAwait(false);
        try
        {
            return SavedRevision is { } revision
                ? await SendAsync(revision, token.Token).ConfigureAwait(false)
                : new(ReaderSyncState.Offline, "Apply a saved configuration before retrying.");
        }
        finally { operations.Release(); }
    }

    private async Task<ReaderSyncResult> SendAsync(string revision, CancellationToken token)
    {
        try
        {
            return reader is null ? new(ReaderSyncState.Offline, "Reader is offline.")
                : await reader.SynchronizeAsync(revision, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(ReaderSyncState.Failed, "Synchronization was cancelled.");
        }
    }

    public async Task StopAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await operations.WaitAsync().ConfigureAwait(false);
        operations.Release();
    }
}
