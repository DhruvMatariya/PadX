using System.Threading.Channels;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class GestureActionTests
{
    private static GestureBinding Tap(string key, GestureKind kind = GestureKind.Tap) =>
        new(kind, new(ActionConfig.ShortcutType) { Shortcut = new(key, "Ctrl") });

    private static GestureBinding History => new(GestureKind.Slide, new(ActionConfig.ClipboardType)
        { Sensitivity = 10 }) { Direction = GestureDirection.Up };

    private static PadXConfiguration Config(params GestureBinding[] bindings)
    {
        var defaults = PadXConfiguration.CreateDefault();
        var profile = defaults.DefaultProfile;
        return defaults with
        {
            Global = defaults.Global with { ClipboardHistoryEnabled = true },
            DefaultProfile = profile with { Zones = [profile.Zones[0] with { Bindings = bindings }] }
        };
    }

    private static ContactFrame Frame(int ms, double y = .6, bool down = true) =>
        new(DateTimeOffset.UnixEpoch.AddMilliseconds(ms), [new Contact(1, .08, y, down, true)]);

    [Fact]
    public async Task ClipboardHandoffCommitsOldFingerAndImmediatelyOpensNewSession()
    {
        var fake = new Fake();
        await using var runner = fake.Runner();
        var engine = new PadXEngine(Config(History), runner);
        engine.ProcessFrame(Frame(0));
        engine.ProcessFrame(Frame(10, .54));
        Assert.Equal("opened", await fake.Next());
        var up = Frame(20, .444, false);
        var next = new Contact(2, .08, .45, true, true);
        engine.ProcessFrame(new ContactFrame(up.Timestamp, [up.Contacts[0], next]));
        engine.ProcessFrame(new ContactFrame(up.Timestamp.AddMilliseconds(8), [next with { Y = .42 }]));
        Assert.Equal("closed", await fake.Next());
        Assert.Equal(-1, fake.Final!.Value, 6);
        Assert.Equal("opened", await fake.Next());
        engine.Shutdown();
    }

    private sealed class Fake : IGestureActions, IClipboardGesture, IForegroundApplicationProvider
    {
        public string? Application;
        public string? GetForegroundExecutable() => Application;
        public readonly Channel<string> Events = Channel.CreateUnbounded<string>();
        public double? Final;
        public bool Fail;
        public SlideActionRunner Runner() => new(_ => throw new InvalidOperationException(),
            error => Events.Writer.TryWrite(error.ToString())) { GestureActions = this };
        public Task<string> Next() => Events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        public void Send(KeyboardShortcut shortcut) => Events.Writer.TryWrite(shortcut.ToString());
        public Task<IClipboardGesture> OpenClipboardAsync(CancellationToken cancellation)
        {
            if (Fail)
                throw new InvalidOperationException("sensitive preview");
            Events.Writer.TryWrite("opened");
            return Task.FromResult<IClipboardGesture>(this);
        }
        public Task MoveAsync(double offset, CancellationToken cancellation) => Task.CompletedTask;
        public Task CommitAsync(double offset, CancellationToken cancellation)
        {
            Final = offset;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            Events.Writer.TryWrite("closed");
            return ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData("C", "Ctrl+Ctrl")]
    [InlineData("L", "Win")]
    [InlineData("Delete", "Alt+Ctrl")]
    [InlineData("Ctrl", "Shift")]
    [InlineData("", "")]
    [InlineData("F25", "")]
    [InlineData("B", "Control")]
    public void InvalidAssignmentsAreRejected(string key, string modifiers)
    {
        var binding = new GestureBinding(GestureKind.Tap, new(ActionConfig.ShortcutType)
            { Shortcut = new(key, modifiers) });
        Assert.NotEmpty(ConfigurationValidator.Validate(Config(binding)));
    }

    [Fact]
    public void PartialDispatchReleasesModifiersInReverseOrder()
    {
        var calls = new List<(int, bool)>();
        Assert.Throws<InvalidOperationException>(() => new KeyboardShortcut("S", "Ctrl+Shift").Dispatch(
            _ => false, (code, down) => { calls.Add((code, down)); return code != 83; }));
        Assert.Equal([(17, true), (16, true), (83, true), (16, false), (17, false)], calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingTapExecutesExactlyOnceEvenWithoutAnotherFrame(bool twice)
    {
        var fake = new Fake();
        await using var runner = fake.Runner();
        var engine = new PadXEngine(Config(Tap("C"), Tap("S", GestureKind.DoubleTap)), runner);
        engine.ProcessFrame(Frame(0));
        engine.ProcessFrame(Frame(40, down: false));
        Assert.False(fake.Events.Reader.TryPeek(out _));
        if (twice)
        {
            engine.ProcessFrame(Frame(110));
            engine.ProcessFrame(Frame(150, down: false));
        }
        Assert.Equal(twice ? "Ctrl+S" : "Ctrl+C", await fake.Next());
        await Task.Delay(350);
        Assert.False(fake.Events.Reader.TryPeek(out _));
    }

    [Theory]
    [InlineData("practice")]
    [InlineData("fullscreen")]
    [InlineData("disabled")]
    [InlineData("unassigned")]
    [InlineData("cancel")]
    [InlineData("fault")]
    [InlineData("profile")]
    [InlineData("reset")]
    public async Task TapUsesLandingProfileAndHonorsSuppression(string mode)
    {
        var fake = new Fake { Application = "editor.exe" };
        await using var runner = fake.Runner();
        var config = Config(Tap("C"));
        var local = mode switch
        {
            "disabled" => Tap("V") with { Enabled = false },
            "unassigned" => new GestureBinding(GestureKind.Tap, new("none")) { Enabled = false },
            _ => Tap("V")
        };
        var app = Config(local).DefaultProfile with { Id = "edit", DisplayName = "Editor", ApplicationRules = [new("editor.exe")] };
        var engine = new PadXEngine(config with { ApplicationProfiles = [app] }, runner, fake);
        engine.SetPracticeMode(mode == "practice");
        engine.SetForegroundFullscreen(mode == "fullscreen");
        engine.ProcessFrame(Frame(0));
        Assert.False(fake.Events.Reader.TryPeek(out _));
        fake.Application = null;
        if (mode == "cancel")
            engine.ProcessFrame(null);
        if (mode == "fault")
            engine.ReportInputFault();
        if (mode == "reset")
            engine.ResetInput();
        engine.ProcessFrame(Frame(50, down: false));
        if (mode == "profile")
            Assert.Equal("Ctrl+V", await fake.Next());
        engine.SetPracticeMode(false);
        engine.SetForegroundFullscreen(false);
        engine.ProcessFrame(Frame(500));
        engine.ProcessFrame(Frame(550, down: false));
        Assert.Equal("Ctrl+C", await fake.Next());
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("loss")]
    [InlineData("practice")]
    public async Task DeferredSingleIsRevokedBeforeTimeout(string mode)
    {
        var fake = new Fake();
        await using var runner = fake.Runner();
        var engine = new PadXEngine(Config(Tap("C"), Tap("S", GestureKind.DoubleTap)), runner);
        engine.ProcessFrame(Frame(0));
        engine.ProcessFrame(Frame(40, down: false));
        if (mode == "pause")
            engine.SetPaused(true);
        else if (mode == "practice")
            engine.SetPracticeMode(true);
        else
            engine.ReportInputFault();
        await Task.Delay(400);
        Assert.False(fake.Events.Reader.TryPeek(out _));
    }

    [Theory]
    [InlineData("lift")]
    [InlineData("second")]
    [InlineData("loss")]
    [InlineData("shutdown")]
    [InlineData("failure")]
    public async Task ClipboardSessionUsesReleasePositionOrDiscardsSelection(string mode)
    {
        var fake = new Fake { Fail = mode == "failure" };
        await using var runner = fake.Runner();
        var engine = new PadXEngine(Config(History), runner);
        engine.ProcessFrame(Frame(0));
        engine.ProcessFrame(Frame(50, .5));
        var opened = await fake.Next();
        if (fake.Fail)
        {
            Assert.Contains("failed", opened);
            Assert.DoesNotContain("sensitive preview", opened);
            engine.ResetInput();
            return;
        }
        Assert.Equal("opened", opened);
        engine.ProcessFrame(Frame(80, .3));
        switch (mode)
        {
            case "lift": engine.ProcessFrame(Frame(100, .404, false)); break;
            case "second": engine.ProcessFrame(new ContactFrame(Frame(100).Timestamp,
                [new Contact(1, .08, .3, true, true), new Contact(2, .1, .4, true, true)])); break;
            case "loss": engine.ReportInputFault(); break;
            default: engine.Shutdown(); break;
        }
        Assert.Equal("closed", await fake.Next());
        if (mode == "lift")
            Assert.Equal(-1, fake.Final!.Value, 6);
        else
            Assert.Null(fake.Final);
    }

    [Theory]
    [InlineData(GestureDirection.Left, null, -1)]
    [InlineData(GestureDirection.Right, null, 1)]
    [InlineData(GestureDirection.Left, LevelOperation.Increase, 1)]
    [InlineData(GestureDirection.Right, LevelOperation.Decrease, -1)]
    [InlineData(GestureDirection.Up, LevelOperation.Increase, 1)]
    [InlineData(GestureDirection.Down, LevelOperation.Decrease, -1)]
    public async Task ClipboardUsesChosenDirectionAndFinalAxisPosition(GestureDirection direction,
        LevelOperation? operation, int expected)
    {
        var horizontal = direction is GestureDirection.Left or GestureDirection.Right;
        var sign = direction is GestureDirection.Left or GestureDirection.Up ? -1 : 1;
        var config = Config(History with { Direction = direction, Operation = operation });
        var profile = config.DefaultProfile;
        if (horizontal)
            config = config with { DefaultProfile = profile with
                { Zones = [profile.Zones[0] with { Geometry = new Zone("top", 0, 0, 1, .15) }] } };
        var fake = new Fake();
        await using var runner = fake.Runner();
        var engine = new PadXEngine(config, runner);
        void Sample(int ms, double travel, bool down = true)
        {
            var position = .5 + sign * travel;
            engine.ProcessFrame(new ContactFrame(Frame(ms).Timestamp,
                [new Contact(1, horizontal ? position : .08, horizontal ? .08 : position, down, true)]));
        }
        Sample(0, 0);
        Sample(20, .1);
        Assert.Equal("opened", await fake.Next());
        Sample(40, .3);
        Sample(60, .24);
        Sample(80, .196, false);
        Assert.Equal("closed", await fake.Next());
        Assert.Equal(expected, fake.Final!.Value, 6);
    }

    [Fact]
    public async Task ClipboardRequiresOptInAndCompatibleZoneAxis()
    {
        Assert.NotEmpty(ConfigurationValidator.Validate(Config(History with { Direction = GestureDirection.Left })));
        var fake = new Fake();
        await using var runner = fake.Runner();
        var engine = new PadXEngine(Config(History, Tap("C")) with { Global = new() }, runner);
        engine.ProcessFrame(Frame(0));
        engine.ProcessFrame(Frame(50, .4));
        engine.ProcessFrame(Frame(100, .4, false));
        engine.ProcessFrame(Frame(200));
        engine.ProcessFrame(Frame(250, down: false));
        Assert.Equal("Ctrl+C", await fake.Next());
    }
}
