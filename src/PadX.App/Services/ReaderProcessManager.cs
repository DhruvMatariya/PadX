namespace PadX.App.Services;

internal enum ReaderState { Stopped, Starting, Running, Restarting, Failed, ShuttingDown }
internal enum ReaderSyncState { Acknowledged, Offline, Failed }
internal sealed record ReaderSyncResult(ReaderSyncState State, string Detail);

internal sealed record ReaderStatus(ReaderState State, string Detail, int? ExitCode = null)
{
    public string? LoadedRevision { get; init; }
    public string? PauseReason { get; init; }
    public string Label => State == ReaderState.ShuttingDown ? "Shutting down" : State.ToString();
}

internal interface IReaderRuntimeInfo
{
    string? LoadedRevision { get; }
    string? PauseReason { get; }
    event Action? RuntimeChanged;
}

internal interface IReaderProcessManager
{
    ReaderStatus Status { get; }
    event EventHandler<ReaderStatus>? StatusChanged;
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync();
    Task RestartAsync(CancellationToken cancellationToken = default);
    Task<ReaderSyncResult> SynchronizeAsync(string revision, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ReaderSyncResult(ReaderSyncState.Offline, "Reader will load saved settings at startup."));
}

internal interface IReaderConfigurationChannel
{
    Task<string> ReloadAsync(string revision, CancellationToken cancellationToken);
}

internal interface IReaderChild : IDisposable
{
    Task Ready { get; }
    Task<int> Exit { get; }
    string? LastError { get; }
    void RequestStop();
    void Kill();
}

