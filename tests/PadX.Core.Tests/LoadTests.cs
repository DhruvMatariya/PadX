using System.Threading.Channels;
using PadX.Input.Processing;
using Xunit;

namespace PadX.Core.Tests;

public sealed class LoadTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlockedSinkPreservesAcceptedPrefixAndSignalsStrictCaptureOverflow(bool strict)
    {
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<int>();
        var queue = new BufferedOutput<int>(3, i =>
        {
            entered.TrySetResult();
            if (!release.Wait(Limit)) throw new TimeoutException();
            seen.Add(i);
        }, strict ? stop : null);
        queue.Post(0);
        await entered.Task.WaitAsync(Limit);
        for (int i = 1; i <= 1000; i++) queue.Post(i);
        var shutdown = queue.DisposeAsync().AsTask();
        release.Set();
        if (strict) await Assert.ThrowsAsync<IOException>(() => shutdown);
        else await shutdown;
        Assert.Equal(strict, stop.IsCancellationRequested);
        Assert.Equal(997, queue.Dropped);
        Assert.Equal([0, 1, 2, 3], seen);
    }

    [Fact]
    public async Task SinkFailureDoesNotEscapeToProducerAndCaptureReportsFailure()
    {
        using var stop = new CancellationTokenSource();
        var queue = new BufferedOutput<int>(4, _ => throw new IOException("disk unavailable"), stop);
        queue.Post(1);
        var failure = await Assert.ThrowsAsync<IOException>(() => queue.DisposeAsync().AsTask());
        Assert.Contains("disk unavailable", failure.Message);
        Assert.True(stop.IsCancellationRequested);
        await using var optional = new BufferedOutput<int>(4, _ => throw new IOException());
        optional.Post(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaturatedWorkerPreservesOrderAndCanCancelOrRecover(bool cancel)
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = Channel.CreateUnbounded<int>();
        var opened = 0;
        var disposed = 0;
        await using var runner = new SlideActionRunner(_ =>
        {
            Interlocked.Increment(ref opened);
            entered.TrySetResult();
            if (!release.Wait(Limit)) throw new TimeoutException();
            return new Device(value => writes.Writer.TryWrite(value), () => Interlocked.Increment(ref disposed));
        }, error => writes.Writer.TryComplete(error));

        void Slide(int amount)
        {
            var gesture = new GestureEvent("left", GestureKind.Slide, -.05)
            {
                Binding = new("left", GestureKind.Slide, [new("brightness") { Sensitivity = 100 }])
            };
            runner.Submit(gesture, true);
            runner.Submit(gesture with { Delta = -amount / 100d }, false);
            runner.EndSlide(true);
        }
        Slide(1);
        await entered.Task.WaitAsync(Limit);
        for (int i = 2; i <= 1000; i++) Slide(i);
        Assert.Equal(SlideActionRunner.MaximumOutstanding, runner.OutstandingActions);
        Assert.Equal(1000 - SlideActionRunner.MaximumOutstanding, runner.RejectedActions);
        if (cancel) runner.CancelAll();
        release.Set();
        if (!cancel)
        {
            for (int i = 1; i <= SlideActionRunner.MaximumOutstanding; i++)
                Assert.Equal(i, await writes.Reader.ReadAsync().AsTask().WaitAsync(Limit));
            Slide(42);
            Assert.Equal(42, await writes.Reader.ReadAsync().AsTask().WaitAsync(Limit));
        }
        await runner.DisposeAsync();
        Assert.Equal(0, runner.OutstandingActions);
        Assert.Equal(opened, disposed);
        if (cancel) Assert.Equal(1, opened);
        Assert.False(writes.Reader.TryRead(out _));
    }

    [Fact]
    public void LargeContactIdsDoNotAliasAndDuplicatesStillDiscardTheFrame()
    {
        var errors = new List<string>();
        var reader = new TouchpadReportReader(new(7, [new(1, new(8, 8, 0, 3), new(16, 8, 0, 255),
            [new(new(24, 8, 0, 255), new(32, 8, 0, 255), new(40, 8, 0, 255),
                new(48, 1, 0, 1), new(49, 1, 0, 1))])]), errors.Add);
        ContactFrame? Send(byte count, byte id) => reader.Process(DateTimeOffset.UnixEpoch, [1, count, 1, id, 0, 0, 3]);
        Assert.Null(Send(2, 1));
        Assert.Equal([1, 65], Send(0, 65)!.Contacts.Select(c => c.Id));
        Assert.Null(Send(2, 255));
        Assert.Null(Send(0, 255));
        Assert.Collection(errors, e => Assert.Contains("Discarded incomplete", e),
            e => Assert.Contains("Duplicate contact ID 255", e));
        Assert.Single(Send(1, 255)!.Contacts);
    }

    [Fact]
    public void HistoryStaysBoundedAndReusableAfterRepeatedOverflow()
    {
        var history = new TouchHistory();
        for (int burst = 0; burst < 100; burst++)
        {
            for (var i = 0; i < 1000; i++) history.Add(i.ToString());
            Assert.Equal(Enumerable.Range(1000 - TouchHistory.Capacity, TouchHistory.Capacity),
                history.Drain().Select(e => int.Parse(e.Message)));
            Assert.Empty(history.Drain());
            Assert.Equal((burst + 1L) * (1000 - TouchHistory.Capacity), history.Dropped);
        }
    }

    private sealed class Device(Action<int> write, Action dispose) : ILevelControl
    {
        public int ReadLevel() => 0;
        public LevelChange SetLevel(int percent) { write(percent); return new(0, percent); }
        public void Dispose() => dispose();
    }
}
