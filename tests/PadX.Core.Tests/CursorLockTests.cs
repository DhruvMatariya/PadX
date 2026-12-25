using System.Threading.Channels;
using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class CursorLockTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task OnlyALockedSlideAcquiresAndStationaryFramesRenewIt()
    {
        await using var test = new Harness();
        test.Engine.ProcessFrame(Frame(0, 0.6));
        test.Engine.ProcessFrame(Frame(10, 0.58));
        Assert.Equal(0, test.Hook.Attempts);

        test.Engine.ProcessFrame(Frame(20, 0.55));
        var lease = await test.NextLease();
        var renewals = lease.Renewals;
        test.Engine.ProcessFrame(Frame(30, 0.55));
        Assert.True(lease.Deadline >= lease.InitialDeadline);
        Assert.True(lease.Deadline <= Environment.TickCount64 + 250);
        Assert.Equal(renewals + 1, lease.Renewals);
        Assert.Equal(1, test.Hook.Attempts);

        test.Engine.ProcessFrame(Frame(40, 0.55, down: false));
        Assert.Equal("finger lifted", await lease.Released.Task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task TapsHoldsAndUnboundSlidesLeaveTheCursorAlone()
    {
        var config = DefaultSlideConfiguration.Create();
        var profile = config.Profiles[0];
        config = config with
        {
            Profiles = [profile with
            {
                Bindings = [profile.Bindings[0], new("right", GestureKind.Tap, [new("volume")]),
                    new("right", GestureKind.Hold, [new("volume")])]
            }]
        };
        await using var test = new Harness(config);
        var kinds = new List<GestureKind>();
        test.Engine.GestureFired += gesture => kinds.Add(gesture.Gesture);
        test.Engine.ProcessFrame(Frame(0, 0.6));
        test.Engine.ProcessFrame(Frame(40, 0.6, down: false));
        test.Engine.ProcessFrame(Frame(100, 0.6));
        test.Engine.ProcessFrame(Frame(300, 0.6));
        test.Engine.ProcessFrame(Frame(500, 0.6));
        test.Engine.ProcessFrame(Frame(600, 0.6));
        test.Engine.ProcessFrame(Frame(610, 0.6, down: false));
        test.BeginSlide(700);
        test.Engine.ProcessFrame(Frame(730, 0.53, down: false));
        test.BeginSlide(800, x: 0.05);
        await test.NextLease();

        Assert.Contains(GestureKind.Tap, kinds);
        Assert.Contains(GestureKind.Hold, kinds);
        Assert.Contains(GestureKind.Slide, kinds);
        Assert.Equal(1, test.Hook.Attempts);
    }

    [Theory]
    [InlineData("sideways", "gesture cancelled")]
    [InlineData("second finger", "second finger")]
    [InlineData("stale", "stale input")]
    [InlineData("missing", "missing, malformed, or out-of-order input")]
    [InlineData("malformed", "missing, malformed, or out-of-order input")]
    [InlineData("HID fault", "malformed or incomplete input report")]
    [InlineData("pause", "paused")]
    [InlineData("practice", "practice mode")]
    [InlineData("reset", "engine reset")]
    [InlineData("disable", "disabled in settings")]
    [InlineData("shutdown", "shutdown")]
    public async Task EndingAnEligibleSlideReleasesExactlyOnce(string scenario, string reason)
    {
        await using var test = new Harness();
        test.BeginSlide();
        var lease = await test.NextLease();

        switch (scenario)
        {
            case "sideways": test.Engine.ProcessFrame(Frame(30, 0.53, x: 0.91)); break;
            case "second finger":
                test.Engine.ProcessFrame(new ContactFrame(Origin.AddMilliseconds(30),
                    [new(1, 0.95, 0.54, true, true), new(2, 0.5, 0.5, true, true)]));
                break;
            case "stale": test.Engine.ProcessFrame(Frame(400, 0.53)); break;
            case "missing": test.Engine.ProcessFrame(null); break;
            case "malformed": test.Engine.ProcessFrame(Frame(30, double.NaN)); break;
            case "HID fault": test.Engine.ReportInputFault(); break;
            case "pause": test.Engine.SetPaused(true); break;
            case "practice": test.Engine.SetPracticeMode(true); break;
            case "reset": test.Engine.ResetInput(); break;
            case "disable":
                test.Engine.SaveConfig(test.Engine.GetConfig() with { CursorLock = new(false) });
                break;
            case "shutdown": test.Engine.Shutdown(); break;
        }

        Assert.Equal(reason, await lease.Released.Task.WaitAsync(Timeout));
        test.Engine.ProcessFrame(Frame(410, 0.53, down: false));
        test.Engine.Shutdown();
        test.Engine.Shutdown();
        Assert.Equal(1, lease.ReleaseCalls);
    }

    [Theory]
    [InlineData("practice")]
    [InlineData("paused")]
    [InlineData("disabled globally")]
    [InlineData("disabled in binding")]
    public async Task OptOutAndPreviewModesNeverRequestAHook(string scenario)
    {
        var config = DefaultSlideConfiguration.Create();
        if (scenario == "disabled globally")
            config = config with { CursorLock = new(false) };
        if (scenario == "disabled in binding")
            config = config with { Profiles = [new("Global", null,
                [new("right", GestureKind.Slide, [new ActionConfig("volume") { LockCursor = false }])])] };
        await using var test = new Harness(config);
        test.Engine.SetPracticeMode(scenario == "practice");
        test.Engine.SetPaused(scenario == "paused");
        test.BeginSlide();
        test.Engine.ProcessFrame(Frame(40, 0.53));
        test.Engine.ProcessFrame(Frame(50, 0.53, down: false));

        if (scenario.StartsWith("disabled", StringComparison.Ordinal))
            await test.Writes.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        await test.Runner.DisposeAsync();
        Assert.Equal(0, test.Hook.Attempts);
    }

    [Fact]
    public async Task HookInstallationFailureDoesNotStopVolumeWrites()
    {
        await using var test = new Harness { Hook = { Fail = true } };
        test.BeginSlide();
        var diagnostic = await test.Diagnostics.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Contains("installation failed", diagnostic);
        test.Engine.ProcessFrame(Frame(40, 0.53));
        Assert.Equal(60, await test.Writes.Reader.ReadAsync().AsTask().WaitAsync(Timeout));
        Assert.Equal(1, test.Hook.Attempts);
    }

    [Fact]
    public async Task HardwareFailureReleasesTheLockAndAnotherSlideCanAcquire()
    {
        await using var test = new Harness();
        test.BeginSlide();
        var first = await test.NextLease();
        test.FailWrites = true;
        test.Engine.ProcessFrame(Frame(40, 0.53));
        Assert.Equal("action failed", await first.Released.Task.WaitAsync(Timeout));
        test.Engine.ProcessFrame(Frame(50, 0.53, down: false));
        test.FailWrites = false;

        test.BeginSlide(100);
        var second = await test.NextLease();
        test.Engine.ProcessFrame(Frame(130, 0.55, down: false));
        Assert.Equal("finger lifted", await second.Released.Task.WaitAsync(Timeout));
        Assert.NotSame(first, second);
        Assert.Equal(1, first.ReleaseCalls);
        Assert.Equal(1, second.ReleaseCalls);
    }

    [Fact]
    public async Task DisposingTheActionRunnerReleasesALiveLockOnlyOnce()
    {
        await using var test = new Harness();
        test.BeginSlide();
        var lease = await test.NextLease();

        await test.Runner.DisposeAsync();
        await test.Runner.DisposeAsync();
        Assert.Equal("shutdown", await lease.Released.Task.WaitAsync(Timeout));
        Assert.Equal(1, lease.ReleaseCalls);
    }

    private static ContactFrame Frame(int ms, double y, bool down = true, double x = 0.95) =>
        new(Origin.AddMilliseconds(ms), [new(1, x, y, down, true)]);

    private sealed class Harness : IAsyncDisposable
    {
        public FakeHook Hook { get; } = new();
        public SlideActionRunner Runner { get; }
        public PadXEngine Engine { get; }
        public Channel<int> Writes { get; } = Channel.CreateUnbounded<int>();
        public Channel<string> Diagnostics { get; } = Channel.CreateUnbounded<string>();
        public bool FailWrites { get; set; }

        public Harness(AppConfig? config = null)
        {
            Runner = new SlideActionRunner(_ => new Level(this), _ => { },
                message => Diagnostics.Writer.TryWrite(message), Hook);
            Engine = new PadXEngine(config ?? DefaultSlideConfiguration.Create(), Runner);
        }

        public void BeginSlide(int ms = 0, double x = 0.95)
        {
            Engine.ProcessFrame(Frame(ms, 0.6, x: x));
            Engine.ProcessFrame(Frame(ms + 20, 0.55, x: x));
        }

        public Task<FakeLease> NextLease() => Hook.Leases.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        public ValueTask DisposeAsync() => Runner.DisposeAsync();

        private sealed class Level(Harness owner) : ILevelControl
        {
            public int ReadLevel() => 50;

            public LevelChange SetLevel(int percent)
            {
                if (owner.FailWrites)
                    throw new InvalidOperationException("Fake hardware failure.");
                owner.Writes.Writer.TryWrite(percent);
                return new LevelChange(50, percent);
            }

            public void Dispose() { }
        }
    }

    private sealed class FakeHook : ICursorLock
    {
        private int attempts;
        public int Attempts => Volatile.Read(ref attempts);
        public bool Fail { get; set; }
        public Channel<FakeLease> Leases { get; } = Channel.CreateUnbounded<FakeLease>();

        public ICursorLockLease Acquire(long expiresAt)
        {
            Interlocked.Increment(ref attempts);
            if (Fail)
                throw new InvalidOperationException("Fake hook could not install.");
            var lease = new FakeLease(expiresAt);
            Leases.Writer.TryWrite(lease);
            return lease;
        }
    }

    private sealed class FakeLease(long initialDeadline) : ICursorLockLease
    {
        public long InitialDeadline { get; } = initialDeadline;
        public long Deadline { get; private set; } = initialDeadline;
        public int Renewals { get; private set; }
        public int ReleaseCalls { get; private set; }
        public TaskCompletionSource<string> Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Renew(long expiresAt)
        {
            Deadline = expiresAt;
            Renewals++;
        }

        public void Release(string reason)
        {
            ReleaseCalls++;
            Released.TrySetResult(reason);
        }
    }
}
