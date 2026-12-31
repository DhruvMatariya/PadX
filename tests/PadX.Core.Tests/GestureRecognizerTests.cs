using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class GestureRecognizerTests
{
    private static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Zone Horizontal = new("horizontal", 0, 0, 1, 0.3);
    private static readonly Zone Vertical = new("vertical", 0, 0, 0.2, 1);

    [Fact]
    public void TapInsideZoneCarriesTheLandingAndReleaseMetadata()
    {
        var reader = Recognizer();
        Assert.Empty(reader.ProcessFrame(Frame(0, Finger())));
        Assert.Empty(reader.ProcessFrame(Frame(90, Finger(x: 0.31, down: false))));
        Assert.Empty(reader.AdvanceTime(At(389)));

        var tap = Assert.Single(reader.AdvanceTime(At(390)));
        Assert.Equal(GestureKind.Tap, tap.Gesture);
        Assert.Equal(Horizontal.Id, tap.ZoneId);
        Assert.Equal(1, tap.ContactId);
        Assert.Equal(At(0), tap.StartedAt);
        Assert.Equal(At(90), tap.EndedAt);
        Assert.Equal(0.01, tap.MovementX, 10);
        Assert.Equal(GestureDirection.None, tap.Direction);
        Assert.Equal(0, tap.Delta);
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void TapIsRejectedAtItsDurationLimit()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(200, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void TapChecksTheWholePathEvenIfTheFingerReturnsToTheStart()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(40, Finger(x: 0.325))));
        Assert.Empty(reader.ProcessFrame(Frame(80, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void TapChecksTheReleaseCoordinates()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(80, Finger(x: 0.33, down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void HorizontalSlideLocksAtTheConfiguredThresholdAndEmitsSignedUpdates()
    {
        var reader = Recognizer(new GestureThresholds { SlideMinMovement = 0.0625 });
        reader.ProcessFrame(Frame(0, Finger(x: 0.5)));
        Assert.Empty(reader.ProcessFrame(Frame(10, Finger(x: 0.55))));

        var start = Assert.Single(reader.ProcessFrame(Frame(20, Finger(x: 0.5625))));
        Assert.Equal((GestureKind.Slide, GestureDirection.Right), (start.Gesture, start.Direction));
        Assert.Equal(0.0625, start.Delta);
        Assert.Equal(At(0), start.StartedAt);
        Assert.Equal(At(20), start.EndedAt);

        var update = Assert.Single(reader.ProcessFrame(Frame(30, Finger(x: 0.625))));
        Assert.Equal(0.0625, update.Delta);
        Assert.Equal(0.125, update.MovementX);
        var reverse = Assert.Single(reader.ProcessFrame(Frame(40, Finger(x: 0.5625))));
        Assert.Equal(GestureDirection.Left, reverse.Direction);
        Assert.Equal(-0.0625, reverse.Delta);
        Assert.Empty(reader.ProcessFrame(Frame(50, Finger(x: 0.5625))));
        Assert.Empty(reader.ProcessFrame(Frame(60, Finger(x: 0.5625, down: false))));
    }

    [Fact]
    public void VerticalSlideUsesTheLongAxisAndRetainsTheLandingZone()
    {
        var across = new Zone("across", 0, 0.31, 1, 0.1);
        var reader = new GestureRecognizer([Vertical, across]);
        reader.ProcessFrame(Frame(0, Finger(x: 0.1, y: 0.5)));
        var upward = Assert.Single(reader.ProcessFrame(Frame(30, Finger(x: 0.1, y: 0.45))));
        var crossing = Assert.Single(reader.ProcessFrame(Frame(40, Finger(x: 0.1, y: 0.39))));
        Assert.Equal(GestureDirection.Up, upward.Direction);
        Assert.Equal(-0.05, upward.Delta, 10);
        Assert.Equal(Vertical.Id, crossing.ZoneId);
        Assert.Equal(-0.11, crossing.MovementY, 10);
    }

    [Fact]
    public void SidewaysMotionCancelsAndCannotBeRecoveredWhileStillDown()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(10, Finger(x: 0.32, y: 0.14))));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: 0.36))));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(400)));
    }

    [Fact]
    public void SidewaysMotionStopsFurtherUpdatesAfterLock()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Single(reader.ProcessFrame(Frame(10, Finger(x: 0.36))));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: 0.4, y: 0.15))));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(x: 0.44))));
    }

    [Fact]
    public void EnteringAZoneAfterLandingOutsideDoesNotStartAGesture()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger(y: 0.5)));
        Assert.Empty(reader.ProcessFrame(Frame(10, Finger())));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: 0.37))));
        Assert.Empty(reader.ProcessFrame(Frame(50, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SecondFingerCancelsBothTrackingAndALockedSlide(bool lockSlideFirst)
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        if (lockSlideFirst)
            Assert.Single(reader.ProcessFrame(Frame(10, Finger(x: 0.36))));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: 0.38), Finger(id: 2))));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(x: 0.41))));
        Assert.Empty(reader.ProcessFrame(Frame(50, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(400)));
        reader.ProcessFrame(Frame(410, Finger()));
        Assert.Single(reader.ProcessFrame(Frame(420, Finger(x: 0.37))));
    }

    [Fact]
    public void LowConfidenceContactsDoNotStartOrCancelAnUnrelatedContact()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger(confident: false)));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: 0.38, confident: false))));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(x: 0.4))));
        reader.ProcessFrame(Frame(40));
        reader.ProcessFrame(Frame(50, Finger(), Finger(id: 2, confident: false)));
        Assert.Empty(reader.ProcessFrame(Frame(70, Finger(down: false), Finger(id: 2, confident: false))));
        Assert.Equal(GestureKind.Tap, Assert.Single(reader.AdvanceTime(At(370))).Gesture);
    }

    [Fact]
    public void LosingConfidenceOnTheTrackedFingerDoesNotMakeATapOrRestartIt()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(confident: false))));
        Assert.Empty(reader.ProcessFrame(Frame(40, Finger(x: 0.37))));
        Assert.Empty(reader.ProcessFrame(Frame(60, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void ReplacementContactIdCannotTakeOverOrBeTreatedAsANewLanding()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(10, Finger(id: 2, x: 0.38))));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(id: 2, x: 0.44))));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(id: 2, down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void TwoNearbyTapsYieldOneDoubleTapEvenWhenContactIdsDiffer()
    {
        var reader = Recognizer(new GestureThresholds { DoubleTapInterval = TimeSpan.FromMilliseconds(150) });
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(40, Finger(down: false))));
        reader.ProcessFrame(Frame(100, Finger(id: 2)));
        var twice = Assert.Single(reader.ProcessFrame(Frame(180, Finger(id: 2, down: false))));

        Assert.Equal(GestureKind.DoubleTap, twice.Gesture);
        Assert.Equal(At(0), twice.StartedAt);
        Assert.Equal(At(180), twice.EndedAt);
        Assert.Equal(2, twice.ContactId);
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Fact]
    public void SecondReleaseAtTheDoubleTapLimitProducesTwoIndependentTaps()
    {
        var reader = Recognizer(new GestureThresholds { DoubleTapInterval = TimeSpan.FromMilliseconds(100) });
        reader.ProcessFrame(Frame(0, Finger()));
        reader.ProcessFrame(Frame(30, Finger(down: false)));
        reader.ProcessFrame(Frame(60, Finger()));
        var first = Assert.Single(reader.ProcessFrame(Frame(130, Finger(down: false))));
        var second = Assert.Single(reader.AdvanceTime(At(230)));

        Assert.Equal(GestureKind.Tap, first.Gesture);
        Assert.Equal(GestureKind.Tap, second.Gesture);
        Assert.Equal(At(30), first.EndedAt);
        Assert.Equal(At(130), second.EndedAt);
    }

    [Fact]
    public void TapsTooFarApartDoNotCombineEvenInTheSameZone()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        reader.ProcessFrame(Frame(30, Finger(down: false)));
        var first = Assert.Single(reader.ProcessFrame(Frame(60, Finger(x: 0.5))));
        reader.ProcessFrame(Frame(90, Finger(x: 0.5, down: false)));
        var second = Assert.Single(reader.AdvanceTime(At(390)));
        Assert.Equal(GestureKind.Tap, first.Gesture);
        Assert.Equal(GestureKind.Tap, second.Gesture);
    }

    [Fact]
    public void HoldFiresOnceOnAConfirmingFrameAfterItsConfiguredDuration()
    {
        var reader = Recognizer(new GestureThresholds { HoldDuration = TimeSpan.FromMilliseconds(320) });
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(180, Finger(x: 0.305))));
        Assert.Empty(reader.AdvanceTime(At(320)));
        var hold = Assert.Single(reader.ProcessFrame(Frame(321, Finger(x: 0.304))));
        Assert.Equal(GestureKind.Hold, hold.Gesture);
        Assert.Equal(At(321), hold.EndedAt);
        Assert.Empty(reader.ProcessFrame(Frame(350, Finger(x: 0.37))));
        Assert.Empty(reader.ProcessFrame(Frame(360, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(700)));
    }

    [Fact]
    public void HoldIsRejectedAfterExceedingItsMovementTolerance()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(200, Finger(x: 0.33))));
        Assert.Empty(reader.ProcessFrame(Frame(400, Finger())));
        Assert.Empty(reader.ProcessFrame(Frame(500, Finger())));
        Assert.Empty(reader.ProcessFrame(Frame(510, Finger(down: false))));
    }

    [Fact]
    public void ProfileBindingsAreSnapshottedAtLanding()
    {
        var actions = new List<ActionConfig> { new("first") };
        var bindings = new List<Binding> { new(Horizontal.Id, GestureKind.Slide, actions) };
        var first = new Profile("First", null, bindings);
        var later = new Profile("Later", "other.exe", [new(Horizontal.Id, GestureKind.Slide, [new("later")])]);
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()), first);
        actions[0] = new("mutated");
        bindings.Clear();

        var slide = Assert.Single(reader.ProcessFrame(Frame(40, Finger(x: 0.37)), later));
        Assert.Equal("First", slide.Profile!.Name);
        Assert.Equal("first", Assert.Single(slide.Binding!.Actions).Type);
        reader.ProcessFrame(Frame(50, Finger(down: false)), later);
        reader.ProcessFrame(Frame(60, Finger()), later);
        Assert.Equal("Later", Assert.Single(reader.ProcessFrame(Frame(70, Finger(x: 0.37)), first)).Profile!.Name);
    }

    [Fact]
    public void TapsFromDifferentProfileContextsDoNotCombine()
    {
        var first = new Profile("First", null, [new(Horizontal.Id, GestureKind.DoubleTap, [])]);
        var second = new Profile("Second", "other.exe", [new(Horizontal.Id, GestureKind.DoubleTap, [])]);
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()), first);
        reader.ProcessFrame(Frame(30, Finger(down: false)), second);
        var early = Assert.Single(reader.ProcessFrame(Frame(60, Finger()), second));
        reader.ProcessFrame(Frame(90, Finger(down: false)), first);
        var late = Assert.Single(reader.AdvanceTime(At(390)));
        Assert.Equal((GestureKind.Tap, "First"), (early.Gesture, early.Profile!.Name));
        Assert.Equal((GestureKind.Tap, "Second"), (late.Gesture, late.Profile!.Name));
    }

    [Fact]
    public void AProfileWithoutADoubleTapBindingReceivesItsTapAtRelease()
    {
        var profile = new Profile("Tap only", null, [new(Horizontal.Id, GestureKind.Tap, [new("tap")])]);
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()), profile);
        var tap = Assert.Single(reader.ProcessFrame(Frame(30, Finger(down: false))));
        Assert.Equal("tap", Assert.Single(tap.Binding!.Actions).Type);
    }

    [Fact]
    public void EmptyFramesAndMissingContactsAreNotReleases()
    {
        var reader = Recognizer();
        Assert.Empty(reader.ProcessFrame(Frame(0)));
        reader.ProcessFrame(Frame(10, Finger()));
        Assert.Empty(reader.ProcessFrame(Frame(20)));
        Assert.Empty(reader.ProcessFrame(Frame(30, Finger(down: false))));
        Assert.Empty(reader.AdvanceTime(At(500)));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("coordinates")]
    [InlineData("duplicate")]
    [InlineData("backward timestamp")]
    [InlineData("gap")]
    public void LostOrMalformedInputCannotProduceAFalseGesture(string problem)
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(10, Finger()));
        var bad = problem switch
        {
            "missing" => null,
            "coordinates" => Frame(20, Finger(x: double.NaN)),
            "duplicate" => Frame(20, Finger(), Finger(down: false)),
            "backward timestamp" => Frame(9, Finger()),
            _ => Frame(300, Finger(x: 0.37))
        };
        Assert.Empty(reader.ProcessFrame(bad));
        Assert.Empty(reader.ProcessFrame(Frame(310, Finger(x: 0.41))));
        Assert.Empty(reader.ProcessFrame(Frame(330, Finger(down: false))));
        reader.ProcessFrame(Frame(340, Finger()));
        Assert.Single(reader.ProcessFrame(Frame(350, Finger(x: 0.37))));
    }

    [Fact]
    public void ResetClearsPendingTapsAndAcceptsANewSessionWithEarlierTimestamps()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(400, Finger()));
        reader.ProcessFrame(Frame(430, Finger(down: false)));
        reader.Reset();
        reader.ProcessFrame(Frame(0, Finger()));
        reader.ProcessFrame(Frame(40, Finger(down: false)));
        var tap = Assert.Single(reader.AdvanceTime(At(340)));
        Assert.Equal(GestureKind.Tap, tap.Gesture);
        Assert.Equal(At(0), tap.StartedAt);
    }

    [Theory]
    [InlineData(20, .36, true)]
    [InlineData(150, .36, true)]
    [InlineData(151, .36, false)]
    [InlineData(20, .80, false)]
    public void RetouchNeedsNearbyRecentSlideAndIntentionalMotion(int gap, double start, bool quick)
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        Assert.Single(reader.ProcessFrame(Frame(10, Finger(x: .36))));
        reader.ProcessFrame(Frame(20, Finger(x: .36, down: false)));
        Assert.Empty(reader.ProcessFrame(Frame(20 + gap, Finger(x: start))));
        Assert.Empty(reader.ProcessFrame(Frame(25 + gap, Finger(x: start + .005))));
        var events = reader.ProcessFrame(Frame(30 + gap, Finger(x: start + .025)));
        if (quick)
        {
            var slide = Assert.Single(events);
            Assert.Equal(At(20 + gap), slide.StartedAt);
            Assert.Equal(.025, slide.Delta, 6);
        }
        else Assert.Empty(events);
    }

    [Fact]
    public void EmptyFrameCancelsButAllowsNearbyFreshSlideWithoutInventingATap()
    {
        var reader = Recognizer();
        reader.ProcessFrame(Frame(0, Finger()));
        reader.ProcessFrame(Frame(10, Finger(x: .36)));
        Assert.Empty(reader.ProcessFrame(Frame(15)));
        Assert.Empty(reader.ProcessFrame(Frame(20, Finger(x: .37))));
        var slide = Assert.Single(reader.ProcessFrame(Frame(25, Finger(x: .34))));
        Assert.Equal(GestureDirection.Left, slide.Direction);
        Assert.Equal(-.03, slide.Delta, 6);
    }

    [Fact]
    public void NoQuickLockAfterSecondFingerOrMissingInput()
    {
        foreach (var invalid in new[] { Frame(20, Finger(x: .36), Finger(id: 2)), null })
        {
            var reader = Recognizer();
            reader.ProcessFrame(Frame(0, Finger()));
            reader.ProcessFrame(Frame(10, Finger(x: .36)));
            Assert.Empty(reader.ProcessFrame(invalid));
            reader.ProcessFrame(Frame(30));
            reader.ProcessFrame(Frame(40, Finger(x: .36)));
            Assert.Empty(reader.ProcessFrame(Frame(50, Finger(x: .39))));
        }
    }

    private static GestureRecognizer Recognizer(GestureThresholds? thresholds = null) => new([Horizontal], thresholds);
    private static DateTimeOffset At(int milliseconds) => Origin.AddMilliseconds(milliseconds);
    private static ContactFrame Frame(int milliseconds, params Contact[] contacts) => new(At(milliseconds), contacts);

    private static Contact Finger(int id = 1, double x = 0.3, double y = 0.1,
        bool down = true, bool confident = true) => new(id, x, y, down, confident);
}
