using System.Threading.Channels;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class ConfigurationExecutionTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public void RegistryResolvesExplicitFactoriesAndRejectsUnknownOrInvalidActions()
    {
        var control = new FakeLevel(_ => { });
        var registry = new LevelActionRegistry([new("custom", _ => control, ValidateParameters: action =>
            action.Maximum == 90 ? "The custom endpoint cannot reach 90%." : null)]);

        Assert.Same(control, registry.Open(new("custom")));
        Assert.Throws<NotSupportedException>(() => registry.Resolve("missing"));
        Assert.Contains("minimum", Assert.Throws<ArgumentException>(() =>
            registry.Resolve(new ActionConfig("custom") { Minimum = -1 })).Message);
        Assert.Contains("custom endpoint", Assert.Throws<ArgumentException>(() =>
            registry.Resolve(new ActionConfig("custom") { Maximum = 90 })).Message);
        Assert.Throws<ArgumentException>(() => new LevelActionRegistry([new("custom", _ => control), new("custom", _ => control)]));
    }

    [Fact]
    public void ResolverUsesLandingZoneDirectionAndAllConfiguredOverrides()
    {
        var hardware = new Hardware();
        var resolver = new GestureBindingResolver(hardware.Registry);
        var config = PadXConfiguration.CreateDefault();
        config = config with { Global = config.Global with
        {
            Sensitivity = new(Brightness: 100, Volume: 150),
            Feedback = new() { Enabled = false }
        } };
        var fallback = new GestureBinding(GestureKind.Slide, new("brightness"));
        var higher = new GestureBinding(GestureKind.Slide, new ActionConfig("volume") { Minimum = 20, Maximum = 70 })
        {
            Direction = GestureDirection.Up,
            Feedback = new() { Theme = FeedbackTheme.Light, DurationMilliseconds = 600 }
        };
        var zone = config.DefaultProfile.Zones[1] with { Bindings = [fallback, higher], Sensitivity = new(Volume: 350) };
        var profile = config.DefaultProfile with { Zones = [zone], Sensitivity = new(Brightness: 250, Volume: 300) };
        var gesture = new GestureEvent("right", GestureKind.Slide, -0.05) { Direction = GestureDirection.Up };
        var result = Assert.IsType<ResolvedBinding>(resolver.Resolve(config, profile, zone, gesture));
        Assert.Equal(("right", GestureKind.Slide, GestureDirection.Up, "volume"), (result.ZoneId, result.Gesture, result.Direction, result.Action.Type));
        Assert.Equal(((int?)20, (int?)70, 350d), (result.Action.Minimum, result.Action.Maximum, result.Sensitivity));
        Assert.Same(higher.Feedback, result.Feedback);
        Assert.True(result.LockCursor);

        var down = Assert.IsType<ResolvedBinding>(resolver.Resolve(config, profile, zone, gesture with { Direction = GestureDirection.Down }));
        Assert.Equal("brightness", down.Action.Type);
        Assert.Equal(250, down.Sensitivity);
        Assert.False(down.Feedback.Enabled);

        var disabled = zone with { Bindings = [fallback, higher with { Enabled = false }] };
        Assert.Null(resolver.Resolve(config, profile with { Zones = [disabled] }, disabled, gesture));
        Assert.Null(resolver.Resolve(config, profile, zone, gesture with { ZoneId = "left" }));
    }

    [Theory]
    [InlineData(0.1, "brightness")]
    [InlineData(0.9, "volume")]
    public async Task DefaultsReproduceExistingSlideActions(double x, string type)
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
        Slide(engine, 0, x);

        Assert.Equal((type, 60), await hardware.NextWrite());
        Assert.Equal(new LevelFeedback(type, 60), await hardware.NextFeedback());
    }

    [Fact]
    public async Task FullscreenFinishesActiveSlideAndResumesOnlyAfterSuppressedContactLifts()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
        var gestures = new List<GestureEvent>();
        engine.GestureFired += gestures.Add;
        engine.ProcessFrame(Frame(0, .08, .60));
        engine.ProcessFrame(Frame(20, .08, .55));
        engine.SetForegroundFullscreen(true);
        engine.ProcessFrame(Frame(40, .08, .53));
        engine.ProcessFrame(Frame(60, .08, .53, false));
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        var count = gestures.Count;
        engine.ProcessFrame(Frame(100, .08, .60));
        engine.ProcessFrame(Frame(120, .08, .55));
        engine.SetForegroundFullscreen(false);
        engine.ProcessFrame(Frame(140, .08, .50));
        engine.ProcessFrame(Frame(160, .08, .50, false));
        Assert.Equal(count, gestures.Count);
        Slide(engine, 200, .08);
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task DisabledFullscreenPreferenceDoesNotSuppressNewContacts()
    {
        var cfg = PadXConfiguration.CreateDefault();
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(cfg with { Global = cfg.Global with { PauseInFullscreen = false } }, runner);
        engine.SetForegroundFullscreen(true);
        Slide(engine, 0, .08);
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Theory]
    [InlineData(GestureDirection.Up, -1, 51, 57, 60)]
    [InlineData(GestureDirection.Down, 1, 49, 43, 40)]
    public async Task SavedLeftVolumeBindingKeepsSlidingThroughAnUnchangedHardwareStep(
        GestureDirection direction, int sign, int firstRequest, int laterRequest, int confirmedLevel)
    {
        var directory = Directory.CreateTempSubdirectory("padx-left-volume-");
        try
        {
            var service = new ConfigurationService(new FileConfigurationStorage(directory.FullName));
            var initial = PadXConfiguration.CreateDefault();
            var left = initial.DefaultProfile.Zones[0];
            var volume = new GestureBinding(GestureKind.Slide, new("volume")
            {
                Minimum = 10, Maximum = 90, Sensitivity = 480, LockCursor = false
            }) { Direction = direction };
            var draft = initial with { DefaultProfile = initial.DefaultProfile with
            {
                Zones = [left with { Bindings = [.. left.Bindings, volume] }, initial.DefaultProfile.Zones[1]]
            } };
            Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(draft)).Status);
            var loaded = await RuntimeConfiguration.LoadAsync(service);
            Assert.Equal(ConfigurationStatus.Success, loaded.StoreResult.Status);
            Assert.Equal(volume, loaded.Configuration.DefaultProfile.Zones[0].Bindings[1]);

            var hardware = new Hardware { VolumeReadback = requested => (int)Math.Round(requested / 10d) * 10 };
            await using var runner = hardware.CreateRunner();
            var engine = new PadXEngine(loaded.Configuration, runner);
            double locked = .5 + .05 * sign;
            engine.ProcessFrame(Frame(0, .08, .5));
            engine.ProcessFrame(Frame(20, .08, locked));
            engine.ProcessFrame(Frame(30, .08, locked + .002 * sign));
            Assert.Equal(("volume", firstRequest), await hardware.NextWrite());
            engine.ProcessFrame(Frame(40, .08, locked + .014 * sign));
            Assert.Equal(("volume", laterRequest), await hardware.NextWrite());
            Assert.Equal(new LevelFeedback("volume", confirmedLevel), await hardware.NextFeedback());
            engine.ProcessFrame(Frame(50, .08, locked + .014 * sign, false));
            Assert.False(hardware.Errors.Reader.TryRead(out _));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task DisabledZonesAreSkippedAndOverlapKeepsTheFirstEnabledZone()
    {
        var config = PadXConfiguration.CreateDefault();
        var left = config.DefaultProfile.Zones[0];
        var overlapping = left with
        {
            Geometry = left.Geometry with { Id = "overlap" },
            Bindings = [new(GestureKind.Slide, new("volume"))]
        };
        config = config with { DefaultProfile = config.DefaultProfile with
        {
            Zones = [left with { Enabled = false }, overlapping, left with { Geometry = left.Geometry with { Id = "fallback" } }]
        } };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(config, runner);
        var emitted = new List<GestureEvent>();
        engine.GestureFired += emitted.Add;

        Slide(engine, 0, 0.1);

        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.All(emitted, gesture => Assert.Equal("overlap", gesture.ResolvedBinding?.ZoneId));
    }

    [Fact]
    public async Task ReversalKeepsTheActionSelectedByTheInitialSlideDirection()
    {
        var config = RightBindings(
            new GestureBinding(GestureKind.Slide, new("brightness")) { Direction = GestureDirection.Up },
            new GestureBinding(GestureKind.Slide, new("volume")) { Direction = GestureDirection.Down });
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(config, runner);
        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        engine.ProcessFrame(Frame(20, 0.9, 0.55));
        engine.ProcessFrame(Frame(30, 0.9, 0.53));
        Assert.Equal(("brightness", 60), await hardware.NextWrite());

        engine.ProcessFrame(Frame(40, 0.9, 0.55));
        engine.ProcessFrame(Frame(50, 0.9, 0.55, false));
        Assert.Equal(("brightness", 50), await hardware.NextWrite());
    }

    [Fact]
    public async Task ChangingConfigurationCannotChangeAContactThatHasAlreadyLanded()
    {
        var config = PadXConfiguration.CreateDefault();
        var updatedFeedback = new FeedbackConfiguration
        {
            DurationMilliseconds = 1800, Width = 310, Position = FeedbackPosition.TopCenter
        };
        var binding = new GestureBinding(GestureKind.Slide, new ActionConfig("brightness") { Sensitivity = 960 })
        {
            Feedback = updatedFeedback
        };
        var right = config.DefaultProfile.Zones[1];
        var updated = config with
        {
            ApplicationProfiles = [new("editor", "Editor",
                [right with { Geometry = right.Geometry with { X = 0.72, Width = 0.12 }, Bindings = [binding] }])
            { ApplicationRules = [new("editor.exe")] }]
        };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(config, runner, new EditorForeground());
        var manager = new PadXConfigurationManager(
            new ConfigurationService(new FileConfigurationStorage(Path.GetTempPath())), engine);
        var profiles = new List<string?>();
        engine.GestureFired += gesture =>
        {
            if (gesture.ResolvedBinding is { } resolved)
                profiles.Add(resolved.ProfileId);
        };

        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        Assert.Equal(ConfigurationStatus.Success, manager.Apply(updated).Status);
        engine.ProcessFrame(Frame(20, 0.9, 0.55));
        engine.ProcessFrame(Frame(30, 0.9, 0.53));
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(new LevelFeedback("volume", 60), await hardware.NextFeedback());
        engine.ProcessFrame(Frame(40, 0.9, 0.51));
        engine.ProcessFrame(Frame(50, 0.9, 0.51, false));
        Assert.Equal(("volume", 71), await hardware.NextWrite());
        await hardware.NextFeedback();

        Slide(engine, 100, 0.8);
        Assert.Equal(("brightness", 70), await hardware.NextWrite());
        Assert.Equal(new LevelFeedback("brightness", 70) { Settings = updatedFeedback }, await hardware.NextFeedback());
        Assert.Equal(["default", "editor"], profiles.Distinct());
    }

    [Fact]
    public async Task ReloadKeepsCursorLockUntilLiftAndUsesNewSettingsForTheNextContact()
    {
        var hardware = new Hardware();
        var cursor = new FakeCursor();
        await using var runner = hardware.CreateRunner(cursor);
        var config = PadXConfiguration.CreateDefault();
        var engine = new PadXEngine(config, runner);
        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        engine.ProcessFrame(Frame(20, 0.9, 0.55));
        await cursor.Acquired.Task.WaitAsync(Wait);

        var manager = new PadXConfigurationManager(
            new ConfigurationService(new FileConfigurationStorage(Path.GetTempPath())), engine);
        Assert.Equal(ConfigurationStatus.Success,
            manager.Apply(config with { Global = config.Global with { CursorLock = new(false) } }).Status);
        Assert.False(cursor.Released.Task.IsCompleted);
        engine.ProcessFrame(Frame(30, 0.9, 0.53));
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        engine.ProcessFrame(Frame(40, 0.9, 0.53, false));
        Assert.Equal("finger lifted", await cursor.Released.Task.WaitAsync(Wait));

        Slide(engine, 100, 0.9);
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(1, cursor.Acquisitions);
    }

    [Fact]
    public async Task UnregisteredActionReportsAnErrorAndTheNextGestureStillExecutes()
    {
        var writes = Channel.CreateUnbounded<int>();
        var errors = Channel.CreateUnbounded<Exception>();
        var registry = new LevelActionRegistry([new("brightness", _ => new FakeLevel(value => writes.Writer.TryWrite(value)))]);
        await using var runner = new SlideActionRunner(registry, error => errors.Writer.TryWrite(error));
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);

        Slide(engine, 0, 0.9);
        Slide(engine, 100, 0.1);

        Assert.Contains("Unknown PadX level action 'volume'", (await errors.Reader.ReadAsync().AsTask().WaitAsync(Wait)).Message);
        Assert.Equal(60, await writes.Reader.ReadAsync().AsTask().WaitAsync(Wait));
    }

    [Fact]
    public async Task DisabledDirectionalBindingDoesNotFallBackToTheGenericAction()
    {
        var hardware = new Hardware();
        var config = RightBindings(new GestureBinding(GestureKind.Slide, new("volume")),
            new GestureBinding(GestureKind.Slide, new("volume")) { Enabled = false, Direction = GestureDirection.Up });
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(config, runner);
        var gestures = new List<GestureEvent>();
        engine.GestureFired += gestures.Add;

        Slide(engine, 0, 0.9);
        Assert.NotEmpty(gestures);
        Assert.All(gestures, gesture => Assert.Null(gesture.ResolvedBinding));
        Slide(engine, 100, 0.1);

        Assert.Equal(("brightness", 60), await hardware.NextWrite());
    }

    [Fact]
    public async Task FailureReleasesCursorLockAndDoesNotPublishFeedback()
    {
        var hardware = new Hardware { Failing = "volume" };
        var cursor = new FakeCursor();
        await using var runner = hardware.CreateRunner(cursor);
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        engine.ProcessFrame(Frame(20, 0.9, 0.55));
        await cursor.Acquired.Task.WaitAsync(Wait);
        engine.ProcessFrame(Frame(30, 0.9, 0.53));

        Assert.Equal("action failed", await cursor.Released.Task.WaitAsync(Wait));
        Assert.Contains("Unavailable", (await hardware.Errors.Reader.ReadAsync().AsTask().WaitAsync(Wait)).Message);
        engine.ProcessFrame(Frame(40, 0.9, 0.53, false));
        Slide(engine, 100, 0.1);
        Assert.Equal(new LevelFeedback("brightness", 60), await hardware.NextFeedback());
    }

    [Fact]
    public async Task BindingCanDisableFeedbackWithoutDisablingTheAction()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(RightBindings(new GestureBinding(GestureKind.Slide, new("volume"))
        {
            Feedback = new() { Enabled = false }
        }), runner);
        Slide(engine, 0, 0.9);
        Slide(engine, 100, 0.1);

        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(new LevelFeedback("brightness", 60), await hardware.NextFeedback());
    }

    [Fact]
    public async Task InvalidOrMissingStartupSettingsUseDefaultsWithoutWritingThem()
    {
        var directory = Directory.CreateTempSubdirectory("padx-startup-");
        try
        {
            var store = new FileConfigurationStorage(directory.FullName);
            var service = new ConfigurationService(store);
            var missing = await RuntimeConfiguration.LoadAsync(service);
            Assert.Equal(ConfigurationStatus.NotFound, missing.StoreResult.Status);
            Assert.False(File.Exists(store.PrimaryPath));

            const string damaged = "{ bad";
            await File.WriteAllTextAsync(store.PrimaryPath, damaged);
            var invalid = await RuntimeConfiguration.LoadAsync(service);
            Assert.Equal(ConfigurationStatus.RecoveryRequired, invalid.StoreResult.Status);
            Assert.Equal(damaged, await File.ReadAllTextAsync(store.PrimaryPath));
            Assert.Equal("brightness", invalid.Configuration.DefaultProfile.Zones[0].Bindings[0].Action.Type);
            Assert.Equal("volume", invalid.Configuration.DefaultProfile.Zones[1].Bindings[0].Action.Type);

            Assert.Equal(ConfigurationStatus.Success, (await service.InitializeDefaultAsync()).Status);
            var customized = RightBindings(new GestureBinding(GestureKind.Slide, new("brightness")));
            Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(customized)).Status);
            var loaded = await RuntimeConfiguration.LoadAsync(service);
            Assert.Equal(ConfigurationStatus.Success, loaded.StoreResult.Status);
            Assert.Equal("brightness", loaded.Configuration.DefaultProfile.Zones[1].Bindings[0].Action.Type);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(GestureDirection.Left, LevelOperation.Increase, 60)]
    [InlineData(GestureDirection.Left, LevelOperation.Decrease, 40)]
    [InlineData(GestureDirection.Right, LevelOperation.Increase, 60)]
    [InlineData(GestureDirection.Right, LevelOperation.Decrease, 40)]
    [InlineData(GestureDirection.Up, LevelOperation.Increase, 60)]
    [InlineData(GestureDirection.Down, LevelOperation.Decrease, 40)]
    [InlineData(GestureDirection.Up, LevelOperation.Decrease, 40)]
    [InlineData(GestureDirection.Down, LevelOperation.Increase, 60)]
    [InlineData(GestureDirection.Right, null, 40)]
    [InlineData(GestureDirection.Left, null, 60)]
    public async Task DirectionalOperationControlsLevelAndReversal(GestureDirection direction, LevelOperation? operation, int target)
    {
        var horizontal = direction is GestureDirection.Left or GestureDirection.Right;
        var sign = direction is GestureDirection.Left or GestureDirection.Up ? -1 : 1;
        var action = horizontal ? "volume" : "brightness";
        var defaults = PadXConfiguration.CreateDefault();
        var binding = new GestureBinding(GestureKind.Slide, new(action)) { Direction = direction, Operation = operation };
        var zone = new ZoneConfiguration(new("test", 0, 0, horizontal ? 1 : .2, horizontal ? .2 : 1), "Test", [binding]);
        var config = defaults with { DefaultProfile = defaults.DefaultProfile with { Zones = [zone] } };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(config, runner);
        void Move(int time, double distance) => engine.ProcessFrame(horizontal
            ? Frame(time, .5 + distance * sign, .1) : Frame(time, .1, .5 + distance * sign));
        Move(0, 0);
        Move(10, .05);
        Move(20, .07);
        Assert.Equal((action, target), await hardware.NextWrite());
        Assert.Equal(new LevelFeedback(action, target), await hardware.NextFeedback());
        Move(30, .05);
        Assert.Equal((action, 50), await hardware.NextWrite());
    }

    [Fact]
    public void OperationsRequireADirectionalLevelBinding()
    {
        var binding = new GestureBinding(GestureKind.Slide, new("volume")) { Operation = LevelOperation.Increase };
        foreach (var invalid in new[]
        {
            binding, binding with { Gesture = GestureKind.Tap },
            binding with { Direction = GestureDirection.Up, Action = new("none"), Enabled = false },
            binding with { Direction = GestureDirection.Up, Operation = (LevelOperation)99 }
        })
            Assert.Contains(ConfigurationValidator.Validate(RightBindings(invalid)), error => error.Path.EndsWith(".operation"));
    }

    [Fact]
    public async Task ConfigurationPreviewIsLatchedUntilReleaseAndNeverExecutesThePreviewedAction()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
        engine.RequestPreview(true);
        Assert.True(engine.PreviewReady);
        engine.ProcessFrame(Frame(0, .1, .6));
        Assert.Equal("left", engine.ContactState.Landing);
        engine.RequestPreview(false);
        engine.ProcessFrame(Frame(20, .1, .55));
        engine.ProcessFrame(Frame(40, .1, .51));
        engine.ProcessFrame(Frame(60, .1, .51, false));
        Slide(engine, 120, .9);
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        engine.ProcessFrame(Frame(200, .1, .6));
        engine.ProcessFrame(new(Start.AddMilliseconds(210), [new(1, .1, .6, true, true), new(2, .2, .6, true, true)]));
        Assert.Equal("second finger", engine.ContactState.Cancellation);
    }

    [Fact]
    public async Task HorizontalVolumeAndBrightnessAssignmentsStayIndependent()
    {
        var defaults = PadXConfiguration.CreateDefault();
        var horizontal = new ZoneConfiguration(new("bar", 0, 0, 1, .2), "Bar",
        [
            new(GestureKind.Slide, new("volume")) { Direction = GestureDirection.Left, Operation = LevelOperation.Decrease },
            new(GestureKind.Slide, new("brightness")) { Direction = GestureDirection.Right, Operation = LevelOperation.Increase }
        ]);
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(defaults with { DefaultProfile = defaults.DefaultProfile with { Zones = [horizontal] } }, runner);
        foreach (var sign in new[] { -1, 1 })
        {
            var time = sign == -1 ? 0 : 100;
            engine.ProcessFrame(Frame(time, .5, .1));
            engine.ProcessFrame(Frame(time + 10, .5 + sign * .05, .1));
            engine.ProcessFrame(Frame(time + 20, .5 + sign * .07, .1));
            engine.ProcessFrame(Frame(time + 30, .5 + sign * .07, .1, false));
            Assert.Equal(sign < 0 ? ("volume", 40) : ("brightness", 60), await hardware.NextWrite());
        }
    }

    [Fact]
    public async Task RepeatedLiveEditsKeepTheLandingActionUntilLift()
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var volume = PadXConfiguration.CreateDefault();
        var brightness = RightBindings(new GestureBinding(GestureKind.Slide, new ActionConfig("brightness")));
        var engine = new PadXEngine(volume, runner);
        for (var i = 0; i < 100; i++)
        {
            int t = i * 100;
            engine.ProcessFrame(Frame(t, .9, .6));
            engine.ApplyConfiguration(i % 2 == 0 ? brightness : volume);
            engine.ProcessFrame(Frame(t + 20, .9, .55));
            engine.ProcessFrame(Frame(t + 30, .9, .53));
            engine.ProcessFrame(Frame(t + 40, .9, .53, false));
            Assert.Equal((i % 2 == 0 ? "volume" : "brightness", 60), await hardware.NextWrite());
        }
        engine.Shutdown();
        Assert.Equal(0, runner.RejectedActions);
    }

    private static PadXConfiguration RightBindings(params GestureBinding[] bindings)
    {
        var defaults = PadXConfiguration.CreateDefault();
        return defaults with { DefaultProfile = defaults.DefaultProfile with
        {
            Zones = [defaults.DefaultProfile.Zones[0], defaults.DefaultProfile.Zones[1] with { Bindings = bindings }]
        } };
    }

    private static ContactFrame Frame(int milliseconds, double x, double y, bool down = true) =>
        new(Start.AddMilliseconds(milliseconds), [new(1, x, y, down, true)]);

    private sealed class EditorForeground : IForegroundApplicationProvider
    {
        public string GetForegroundExecutable() => "editor.exe";
    }

    [Theory]
    [InlineData(.08, "brightness")]
    [InlineData(.92, "volume")]
    public async Task ReleaseAndLandingInOneFrameStartFreshLevelSlide(double x, string action)
    {
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
        int frames = 0;
        engine.FrameReceived += _ => frames++;
        engine.ProcessFrame(Frame(0, x, .6));
        engine.ProcessFrame(Frame(10, x, .54));
        var up = Frame(20, x, .54, false);
        var landing = new Contact(7, x, .55, true, true);
        engine.ProcessFrame(new ContactFrame(up.Timestamp, [landing, up.Contacts[0]]));
        engine.ProcessFrame(new ContactFrame(up.Timestamp.AddMilliseconds(8), [landing with { Y = .58 }]));
        engine.ProcessFrame(new ContactFrame(up.Timestamp.AddMilliseconds(16), [landing with { Y = .60 }]));
        Assert.Equal((action, 40), await hardware.NextWrite());
        Assert.Equal(5, frames);
        engine.Shutdown();
    }

    private static void Slide(PadXEngine engine, int time, double x)
    {
        engine.ProcessFrame(Frame(time, x, 0.6));
        engine.ProcessFrame(Frame(time + 20, x, 0.55));
        engine.ProcessFrame(Frame(time + 30, x, 0.53));
        engine.ProcessFrame(Frame(time + 40, x, 0.53, false));
    }

    private sealed class Hardware
    {
        private readonly Channel<(string, int)> writes = Channel.CreateUnbounded<(string, int)>();
        private readonly Channel<LevelFeedback> feedback = Channel.CreateUnbounded<LevelFeedback>();
        public Channel<Exception> Errors { get; } = Channel.CreateUnbounded<Exception>();
        public string? Failing { get; init; }
        public Func<int, int>? VolumeReadback { get; init; }
        public LevelActionRegistry Registry { get; }

        public Hardware()
        {
            Registry = new LevelActionRegistry(new[] { "volume", "brightness" }.Select(
                type => new LevelActionRegistration(type, _ => new FakeLevel(percent =>
                {
                    if (type == Failing)
                        throw new InvalidOperationException("Unavailable");
                    writes.Writer.TryWrite((type, percent));
                }, type == "volume" ? VolumeReadback : null), LockCursorByDefault: true)));
        }

        public SlideActionRunner CreateRunner(ICursorLock? cursor = null) =>
            new(Registry, ex => Errors.Writer.TryWrite(ex), cursorLock: cursor, feedback: item => feedback.Writer.TryWrite(item));
        public Task<(string, int)> NextWrite() => writes.Reader.ReadAsync().AsTask().WaitAsync(Wait);
        public Task<LevelFeedback> NextFeedback() => feedback.Reader.ReadAsync().AsTask().WaitAsync(Wait);
    }

    private sealed class FakeLevel(Action<int> write, Func<int, int>? readback = null) : ILevelControl
    {
        private int level = 50;
        public int ReadLevel() => level;
        public LevelChange SetLevel(int percent)
        {
            write(percent);
            var before = level;
            level = readback?.Invoke(percent) ?? percent;
            return new(before, level);
        }
        public void Dispose() { }
    }

    private sealed class FakeCursor : ICursorLock
    {
        public int Acquisitions { get; private set; }
        public TaskCompletionSource Acquired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ICursorLockLease Acquire(long expiresAt)
        {
            Acquisitions++;
            Acquired.TrySetResult();
            return new Lease(Released);
        }

        private sealed class Lease(TaskCompletionSource<string> released) : ICursorLockLease
        {
            public void Renew(long expiresAt) { }
            public void Release(string reason) => released.TrySetResult(reason);
        }
    }
}