internal sealed class ReaderProcessManager(
    Func<string?> locate, Func<string, IReaderChild> launch, TimeSpan startupLimit, TimeSpan shutdownLimit)
    : IReaderProcessManager, IAsyncDisposable
{
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private IReaderChild? owned;
    private bool disposed;
    private ReaderStatus status = new(ReaderState.Stopped, "Reader is stopped.");

    public ReaderStatus Status => Volatile.Read(ref status);
    public event EventHandler<ReaderStatus>? StatusChanged;

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(() => owned is null ? StartCoreAsync(ReaderState.Starting, cancellationToken) : Task.CompletedTask);

    public Task StopAsync() => RunExclusiveAsync(async () =>
    {
        if (owned is not null)
        {
            Publish(new(ReaderState.ShuttingDown, "Stopping Reader…"));
            await StopOwnedAsync().ConfigureAwait(false);
        }
        Publish(new(ReaderState.Stopped, "Reader is stopped."));
    });

    public Task RestartAsync(CancellationToken cancellationToken = default) => RunExclusiveAsync(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        Publish(new(ReaderState.Restarting, "Restarting Reader with saved configuration…"));
        if (owned is not null)
            await StopOwnedAsync().ConfigureAwait(false);
        await StartCoreAsync(ReaderState.Restarting, cancellationToken).ConfigureAwait(false);
    });

    public async Task<ReaderSyncResult> SynchronizeAsync(string revision, CancellationToken cancellationToken = default)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (disposed || owned is not { } child || child.Exit.IsCompleted || Status.State != ReaderState.Running)
                return new(ReaderSyncState.Offline, "The desktop-owned Reader will load saved settings at startup.");
            if (Status.LoadedRevision == revision)
                return new(ReaderSyncState.Acknowledged, "Reader acknowledged the saved revision.");
            if (child is not IReaderConfigurationChannel channel)
                return new(ReaderSyncState.Failed, "This Reader does not support live configuration sync.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var code = await channel.ReloadAsync(revision, timeout.Token).ConfigureAwait(false);
                if (child.Exit.IsCompleted)
                    return new(ReaderSyncState.Failed, "Reader exited during synchronization.");
                if (code == "OK" && (child as IReaderRuntimeInfo)?.LoadedRevision == revision)
                {
                    Publish(RunningStatus(child));
                    return new(ReaderSyncState.Acknowledged, "Reader acknowledged the saved revision.");
                }
                return new(ReaderSyncState.Failed, code == "MISMATCH"
                    ? "The file on disk no longer matches the requested revision." : "Reader rejected the saved configuration.");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return new(ReaderSyncState.Failed, "Reader acknowledgement timed out or synchronization was cancelled.");
            }
            catch (Exception error)
            {
                return new(ReaderSyncState.Failed, $"Reader synchronization failed: {error.Message}");
            }
        }
        finally { operations.Release(); }
    }

    public static string? Locate(string appDirectory, Func<string, bool> exists)
    {
        var executable = Path.Combine(appDirectory, "reader", "PadX.Reader.exe");
        return exists(executable) ? executable : null;
    }

    private async Task RunExclusiveAsync(Func<Task> operation)
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!disposed)
                await Task.Run(operation).ConfigureAwait(false);
        }
        catch (Exception error) { Publish(new(ReaderState.Failed, error.Message)); }
        finally { operations.Release(); }
    }

    private async Task StartCoreAsync(ReaderState state, CancellationToken token)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = stopping.Token;
        Publish(new(state, "Waiting for Windows Raw Input registration…"));
        try
        {
            token.ThrowIfCancellationRequested();
            var path = locate();
            if (path is null)
            {
                Publish(new(ReaderState.Failed, "Reader executable is missing. Expected reader/PadX.Reader.exe beside PadX.App."));
                return;
            }

            var child = owned = launch(path);
            if (child is IReaderRuntimeInfo runtime)
                runtime.RuntimeChanged += OnRuntimeChanged;
            await Task.WhenAny(child.Ready, child.Exit).WaitAsync(startupLimit, token).ConfigureAwait(false);
            if (child.Exit.IsCompleted)
            {
                var code = await child.Exit.ConfigureAwait(false);
                var reason = child.LastError ?? "Reader exited before registering input.";
                CloseChild(child);
                Publish(new(ReaderState.Failed, reason, code));
                return;
            }
            await child.Ready.ConfigureAwait(false);
            Publish(RunningStatus(child));
            _ = ObserveExitAsync(child);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await StopOwnedAsync().ConfigureAwait(false);
            Publish(new(ReaderState.Stopped, "Reader startup cancelled."));
        }
        catch (Exception error)
        {
            var detail = owned?.LastError;
            await StopOwnedAsync().ConfigureAwait(false);
            Publish(new(ReaderState.Failed, error is TimeoutException
                ? detail ?? "Reader did not confirm Raw Input registration before the startup timeout."
                : detail ?? error.Message));
        }
    }

    private void OnRuntimeChanged() => _ = RunExclusiveAsync(() =>
    {
        if (owned is { } child && !child.Exit.IsCompleted && Status.State == ReaderState.Running)
            Publish(RunningStatus(child));
        return Task.CompletedTask;
    });

    private static ReaderStatus RunningStatus(IReaderChild child) =>
        new(ReaderState.Running, "Windows Raw Input registered. Touchpad hardware status is unverified.")
        {
            LoadedRevision = (child as IReaderRuntimeInfo)?.LoadedRevision,
            PauseReason = (child as IReaderRuntimeInfo)?.PauseReason
        };

    private async Task ObserveExitAsync(IReaderChild child)
    {
        int? code = null;
        string? error = null;
        try { code = await child.Exit.ConfigureAwait(false); }
        catch (Exception ex) { error = ex.Message; }
        await RunExclusiveAsync(() =>
        {
            if (ReferenceEquals(owned, child))
            {
                var detail = child.LastError ?? error ?? "Reader exited unexpectedly.";
                CloseChild(child);
                Publish(new(ReaderState.Failed, detail, code));
            }
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    private async Task StopOwnedAsync()
    {
        if (owned is not { } child)
            return;
        try
        {
            if (!child.Exit.IsCompleted)
            {
                try { child.RequestStop(); }
                catch (IOException) { }
                try { await child.Exit.WaitAsync(shutdownLimit).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    child.Kill();
                    await child.Exit.WaitAsync(shutdownLimit).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (child.Exit.IsCompleted)
                CloseChild(child);
        }
    }

    private void CloseChild(IReaderChild child)
    {
        owned = null;
        if (child is IReaderRuntimeInfo runtime)
            runtime.RuntimeChanged -= OnRuntimeChanged;
        child.Dispose();
    }

    private void Publish(ReaderStatus next)
    {
        Volatile.Write(ref status, next);
        foreach (EventHandler<ReaderStatus> subscriber in StatusChanged?.GetInvocationList() ?? [])
        {
            try { subscriber(this, next); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError(error.ToString()); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
                return;
            disposed = true;
            StatusChanged = null;
            await StopOwnedAsync().ConfigureAwait(false);
            Publish(new(ReaderState.Stopped, "Reader is stopped."));
        }
        finally { operations.Release(); }
    }
}
