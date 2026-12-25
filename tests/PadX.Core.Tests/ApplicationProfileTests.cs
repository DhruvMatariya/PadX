using System.Threading.Channels;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class ApplicationProfileTests
{
    private static readonly DateTimeOffset Origin = DateTimeOffset.UnixEpoch;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("EDITOR.EXE", "first")]
    [InlineData("notes.exe", "first")]
    [InlineData("other.exe", "second")]
    [InlineData("editor", "default")]
    [InlineData("C:/tools/editor.exe", "default")]
    [InlineData("unknown.exe", "default")]
    [InlineData(null, "default")]
    public void ResolvesExactExecutableNamesAndUsesTheFirstEnabledMatchingProfile(string? executable, string expected)
    {
        var config = PadXConfiguration.CreateDefault() with
        {
            ApplicationProfiles =
            [
                App("disabled", "editor.exe") with { Enabled = false },
                App("first", "editor.exe", "notes.exe"),
                App("second", "other.exe", "editor.exe")
            ]
        };

        Assert.Equal(expected, ApplicationProfileResolver.Resolve(config, executable).Id);
    }

    [Fact]
    public async Task FocusChangesBeforeAndAfterLockApplyOnlyOnTheNextLanding()
    {
        var provider = new Foreground { Executable = "EDITOR.EXE" };
        var editor = App("editor", "editor.exe");
        var player = App("player", "player.exe") with
        {
            Zones = [new(new("middle", 0.3, 0, 0.2, 1), "Middle",
                [new(GestureKind.Slide, new ActionConfig("volume") { Sensitivity = 960 })])]
        };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault() with { ApplicationProfiles = [editor, player] },
            runner, provider);
        var gestures = new List<GestureEvent>();
        engine.GestureFired += gestures.Add;

        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        provider.Executable = "player.exe";
        engine.ProcessFrame(Frame(10, 0.9, 0.55));
        engine.ProcessFrame(Frame(20, 0.9, 0.53));
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        provider.Executable = "unknown.exe";
        engine.ProcessFrame(Frame(30, 0.9, 0.55));
        Assert.Equal(("brightness", 50), await hardware.NextWrite());
        engine.ProcessFrame(Frame(40, 0.9, 0.55, false));

        Assert.All(gestures, gesture => Assert.Equal("editor", gesture.ResolvedBinding?.ProfileId));
        Assert.Equal(1, provider.Queries);
        provider.Executable = "player.exe";
        gestures.Clear();
        Swipe(engine, 100, 0.4);
        Assert.Equal(("volume", 70), await hardware.NextWrite());
        Assert.All(gestures, gesture =>
        {
            Assert.Equal("player", gesture.ResolvedBinding?.ProfileId);
            Assert.Equal("middle", gesture.ZoneId);
        });
        Assert.Equal(2, provider.Queries);
    }

    [Theory]
    [InlineData("unbound")]
    [InlineData("disabled binding")]
    [InlineData("disabled zone")]
    public async Task ASelectedProfileDoesNotInheritMissingOrDisabledActions(string scenario)
    {
        var provider = new Foreground { Executable = "editor.exe" };
        var profile = App("editor", "editor.exe");
        var zone = profile.Zones[0];
        zone = scenario switch
        {
            "unbound" => zone with { Bindings = [] },
            "disabled binding" => zone with { Bindings = [zone.Bindings[0] with { Enabled = false }] },
            _ => zone with { Enabled = false }
        };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var config = PadXConfiguration.CreateDefault() with { ApplicationProfiles = [profile with { Zones = [zone] }] };
        var engine = new PadXEngine(config, runner, provider);
        var gestures = new List<GestureEvent>();
        engine.GestureFired += gestures.Add;

        Swipe(engine, 0, 0.9);
        Assert.DoesNotContain(gestures, gesture => gesture.ResolvedBinding is not null);
        provider.Executable = "unknown.exe";
        Swipe(engine, 100, 0.9);

        Assert.Equal(("volume", 60), await hardware.NextWrite());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExitedOrUnreadableProcessFallsBackWithoutReusingThePreviousProfile(bool accessDenied)
    {
        var provider = new Foreground { Executable = "editor.exe" };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault() with
        {
            ApplicationProfiles = [App("editor", "editor.exe")]
        }, runner, provider);

        Swipe(engine, 0, 0.9);
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        provider.Executable = null;
        provider.AccessDenied = accessDenied;
        Swipe(engine, 100, 0.9);
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(2, provider.Queries);
    }

    [Fact]
    public async Task CancelledContactKeepsTheNewProfileFromTakingOverUntilAnotherLanding()
    {
        var provider = new Foreground { Executable = "editor.exe" };
        var hardware = new Hardware();
        await using var runner = hardware.CreateRunner();
        var engine = new PadXEngine(PadXConfiguration.CreateDefault() with
        {
            ApplicationProfiles = [App("editor", "editor.exe")]
        }, runner, provider);

        engine.ProcessFrame(Frame(0, 0.9, 0.6));
        engine.ProcessFrame(Frame(10, 0.9, 0.55));
        engine.ProcessFrame(Frame(20, 0.9, 0.53));
        Assert.Equal(("brightness", 60), await hardware.NextWrite());
        provider.Executable = "unknown.exe";
        engine.ProcessFrame(new ContactFrame(Origin.AddMilliseconds(30),
            [new(1, 0.9, 0.53, true, true), new(2, 0.95, 0.6, true, true)]));
        engine.ProcessFrame(Frame(40, 0.9, 0.48));
        engine.ProcessFrame(Frame(50, 0.9, 0.48, false));
        Assert.Equal(1, provider.Queries);

        Swipe(engine, 100, 0.9);
        Assert.Equal(("volume", 60), await hardware.NextWrite());
        Assert.Equal(2, provider.Queries);
    }

    private static ProfileConfiguration App(string id, params string[] rules) =>
        new(id, id, [new(new("right", 0.85, 0, 0.15, 1), "Right", [new(GestureKind.Slide, new("brightness"))])])
        {
            ApplicationRules = rules.Select(rule => new ApplicationMatchRule(rule)).ToArray()
        };

    private static ContactFrame Frame(int milliseconds, double x, double y, bool down = true) =>
        new(Origin.AddMilliseconds(milliseconds), [new(1, x, y, down, true)]);

    private static void Swipe(PadXEngine engine, int time, double x)
    {
        engine.ProcessFrame(Frame(time, x, 0.6));
        engine.ProcessFrame(Frame(time + 10, x, 0.55));
        engine.ProcessFrame(Frame(time + 20, x, 0.53));
        engine.ProcessFrame(Frame(time + 30, x, 0.53, false));
    }

    private sealed class Foreground : IForegroundApplicationProvider
    {
        public string? Executable { get; set; }
        public bool AccessDenied { get; set; }
        public int Queries { get; private set; }

        public string? GetForegroundExecutable()
        {
            Queries++;
            return AccessDenied ? throw new UnauthorizedAccessException() : Executable;
        }
    }

    private sealed class Hardware
    {
        private readonly Channel<(string, int)> updates = Channel.CreateUnbounded<(string, int)>();

        public SlideActionRunner CreateRunner() =>
            new(type => new FakeLevel(value => updates.Writer.TryWrite((type, value))), _ => { });

        public Task<(string, int)> NextWrite() => updates.Reader.ReadAsync().AsTask().WaitAsync(Wait);

        private sealed class FakeLevel(Action<int> write) : ILevelControl
        {
            private int level = 50;
            public int ReadLevel() => level;

            public LevelChange SetLevel(int percent)
            {
                var before = level;
                level = percent;
                write(percent);
                return new(before, percent);
            }

            public void Dispose() { }
        }
    }
}
