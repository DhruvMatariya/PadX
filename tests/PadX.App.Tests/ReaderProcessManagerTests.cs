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

    private static ReaderProcessManager New(Func<string?> find, Func<string, IReaderChild> launch) =>
        new(find, launch, Limit, Limit);

    private sealed class Child : IReaderChild
    {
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
