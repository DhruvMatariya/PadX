using System.Threading.Channels;
using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class LevelFeedbackTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public void ANewUpdateResetsTheHideDeadlineAndBurstsKeepTheLatestWidget()
    {
        var clock = new TestClock();
        using var state = new LevelFeedbackBuffer(TimeSpan.FromMilliseconds(1200), clock);

        Assert.True(state.Publish(new("volume", 30)));
        clock.Advance(600);
        Assert.False(state.Publish(new("brightness", 40)));
        Assert.False(state.Publish(new("brightness", 50)));
        clock.Advance(600);

        Assert.Equal((new LevelFeedback("brightness", 50), TimeSpan.FromMilliseconds(600)), state.Read());
        clock.Advance(599);
        Assert.NotNull(state.Read().Feedback);
        clock.Advance(1);
        Assert.Null(state.Read().Feedback);
        Assert.True(state.Publish(new("volume", 60)));
    }

    [Fact]
    public void RepeatedOverlayBurstsExpireAndDisposeWithoutRetainingTheLastLevel()
    {
        var clock = new TestClock();
        for (var session = 0; session < 100; session++)
        {
            using var buffer = new LevelFeedbackBuffer(TimeSpan.FromSeconds(1), clock);
            for (var cycle = 0; cycle < 10; cycle++)
            {
                for (int value = 0; value <= 100; value++)
                    Assert.Equal(value == 0, buffer.Publish(new("volume", value)));
                Assert.Equal(100, buffer.Read().Feedback?.Percent);
                clock.Advance(1001);
                Assert.Null(buffer.Read().Feedback);
            }
            buffer.Dispose();
            Assert.False(buffer.Publish(new("brightness", 1)));
        }
    }

    [Fact]
    public void ShutdownDiscardsPendingFeedbackAndRejectsUpdates()
    {
        using var state = new LevelFeedbackBuffer(TimeSpan.FromSeconds(1));
        Assert.True(state.Publish(new("volume", 30)));
        state.Dispose();
        state.Dispose();
        Assert.False(state.Publish(new("brightness", 90)));
        Assert.Equal((null, TimeSpan.Zero), state.Read());
    }

    [Fact]
    public async Task FeedbackUsesActualAppliedLevelsAndDistinguishesBothActions()
    {
        var updates = Channel.CreateUnbounded<LevelFeedback>();
        await using var runner = new SlideActionRunner(type => type == "brightness"
            ? new FakeLevel([0, 25, 50, 75, 100], requested =>
            {
                Assert.Equal(75, requested);
                return new(50, 75);
            })
            : new FakeLevel(null, requested =>
            {
                Assert.Equal(100, requested);
                return new(50, 99);
            }), _ => { }, feedback: value => updates.Writer.TryWrite(value));

        Slide(runner, "brightness", 0, -0.05);
        Slide(runner, "volume", 1, -0.3);

        Assert.Equal(new LevelFeedback("brightness", 75), await updates.Reader.ReadAsync().AsTask().WaitAsync(Wait));
        Assert.Equal(new LevelFeedback("volume", 99), await updates.Reader.ReadAsync().AsTask().WaitAsync(Wait));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("failed")]
    [InlineData("unchanged")]
    public async Task UnsuccessfulOrCancelledWritesPublishNoWidget(string reason)
    {
        using var releaseWrite = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = Channel.CreateUnbounded<Exception>();
        var updates = Channel.CreateUnbounded<LevelFeedback>();
        await using var runner = new SlideActionRunner(type => new FakeLevel(null, requested =>
        {
            if (type == "brightness")
                return new(50, requested);
            entered.TrySetResult();
            if (reason == "failed")
                throw new InvalidOperationException("Fake provider failure.");
            if (reason == "cancelled")
            {
                releaseWrite.Wait(Wait);
                return new(50, requested);
            }
            return new(50, 50);
        }), ex => errors.Writer.TryWrite(ex), feedback: value => updates.Writer.TryWrite(value));

        Slide(runner, "volume", 0, -0.1, end: reason != "cancelled");
        try
        {
            await entered.Task.WaitAsync(Wait);
            if (reason == "cancelled")
                runner.EndSlide(completed: false);
            if (reason == "failed")
                Assert.Contains("Fake provider failure", (await errors.Reader.ReadAsync().AsTask().WaitAsync(Wait)).Message);
        }
        finally
        {
            releaseWrite.Set();
        }
        Slide(runner, "brightness", 1, -0.05);

        Assert.Equal(new LevelFeedback("brightness", 75), await updates.Reader.ReadAsync().AsTask().WaitAsync(Wait));
        Assert.False(updates.Reader.TryRead(out _));
    }

    private static void Slide(SlideActionRunner runner, string type, int seconds, double movement, bool end = true)
    {
        var gesture = new GestureEvent("edge", GestureKind.Slide, movement)
        {
            StartedAt = DateTimeOffset.UnixEpoch.AddSeconds(seconds),
            Binding = new("edge", GestureKind.Slide, [new(type)])
        };
        runner.Submit(gesture, startsSlide: true);
        runner.Submit(gesture, startsSlide: false);
        if (end)
            runner.EndSlide(completed: true);
    }

    private sealed class TestClock : TimeProvider
    {
        private long time;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => time;
        public void Advance(int milliseconds) => time += milliseconds;
    }

    private sealed class FakeLevel(IReadOnlyList<int>? supported, Func<int, LevelChange> write) : ILevelControl
    {
        public IReadOnlyList<int>? SupportedLevels => supported;
        public int ReadLevel() => 50;
        public LevelChange SetLevel(int percent) => write(percent);
        public void Dispose() { }
    }
}
