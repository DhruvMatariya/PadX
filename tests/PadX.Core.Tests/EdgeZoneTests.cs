using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class EdgeZoneTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, "left")]
    [InlineData(0.1, "left")]
    [InlineData(0.15, "left")]
    [InlineData(0.85, "right")]
    [InlineData(0.9, "right")]
    [InlineData(1, "right")]
    public void DefaultZonesSelectTheOriginalAndExpandedEdges(double x, string zone)
    {
        var config = DefaultSlideConfiguration.Create();
        var recognizer = new GestureRecognizer(config.Zones);
        recognizer.ProcessFrame(Frame(0, x, 0.6), config.Profiles[0]);

        var slide = Assert.Single(recognizer.ProcessFrame(Frame(20, x, 0.55)));

        Assert.Equal(zone, slide.ZoneId);
        Assert.Equal(GestureDirection.Up, slide.Direction);
        Assert.Equal(zone == "left" ? "brightness" : "volume", Assert.Single(slide.Binding!.Actions).Type);
    }

    [Theory]
    [InlineData(0.151)]
    [InlineData(0.5)]
    [InlineData(0.849)]
    public void LandingInTheGapNeverStartsAnEdgeSlide(double x)
    {
        var recognizer = new GestureRecognizer(DefaultSlideConfiguration.Create().Zones);
        recognizer.ProcessFrame(Frame(0, x, 0.6));
        Assert.Empty(recognizer.ProcessFrame(Frame(20, x, 0.52)));
    }

    [Theory]
    [InlineData(0.149, 0.16, "left")]
    [InlineData(0.851, 0.84, "right")]
    public void ASlideKeepsItsZoneWhenItDriftsAcrossTheInnerBoundary(double startX, double laterX, string zone)
    {
        var recognizer = new GestureRecognizer(DefaultSlideConfiguration.Create().Zones);

        recognizer.ProcessFrame(Frame(0, startX, 0.6));
        var start = Assert.Single(recognizer.ProcessFrame(Frame(15, laterX, 0.55)));
        var update = Assert.Single(recognizer.ProcessFrame(Frame(30, laterX, 0.53)));

        Assert.Equal(zone, start.ZoneId);
        Assert.Equal(zone, update.ZoneId);
    }

    [Fact]
    public void ExplicitlyOverlappingCustomZonesUseConfigurationOrder()
    {
        Zone first = new("first", 0, 0, 0.25, 1);
        Zone second = new("second", 0.15, 0, 0.25, 1);
        foreach (var zones in new[] { new[] { first, second }, new[] { second, first } })
        {
            var recognizer = new GestureRecognizer(zones);
            recognizer.ProcessFrame(Frame(0, 0.2, 0.6));
            Assert.Equal(zones[0].Id, Assert.Single(recognizer.ProcessFrame(Frame(20, 0.2, 0.52))).ZoneId);
        }
    }

    private static ContactFrame Frame(int ms, double x, double y) =>
        new(Start.AddMilliseconds(ms), [new(1, x, y, true, true)]);
}
