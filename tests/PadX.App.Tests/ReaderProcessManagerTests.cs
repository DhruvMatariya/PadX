using System.Collections.Concurrent;
using PadX.App.Services;
using Xunit;

namespace PadX.App.Tests;

public sealed class ReaderProcessManagerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    [Fact]
    public void DiscoveryOnlyUsesThePackagedReaderDirectory()
    {
        var root = Path.GetFullPath("example-app");
        var expected = Path.Combine(root, "reader", "PadX.Reader.exe");
        Assert.Equal(expected, ReaderProcessManager.Locate(root, path => path == expected));
        Assert.Null(ReaderProcessManager.Locate(root, path => path == Path.Combine(root, "PadX.Reader.exe")));
    }

    [Fact]
    public async Task MissingExecutableAndLaunchFailureAreReported()
    {
        await using var absent = New(() => null, _ => throw new InvalidOperationException());
        await absent.StartAsync();
        Assert.Equal(ReaderState.Failed, absent.Status.State);
        Assert.Contains("missing", absent.Status.Detail);
        await using var broken = New(() => "reader", _ => throw new IOException("Launch failed"));
        await broken.StartAsync();
        Assert.Equal("Launch failed", broken.Status.Detail);
        Assert.Equal(ReaderState.Failed, broken.Status.State);
    }

    [Fact]
    public async Task StartWaitsForReadinessAndConcurrentStartDoesNotSpawnTwice()
    {
        var child = new Child();
        var starting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launches = 0;
        await using var manager = New(() => "reader", _ =>
        {
            launches++;
            starting.TrySetResult();
            return child;
        });
        var first = manager.StartAsync();
        await starting.Task.WaitAsync(Limit);
        var duplicate = manager.StartAsync();
        Assert.Equal(ReaderState.Starting, manager.Status.State);
        Assert.False(first.IsCompleted);
        child.MarkReady();
        await Task.WhenAll(first, duplicate).WaitAsync(Limit);

        Assert.Equal(ReaderState.Running, manager.Status.State);
        Assert.Equal(1, launches);
    }

    [Fact]
    public async Task StartupExitPreservesNativeErrorAndExitCode()
    {
        var child = new Child { LastError = "Raw Input failed" };
        child.Complete(7);
        await using var manager = New(() => "reader", _ => child);
        await manager.StartAsync();

        Assert.Equal(new ReaderStatus(ReaderState.Failed, "Raw Input failed", 7), manager.Status);
        Assert.True(child.Disposed);
    }

    [Fact]
    public async Task UnexpectedExitReportsFailureAndWaitsForExplicitRestart()
    {
        var first = new Child();
        var second = new Child();
        first.MarkReady();
        second.MarkReady();
        var children = new Queue<Child>([first, second]);
        await using var manager = New(() => "reader", _ => children.Dequeue());
        var failure = new TaskCompletionSource<ReaderStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StatusChanged += (_, status) =>
        {
            if (status.State == ReaderState.Failed)
                failure.TrySetResult(status);
        };
        await manager.StartAsync();
        first.Complete(11);

        Assert.Equal(11, (await failure.Task.WaitAsync(Limit)).ExitCode);
        Assert.Single(children);
        Assert.True(first.Disposed);
        await manager.RestartAsync();
        Assert.Equal(ReaderState.Running, manager.Status.State);
        Assert.Empty(children);
    }

    [Fact]
    public async Task StopAndRestartRequestGracefulExitForOwnedChildren()
    {
        var first = new Child();
        var second = new Child();
        first.MarkReady();
        second.MarkReady();
        var children = new Queue<Child>([first, second]);
        var observed = new ConcurrentQueue<ReaderState>();
        await using var manager = New(() => "reader", _ => children.Dequeue());
        manager.StatusChanged += (_, status) => observed.Enqueue(status.State);
        await manager.StartAsync();
        await manager.RestartAsync();
        await manager.StopAsync();

        Assert.Equal(1, first.StopRequests);
        Assert.Equal(1, second.StopRequests);
        Assert.Equal(0, first.Kills + second.Kills);
        Assert.True(first.Disposed);
        Assert.True(second.Disposed);
        Assert.Contains(ReaderState.Restarting, observed);
        Assert.Contains(ReaderState.ShuttingDown, observed);
        Assert.DoesNotContain(ReaderState.Failed, observed);
        Assert.Equal(ReaderState.Stopped, manager.Status.State);
    }

    [Fact]
    public async Task StartupTimeoutStopsOwnedProcessWithoutAutomaticRetry()
    {
        var child = new Child { IgnoreStop = true };
        var launches = 0;
        await using var manager = new ReaderProcessManager(() => "reader", _ =>
        {
            launches++;
            return child;
        }, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(30));
        await manager.StartAsync().WaitAsync(Limit);

        Assert.Equal(1, launches);
        Assert.Equal(1, child.StopRequests);
        Assert.Equal(1, child.Kills);
        Assert.True(child.Disposed);
        Assert.Equal(ReaderState.Failed, manager.Status.State);
        Assert.Contains("timeout", manager.Status.Detail);
    }

    [Fact]
    public async Task DisposalCancelsPendingReadinessAndStopsWithoutRestarting()
    {
        var child = new Child();
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = New(() => "reader", _ => { launched.TrySetResult(); return child; });
        var start = manager.StartAsync();
        await launched.Task.WaitAsync(Limit);
        await manager.DisposeAsync().AsTask().WaitAsync(Limit);
        await start;
        await manager.StartAsync();

        Assert.True(child.Disposed);
        Assert.Equal(1, child.StopRequests);
        Assert.Equal(ReaderState.Stopped, manager.Status.State);
    }

    [Fact]
    public async Task RepeatedCrashesBackOffThenRequireManualRestart()
    {
        var clock = new RecoveryClock();
        var child = new Child();
        child.MarkReady();
        var launches = 0;
        var diagnostics = new ReaderDiagnosticBuffer();
        await using var manager = new ReaderProcessManager(() => "reader", (_, _) =>
        {
            launches++;
            if (launches == 1) return child;
            throw new IOException("test launch failure");
        }, Limit, Limit, () => true, diagnostics, clock);
        var exhausted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StatusChanged += (_, status) =>
        {
            if (status.Detail.Contains("Recovery stopped")) exhausted.TrySetResult();
        };
        await manager.StartAsync();
        child.Complete(11);
        foreach (var delay in new[] { 1, 2, 4 })
            await clock.FireAsync(delay);
        await exhausted.Task.WaitAsync(Limit);
        Assert.True(child.Disposed);
        Assert.Equal(4, launches);
        Assert.Contains("exit 11", diagnostics.Snapshot());
        Assert.Contains("test launch failure", manager.Status.Detail);
        await manager.RestartAsync();
        Assert.Equal(5, launches);
    }

    [Fact]
    public async Task RecoveryPreservesPauseWaitsForReadinessAndResetsAfterStableMinute()
    {
        var clock = new RecoveryClock();
        var first = new Child();
        var second = new Child();
        first.MarkReady();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var manager = new ReaderProcessManager(() => "reader", (_, paused) =>
        {
            if (!first.Disposed) return first;
            started.TrySetResult(paused);
            return second;
        }, Limit, Limit, () => true, clock: clock);
        await manager.StartAsync();
        await manager.SetPausedAsync(true);
        manager.StatusChanged += (_, status) =>
        {
            if (status.State == ReaderState.Running) running.TrySetResult();
        };
        first.Complete(2);
        await clock.FireAsync(1);
        Assert.True(await started.Task.WaitAsync(Limit));
        Assert.Equal(ReaderState.Restarting, manager.Status.State);
        second.MarkReady();
        await running.Task.WaitAsync(Limit);
        clock.Now += clock.TimestampFrequency * 61;
        second.Complete(3);
        var timer = await clock.NextAsync(1);
        await manager.StopAsync();
        await timer.Disposed.Task.WaitAsync(Limit);
        Assert.Equal(ReaderState.Stopped, manager.Status.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopOrSessionShutdownCancelsRecovery(bool shutdown)
    {
        var clock = new RecoveryClock();
        var child = new Child();
        child.MarkReady();
        int launches = 0;
        await using var manager = new ReaderProcessManager(() => "reader", (_, _) =>
        {
            launches++;
            return child;
        }, Limit, Limit, () => true, clock: clock);
        await manager.StartAsync();
        child.Complete(8);
        var timer = await clock.NextAsync(1);
        if (shutdown) manager.BeginShutdown();
        else await manager.StopAsync();
        await timer.Disposed.Task.WaitAsync(Limit);
        if (shutdown) await manager.RestartAsync();
        Assert.Equal(1, launches);
    }

    private sealed class RecoveryClock : TimeProvider
    {
        private readonly System.Threading.Channels.Channel<Timer> pending = global::System.Threading.Channels.Channel.CreateUnbounded<Timer>();
        public long Now;
        public override long GetTimestamp() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(callback, state, dueTime);
            pending.Writer.TryWrite(timer);
            return timer;
        }

        public async Task<Timer> NextAsync(int seconds)
        {
            var timer = await pending.Reader.ReadAsync().AsTask().WaitAsync(Limit);
            Assert.Equal(TimeSpan.FromSeconds(seconds), timer.Delay);
            return timer;
        }

        public async Task FireAsync(int seconds) => (await NextAsync(seconds)).Fire();

        public sealed class Timer(TimerCallback callback, object? state, TimeSpan delay) : ITimer
        {
            public TimeSpan Delay => delay;
            public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Disposed.TrySetResult();
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public async Task RepeatedRestartsDisposeExactlyOneChildBeforeLaunchingAnother()
    {
        var children = new List<Child>();
        await using var manager = New(() => "reader", _ =>
        {
            if (children.LastOrDefault() is { Disposed: false })
                throw new InvalidOperationException("Previous child still alive");
            var child = new Child();
            child.MarkReady();
            children.Add(child);
            return child;
        });
        await manager.StartAsync();
        for (int i = 0; i < 100; i++) await manager.RestartAsync();
        await manager.StopAsync();
        Assert.Equal(101, children.Count);
        Assert.All(children, child =>
        {
            Assert.True(child.Disposed);
            Assert.Equal(1, child.StopRequests);
            Assert.Equal(0, child.Kills);
        });
    }

    private static ReaderProcessManager New(Func<string?> find, Func<string, IReaderChild> launch) =>
        new(find, launch, Limit, Limit);

    private sealed class Child : IReaderChild, IReaderPauseChannel
    {
        public bool ManuallyPaused { get; private set; }
        public bool PracticeMode => false;
        public Task SetPausedAsync(bool paused, CancellationToken token)
        {
            ManuallyPaused = paused;
            return Task.CompletedTask;
        }
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ready => ready.Task;
        public Task<int> Exit => exit.Task;
        public string? LastError { get; init; }
        public bool IgnoreStop { get; init; }
        public bool Disposed { get; private set; }
        public int StopRequests { get; private set; }
        public int Kills { get; private set; }
        public void MarkReady() => ready.TrySetResult();
        public void Complete(int code) => exit.TrySetResult(code);
        public void RequestStop()
        {
            StopRequests++;
            if (!IgnoreStop)
                Complete(0);
        }
        public void Kill()
        {
            Kills++;
            Complete(1);
        }
        public void Dispose() => Disposed = true;
    }
}
