using System.Collections.Concurrent;
using System.Threading.Channels;
using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class SlideActionTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(0.05, "brightness", 60)]
    [InlineData(0.95, "volume", 60)]
    public async Task DefaultEdgesOpenExactlyTheirConfiguredControls(double x, string type, int target)
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        Slide(engine, 0, x, 0.48);

        Assert.Equal((type, target), await hardware.NextWrite());
        Assert.Equal(new[] { type }, hardware.Opened.ToArray());
    }

    [Theory]
    [InlineData(0.1, 0.3, 25)]
    [InlineData(0.8, 0.6, 65)]
    [InlineData(0.5, 0.45, 60)]
    public async Task DeltaUsesSensitivityAndConfiguredClamps(double from, double to, int target)
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(Config(new ActionConfig("volume")
        {
            Sensitivity = 200, Minimum = 25, Maximum = 65
        }), runner);

        Slide(engine, 0, 0.95, to, from: from);

        Assert.Equal(("volume", target), await hardware.NextWrite());
    }

    [Theory]
    [InlineData(0.05, "brightness", 0, 0.308, 100)]
    [InlineData(0.05, "brightness", 100, 0.692, 0)]
    [InlineData(0.95, "volume", 0, 0.308, 100)]
    [InlineData(0.95, "volume", 100, 0.692, 0)]
    public async Task AQuarterPadSwipeTraversesTheWholeRange(double x, string type, int initial, double to, int target)
    {
        var hardware = new Hardware { InitialLevel = initial };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        Slide(engine, 0, x, to);

        Assert.Equal((type, target), await hardware.NextWrite());
    }

    [Fact]
    public async Task LockingDoesNotTurnPreLockTravelIntoALevelJump()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        engine.ProcessFrame(Frame(0, 0.95, 0.6));
        engine.ProcessFrame(Frame(20, 0.95, 0.5));
        engine.ProcessFrame(Frame(30, 0.95, 0.5, false));
        Slide(engine, 100, 0.05, 0.48);

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task ShortHorizontalZonesUseTheirOwnLongAxisForProportionalMovement()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var config = Config(new ActionConfig("volume")) with { Zones = [new("right", 0.25, 0.4, 0.5, 0.1)] };
        var engine = new PadXEngine(config, runner);

        engine.ProcessFrame(Frame(0, 0.65, 0.45));
        engine.ProcessFrame(Frame(10, 0.6, 0.45));
        engine.ProcessFrame(Frame(20, 0.577, 0.45)); // 0.023 / 0.46 gives one quarter of the range.
        engine.ProcessFrame(Frame(30, 0.577, 0.45, false));

        Assert.Equal(("volume", 75), await hardware.NextWrite());
    }

    [Fact]
    public async Task ReversingAfterTheLowerLimitImmediatelyRaisesVolume()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        engine.ProcessFrame(Frame(0, 0.95, 0.45));
        engine.ProcessFrame(Frame(10, 0.95, 0.5));
        engine.ProcessFrame(Frame(20, 0.95, 0.75));
        Assert.Equal(("volume", 0), await hardware.NextWrite());
        engine.ProcessFrame(Frame(30, 0.95, 0.8));
        engine.ProcessFrame(Frame(40, 0.95, 0.7808));
        engine.ProcessFrame(Frame(50, 0.95, 0.7808, false));

        Assert.Equal(("volume", 10), await hardware.NextWrite());
    }

    [Fact]
    public async Task ANewSwipeStartsFromTheCurrentHardwareLevel()
    {
        var hardware = new Hardware { PersistLevels = true };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        Slide(engine, 0, 0.95, 0.48);
        Slide(engine, 100, 0.95, 0.48);

        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(("volume", 70), await hardware.NextWrite());
    }

    [Fact]
    public async Task ChoosesOnlySupportedHardwareLevelsWithinTheConfiguredRange()
    {
        var hardware = new Hardware { SupportedLevels = [0, 30, 50, 70, 100] };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(Config(new ActionConfig("brightness") { Minimum = 35, Maximum = 80 }), runner);

        Slide(engine, 0, 0.95, 0.1);

        Assert.Equal(("brightness", 70), await hardware.NextWrite());
    }

    [Fact]
    public async Task OnlyOneActionCanBeBoundToALiveSlide()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(Config(new ActionConfig("volume"), new ActionConfig("brightness")), runner);

        Slide(engine, 0, 0.95, 0.4);
        Slide(engine, 100, 0.5, 0.4); // Outside both zones.
        engine.SaveConfig(DefaultSlideConfiguration.Create());
        Slide(engine, 200, 0.05, 0.48);

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        Assert.Equal(new[] { "brightness" }, hardware.Opened.ToArray());
    }

    [Fact]
    public async Task LocallyBoundSlideOverridesGlobalAndOtherZonesInherit()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var defaults = DefaultSlideConfiguration.Create();
        var config = defaults with
        {
            Profiles = [.. defaults.Profiles, new("Editor", "edit.exe",
                [new("right", GestureKind.Slide, [new("brightness")])])]
        };
        var engine = new PadXEngine(config, runner);

        Slide(engine, 0, 0.95, 0.48, "EDIT.EXE");
        Slide(engine, 100, 0.05, 0.48, "EDIT.EXE");

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task LaterUpdatesUseTheOriginalLandingBindingAfterAConfigChange()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(Config(new ActionConfig("volume")), runner);

        engine.ProcessFrame(Frame(0, 0.95, 0.55));
        engine.SaveConfig(Config(new ActionConfig("brightness") { Sensitivity = 200 }));
        engine.ProcessFrame(Frame(10, 0.95, 0.5));
        engine.ProcessFrame(Frame(20, 0.95, 0.48));
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        engine.ProcessFrame(Frame(40, 0.95, 0.4616));
        engine.ProcessFrame(Frame(50, 0.95, 0.4616, false));
        Assert.Equal(("volume", 70), await hardware.NextWrite());

        Slide(engine, 100, 0.95, 0.404);
        Assert.Equal(("brightness", 70), await hardware.NextWrite());
    }

    [Fact]
    public async Task CoalescedUpdatesPreserveReversalAtTheLimitAndSkipDuplicateTargets()
    {
        using var hardwareBlock = new ManualResetEventSlim();
        var hardware = new Hardware { BlockFirstWrite = hardwareBlock };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(Config(new ActionConfig("volume") { Maximum = 80 }), runner);

        engine.ProcessFrame(Frame(0, 0.95, 0.65));
        engine.ProcessFrame(Frame(5, 0.95, 0.6));
        engine.ProcessFrame(Frame(10, 0.95, 0.58));
        try
        {
            Assert.Equal(("volume", 60), await hardware.NextWrite());
            engine.ProcessFrame(Frame(20, 0.95, 0.15)); // Clamp to 80.
            engine.ProcessFrame(Frame(30, 0.95, 0.1692)); // Reverse to 70.
            engine.ProcessFrame(Frame(40, 0.95, 0.1693)); // Rounds to the same 70%.
            engine.ProcessFrame(Frame(50, 0.95, 0.1693, false));
        }
        finally
        {
            hardwareBlock.Set();
        }
        Assert.Equal(("volume", 70), await hardware.NextWrite());

        // The worker processes this new slide after the previous one has closed.
        Slide(engine, 100, 0.95, 0.48);
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(new[] { "volume", "volume" }, hardware.Opened.ToArray());
    }

    [Fact]
    public async Task CancelDropsQueuedUpdatesAndPreventsFurtherUpdatesFromThatContact()
    {
        using var hardwareBlock = new ManualResetEventSlim();
        var hardware = new Hardware { BlockFirstWrite = hardwareBlock };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);
        engine.ProcessFrame(Frame(0, 0.95, 0.55));
        engine.ProcessFrame(Frame(5, 0.95, 0.5));
        engine.ProcessFrame(Frame(10, 0.95, 0.48));
        try
        {
            Assert.Equal(("volume", 60), await hardware.NextWrite());
            engine.ProcessFrame(Frame(20, 0.95, 0.3));
            engine.ProcessFrame(new ContactFrame(Start.AddMilliseconds(30),
                [new Contact(1, 0.95, 0.29, true, true), new Contact(2, 0.5, 0.5, true, true)]));
            engine.ProcessFrame(Frame(40, 0.95, 0.2));
            engine.ProcessFrame(Frame(50, 0.95, 0.2, false));
            Slide(engine, 100, 0.05, 0.48);
        }
        finally
        {
            hardwareBlock.Set();
        }

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task CompletedSlideCannotRestartWithALateUpdate()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var first = Event("volume", Start);
        runner.Submit(first, startsSlide: true);
        runner.Submit(first, startsSlide: false);
        runner.EndSlide(completed: true);
        runner.Submit(first, startsSlide: false);
        var marker = Event("brightness", Start.AddMilliseconds(100));
        runner.Submit(marker, startsSlide: true);
        runner.Submit(marker, startsSlide: false);
        runner.EndSlide(completed: true);

        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisabledModesDoNotOpenControlsButPracticeStillPublishesTheGesture(bool paused)
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);
        var gestures = new List<GestureEvent>();
        engine.GestureFired += gestures.Add;
        engine.SetPaused(paused);
        engine.SetPracticeMode(!paused);

        Slide(engine, 0, 0.95, 0.4);
        // A direct action submitted after the input frames acts as the worker's FIFO marker.
        var marker = Event("brightness", Start.AddMilliseconds(100));
        runner.Submit(marker, startsSlide: true);
        runner.Submit(marker, startsSlide: false);
        runner.EndSlide(completed: true);

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        Assert.Equal(new[] { "brightness" }, hardware.Opened.ToArray());
        Assert.Equal(paused ? 0 : 2, gestures.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchingModesMidSlideDropsPendingWorkAndRequiresAFreshLanding(bool pause)
    {
        using var hardwareBlock = new ManualResetEventSlim();
        var hardware = new Hardware { BlockFirstWrite = hardwareBlock };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);
        engine.ProcessFrame(Frame(0, 0.95, 0.55));
        engine.ProcessFrame(Frame(5, 0.95, 0.5));
        engine.ProcessFrame(Frame(10, 0.95, 0.48));
        try
        {
            Assert.Equal(("volume", 60), await hardware.NextWrite());
            engine.ProcessFrame(Frame(20, 0.95, 0.3));
            if (pause)
            {
                engine.SetPaused(true);
                engine.SetPaused(false);
            }
            else
            {
                engine.SetPracticeMode(true);
                engine.SetPracticeMode(false);
            }
            engine.ProcessFrame(Frame(30, 0.95, 0.2));
            engine.ProcessFrame(Frame(40, 0.95, 0.2, false));
            Slide(engine, 100, 0.05, 0.48);
        }
        finally
        {
            hardwareBlock.Set();
        }

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task FailedHardwareActionIsReportedAndLaterSlidesStillWork()
    {
        var hardware = new Hardware { FailType = "volume" };
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(DefaultSlideConfiguration.Create(), runner);

        Slide(engine, 0, 0.95, 0.4);
        Slide(engine, 100, 0.05, 0.48);

        var error = await hardware.Errors.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Contains("volume", error.Message);
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    private static AppConfig Config(params ActionConfig[] actions) =>
        DefaultSlideConfiguration.Create() with
        {
            Profiles = [new("Global", null, [new("right", GestureKind.Slide, actions)])]
        };

    private static GestureEvent Event(string type, DateTimeOffset startedAt) =>
        new("test", GestureKind.Slide, -0.02)
        {
            StartedAt = startedAt, ContactId = 1,
            Binding = new Binding("test", GestureKind.Slide, [new(type)])
        };

    private static ContactFrame Frame(int milliseconds, double x, double y, bool down = true) =>
        new(Start.AddMilliseconds(milliseconds), [new(1, x, y, down, true)]);

    private static void Slide(PadXEngine engine, int start, double x, double to, string? process = null, double from = 0.5)
    {
        engine.ProcessFrame(Frame(start, x, from + Math.Sign(from - to) * 0.05), process);
        engine.ProcessFrame(Frame(start + 10, x, from), process);
        engine.ProcessFrame(Frame(start + 20, x, to), process);
        engine.ProcessFrame(Frame(start + 40, x, to, false), process);
    }

    private sealed class Hardware
    {
        private readonly Channel<(string, int)> writes = Channel.CreateUnbounded<(string, int)>();
        public Channel<Exception> Errors { get; } = Channel.CreateUnbounded<Exception>();
        public ConcurrentQueue<string> Opened { get; } = new();
        public ManualResetEventSlim? BlockFirstWrite { get; init; }
        public IReadOnlyList<int>? SupportedLevels { get; init; }
        public string? FailType { get; init; }
        public int InitialLevel { get; init; } = 50;
        public bool PersistLevels { get; init; }
        private readonly Dictionary<string, int> levels = [];
        private int setCalls;

        public SlideActionRunner CreateRunner() => new(type =>
        {
            Opened.Enqueue(type);
            return new FakeLevel(this, type);
        }, error => Errors.Writer.TryWrite(error));

        public Task<(string, int)> NextWrite() => writes.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

        private sealed class FakeLevel(Hardware hardware, string type) : ILevelControl
        {
            public IReadOnlyList<int>? SupportedLevels => hardware.SupportedLevels;
            public int ReadLevel() => hardware.levels.GetValueOrDefault(type, hardware.InitialLevel);

            public LevelChange SetLevel(int percent)
            {
                if (type == hardware.FailType)
                    throw new InvalidOperationException("Test device unavailable.");
                var before = ReadLevel();
                if (hardware.PersistLevels)
                    hardware.levels[type] = percent;
                hardware.writes.Writer.TryWrite((type, percent));
                if (Interlocked.Increment(ref hardware.setCalls) == 1)
                    hardware.BlockFirstWrite?.Wait(Timeout);
                return new LevelChange(before, percent);
            }

            public void Dispose() { }
        }
    }
}
