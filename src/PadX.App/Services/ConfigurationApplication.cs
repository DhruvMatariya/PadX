using PadX.Core.Configuration;

namespace PadX.App.Services;

internal sealed record ConfigurationApplicationResult(ConfigurationResult Desktop, ReaderSyncResult? Reader)
{
    public string Message => Desktop.Status != ConfigurationStatus.Success
        ? string.Join(" ", Desktop.Diagnostics.Select(item => item.Message).DefaultIfEmpty(Desktop.Status.ToString()))
        : Reader?.State switch
        {
            ReaderSyncState.Acknowledged => "Saved and applied. Reader acknowledged the configuration for new contacts.",
            ReaderSyncState.Failed => $"Saved. Reader was not synchronized on the first attempt. {Reader.Detail}",
            _ => "Saved and applied on the desktop. Reader will load this configuration when it starts."
        };
}

/// <summary>Serializes desktop commits and Reader acknowledgements across all editors.</summary>
internal sealed class ConfigurationApplication(IPadXConfigurationManager manager, IReaderProcessManager? reader = null)
{
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private string? savedRevision;
    private int generation;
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
            int current = ++generation;
            var sync = await SendAsync(revision, token.Token).ConfigureAwait(false);
            if (sync.State == ReaderSyncState.Failed)
                _ = RetryInBackgroundAsync(current, revision, stopping.Token);
            return new(result, sync);
        }
        finally { operations.Release(); }
    }

    private async Task RetryInBackgroundAsync(int current, string revision, CancellationToken token)
    {
        try
        {
            int seconds = 1;
            for (int attempt = 0; attempt < 5 && !token.IsCancellationRequested; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
                await operations.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (generation != current || reader?.Status.State != ReaderState.Running ||
                        reader.Status.LoadedRevision == revision)
                        return;
                    var result = await SendAsync(revision, token).ConfigureAwait(false);
                    if (result.State != ReaderSyncState.Failed)
                        return;
                }
                finally { operations.Release(); }
                seconds = Math.Min(seconds * 2, 30);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { System.Diagnostics.Trace.TraceWarning("Configuration sync interrupted. Restart Reader."); }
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
        catch (Exception)
        {
            return new(ReaderSyncState.Failed, "Reader synchronization unavailable. Restart Reader to load saved settings.");
        }
    }

    public async Task StopAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await operations.WaitAsync().ConfigureAwait(false);
        operations.Release();
    }
}
