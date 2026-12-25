using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class LevelReadbackTests
{
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(37, 0.37)]
    [InlineData(100, 1)]
    [InlineData(101, 1)]
    public void ScalarConversionClampsToTheEndpointRange(int percent, double expected)
    {
        Assert.Equal(expected, LevelReadback.ToScalar(percent));
    }

    [Theory]
    [InlineData(0.4, 0.5, 0.5)]
    [InlineData(0.4, 0.5, 0.495)]
    [InlineData(0.6, 0.5, 0.505)]
    [InlineData(0.5, 0.5, 0.5)]
    public void AcceptsTheTargetOrASmallHardwareStepTowardIt(double before, double requested, double after)
    {
        Assert.True(LevelReadback.ConfirmsVolume(before, requested, after));
    }

    [Theory]
    [InlineData(0.5, 0.51, 0.5)]
    [InlineData(0.5, 0.51, 0.499)]
    [InlineData(0.6, 0.5, 0.53)]
    [InlineData(0.4, 0.5, double.NaN)]
    [InlineData(0.9, 1, 1.01)]
    public void RejectsAnUnchangedWrongOrInvalidReadback(double before, double requested, double after)
    {
        Assert.False(LevelReadback.ConfirmsVolume(before, requested, after));
    }

    [Theory]
    [InlineData(.5, .51, .5, VolumeReadback.Unchanged)]
    [InlineData(.5, .49, .5, VolumeReadback.Unchanged)]
    [InlineData(.5, .56, .6, VolumeReadback.Adjusted)]
    [InlineData(.5, .44, .4, VolumeReadback.Adjusted)]
    [InlineData(.5, .56, .56, VolumeReadback.Confirmed)]
    [InlineData(.5, .56, .4, VolumeReadback.Unexpected)]
    [InlineData(.5, .56, double.NaN, VolumeReadback.Unexpected)]
    public void QuantizedEndpointReadbackDistinguishesNoMovementFromAnOppositeOrInvalidChange(
        double before, double requested, double after, VolumeReadback expected)
    {
        Assert.Equal(expected, LevelReadback.ObserveVolume(before, requested, after));
    }
}
