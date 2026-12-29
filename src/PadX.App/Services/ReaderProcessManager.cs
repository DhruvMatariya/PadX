namespace PadX.App.Services;

internal enum ReaderState { Stopped, Starting, Running, Restarting, Failed, ShuttingDown }
internal enum ReaderSyncState { Acknowledged, Offline, Failed }
internal sealed record ReaderSyncResult(ReaderSyncState State, string Detail);

internal sealed record ReaderStatus(ReaderState State, string Detail, int? ExitCode = null)
{
    public bool ManuallyPaused { get; init; }
    public bool PracticeMode { get; init; }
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

internal interface IReaderPauseChannel
{
    bool ManuallyPaused { get; }
    bool PracticeMode { get; }
    Task SetPausedAsync(bool paused, CancellationToken token);
}

internal interface IReaderProcessManager
{
    ReaderStatus Status { get; }
    event EventHandler<ReaderStatus>? StatusChanged;
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync();
    Task SetPausedAsync(bool paused) => throw new NotSupportedException();
    void BeginShutdown() { }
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
    Func<string?> locate, Func<string, bool, IReaderChild> launch, TimeSpan startupLimit, TimeSpan shutdownLimit,
    Func<bool>? recover = null, ReaderDiagnosticBuffer? diagnostics = null, TimeProvider? clock = null)
    : IReaderProcessManager, IAsyncDisposable
{
    public ReaderProcessManager(Func<string?> locate, Func<string, IReaderChild> launch,
        TimeSpan startupLimit, TimeSpan shutdownLimit)
        : this(locate, (path, _) => launch(path), startupLimit, shutdownLimit) { }

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private long readyAt;
    private int attempts;
    private bool paused;
    private CancellationTokenSource? retry;
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private IReaderChild? owned;
    private bool disposed;
    private ReaderStatus status = new(ReaderState.Stopped, "Reader is stopped.");

    public ReaderStatus Status => Volatile.Read(ref status);
    public event EventHandler<ReaderStatus>? StatusChanged;

    public Task StartAsync(CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(() =>
        {
            CancelRetry();
            return owned is null ? StartCoreAsync(ReaderState.Starting, cancellationToken) : Task.CompletedTask;
        });

    private readonly object shutdownGate = new();
    private Task? shutdown;

    public void BeginShutdown()
    {
        lock (shutdownGate)
        {
            lifetime.Cancel();
            shutdown ??= Task.Run(ShutdownAsync);
        }
    }

    public Task SetPausedAsync(bool value) => RunExclusiveAsync(async () =>
    {
        if (owned is not IReaderPauseChannel channel || Status.State != ReaderState.Running)
            return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await channel.SetPausedAsync(value, timeout.Token).ConfigureAwait(false);
            Publish(RunningStatus(owned));
        }
        catch (Exception error)
        {
            string detail = "Reader did not confirm pause state. " + error.Message;
            diagnostics?.Append("desktop", detail);
            Publish(Status with { Detail = detail });
        }
    });

    public Task StopAsync() => RunExclusiveAsync(async () =>
    {
        CancelRetry();
        if (owned is not null)
        {
            Publish(new(ReaderState.ShuttingDown, "Stopping Reader…"));
            await StopOwnedAsync().ConfigureAwait(false);
        }
        Publish(new(ReaderState.Stopped, "Reader is stopped."));
    });

    public Task RestartAsync(CancellationToken cancellationToken = default) => RunExclusiveAsync(async () =>
    {
        CancelRetry();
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
            if (disposed || lifetime.IsCancellationRequested || owned is not { } child || child.Exit.IsCompleted || Status.State != ReaderState.Running)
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
            if (!disposed && !lifetime.IsCancellationRequested)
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

            token.ThrowIfCancellationRequested();
            var child = owned = launch(path, paused);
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
            readyAt = time.GetTimestamp();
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
            ManuallyPaused = (child as IReaderPauseChannel)?.ManuallyPaused == true,
            PracticeMode = (child as IReaderPauseChannel)?.PracticeMode == true,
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
                if (time.GetElapsedTime(readyAt) >= TimeSpan.FromMinutes(1))
                    attempts = 0;
                ScheduleRecovery(new(ReaderState.Failed, detail, code));
            }
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    // Called under operations. Never hold the semaphore during the backoff.
    private void CancelRetry()
    {
        attempts = 0;
        retry?.Cancel();
        retry = null;
    }

    private void ScheduleRecovery(ReaderStatus failure)
    {
        if (lifetime.IsCancellationRequested)
            return;
        diagnostics?.Append("desktop", $"Reader failed (exit {failure.ExitCode}). {failure.Detail}");
        if (recover?.Invoke() != true)
        {
            Publish(failure);
            return;
        }
        if (attempts >= 3)
        {
            Publish(failure with { Detail = "Recovery stopped after three retries. Restart Reader manually. " + failure.Detail });
            return;
        }
        var delay = TimeSpan.FromSeconds(1 << attempts++);
        var next = failure with { Detail = $"Recovery {attempts}/3 in {delay.TotalSeconds}s. {failure.Detail}" };
        diagnostics?.Append("desktop", next.Detail);
        Publish(next);
        retry = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _ = RecoverAsync(retry, delay, failure);
    }

    private async Task RecoverAsync(CancellationTokenSource pending, TimeSpan delay, ReaderStatus failure)
    {
        try
        {
            await Task.Delay(delay, time, pending.Token).ConfigureAwait(false);
            await RunExclusiveAsync(async () =>
            {
                if (retry != pending || pending.IsCancellationRequested || owned != null)
                    return;
                retry = null;
                if (recover?.Invoke() != true)
                {
                    Publish(failure);
                    return;
                }
                await StartCoreAsync(ReaderState.Restarting, pending.Token).ConfigureAwait(false);
                if (Status.State == ReaderState.Failed && owned == null)
                    ScheduleRecovery(Status);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally { pending.Dispose(); }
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
        if (next.State == ReaderState.Running)
            paused = next.ManuallyPaused;
        Volatile.Write(ref status, next);
        foreach (EventHandler<ReaderStatus> subscriber in StatusChanged?.GetInvocationList() ?? [])
        {
            try { subscriber(this, next); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError(error.ToString()); }
        }
    }

    public ValueTask DisposeAsync()
    {
        BeginShutdown();
        return new ValueTask(shutdown!);
    }

    private async Task ShutdownAsync()
    {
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
