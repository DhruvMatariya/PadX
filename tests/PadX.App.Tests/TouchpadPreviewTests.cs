using PadX.App.Controls;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class TouchpadPreviewTests
{
    [Theory]
    [InlineData(480, 320, 480, 320)]
    [InlineData(300, 600, 300, 200)]
    [InlineData(600, 160, 240, 160)]
    [InlineData(900, double.PositiveInfinity, 480, 320)]
    [InlineData(0, 400, 0, 0)]
    public void SurfaceStaysWithinViewportAndKeepsItsAspectRatio(double width, double height,
        double expectedWidth, double expectedHeight)
    {
        var fitted = TouchpadLayout.Fit(width, height);

        Assert.Equal(expectedWidth, fitted.Width, 9);
        Assert.Equal(expectedHeight, fitted.Height, 9);
        Assert.Equal(fitted.Width, fitted.Height * TouchpadLayout.AspectRatio, 9);
    }

    [Theory]
    [InlineData(480, 320, 120, 32, 192, 80)]
    [InlineData(240, 160, 60, 16, 96, 40)]
    [InlineData(375, 250, 93.75, 25, 150, 62.5)]
    public void InteriorZoneScalesWithTheSurface(double width, double height,
        double expectedX, double expectedY, double expectedWidth, double expectedHeight)
    {
        var geometry = new Zone("interior", .25, .1, .4, .25);
        var bounds = TouchpadLayout.Scale(geometry, width, height);

        Assert.Equal(expectedX, bounds.X, 9);
        Assert.Equal(expectedY, bounds.Y, 9);
        Assert.Equal(expectedWidth, bounds.Width, 9);
        Assert.Equal(expectedHeight, bounds.Height, 9);
        Assert.Equal(geometry.X, bounds.X / width, 9);
        Assert.Equal(geometry.Y, bounds.Y / height, 9);
        Assert.Equal(geometry.Width, bounds.Width / width, 9);
        Assert.Equal(geometry.Height, bounds.Height / height, 9);
    }

    [Fact]
    public void FullWidthAndBottomEdgeStayAlignedWithTheSurface()
    {
        var bounds = TouchpadLayout.Scale(new Zone("bottom", 0, .85, 1, .15), 480, 320);

        Assert.Equal(0, bounds.X);
        Assert.Equal(480, bounds.Width);
        Assert.Equal(320, bounds.Y + bounds.Height, 9);
    }

    [Fact]
    public void PreviewProjectsGeometryAvailabilityAndExistingBindings()
    {
        var interior = InteriorZone();
        var disabled = interior with { Geometry = new("small", .7, .2, .02, .03), DisplayName = "Small", Enabled = false,
            Bindings = [] };
        var preview = new TouchpadPreviewViewModel();

        preview.ShowProfile(new("default", "Office", [interior, disabled]));

        Assert.Equal("Office", preview.ProfileName);
        Assert.True(preview.HasZones);
        Assert.Collection(preview.Zones,
            zone =>
            {
                Assert.Equal("Interior", zone.Name);
                Assert.Equal(interior.Geometry, zone.Geometry);
                Assert.True(zone.Enabled);
                Assert.Equal(new ZoneBindingPresentation("Slide (right)", "Volume", false), Assert.Single(zone.Bindings));
            },
            zone =>
            {
                Assert.Equal("Small · Disabled", zone.ToolTip);
                Assert.Equal(disabled.Geometry, zone.Geometry);
                Assert.False(zone.Enabled);
                Assert.False(zone.HasBindings);
            });
        Assert.Null(preview.SelectedZone);
    }

    [Fact]
    public void SelectionTracksTheSameZoneOnRefreshAndClearsWhenItDisappears()
    {
        var zone = InteriorZone();
        var profile = new ProfileConfiguration("default", "Office", [zone]);
        var preview = new TouchpadPreviewViewModel();
        preview.ShowProfile(profile);
        var first = Assert.Single(preview.Zones);
        preview.SelectedZone = first;
        Assert.Same(first, preview.SelectedZone);

        preview.ShowProfile(profile with { Zones = [zone with { DisplayName = "Updated", Enabled = false }] });
        Assert.Equal("Updated", preview.SelectedZone?.Name);
        Assert.False(preview.SelectedZone?.Enabled);
        Assert.Equal("Interior", Assert.Single(profile.Zones).DisplayName);

        preview.ShowProfile(profile with { Zones = [] });
        preview.SelectedZone = first;
        Assert.Null(preview.SelectedZone);
        Assert.False(preview.HasZones);
        Assert.Contains("has no zones", preview.EmptyMessage);
    }

    [Fact]
    public void ChangingProfileClearsSelectionEvenWhenTheZoneIdIsReused()
    {
        var profile = new ProfileConfiguration("default", "Office", [InteriorZone()]);
        var preview = new TouchpadPreviewViewModel();
        preview.ShowProfile(profile);
        preview.SelectedZone = Assert.Single(preview.Zones);

        preview.ShowProfile(profile with { Id = "another-profile", DisplayName = "Different" });

        Assert.Equal("Different", preview.ProfileName);
        Assert.Null(preview.SelectedZone);
    }

    [Fact]
    public void MissingOrDisabledDefaultProfileKeepsThePreviewEmpty()
    {
        var preview = new TouchpadPreviewViewModel();
        Assert.False(preview.HasSnapshot);

        preview.ShowProfile(null);
        Assert.True(preview.HasSnapshot);
        Assert.False(preview.HasZones);
        Assert.Null(preview.ProfileName);
        Assert.Contains("No default profile", preview.EmptyMessage);

        preview.ShowProfile(new("disabled", "Disabled", [InteriorZone()]) { Enabled = false });
        Assert.False(preview.HasZones);
        Assert.Null(preview.ProfileName);
    }

    [Fact]
    public void CountsConfiguredZonesAndBindingsAcrossAllProfiles()
    {
        var shared = InteriorZone();
        var configuration = PadXConfiguration.CreateDefault() with
        {
            DefaultProfile = new("default", "Office", [shared]),
            ApplicationProfiles =
            [
                new("disabled", "Disabled", [shared with { Enabled = false, Bindings = [] }]) { Enabled = false },
                new("app", "App", [shared with { Bindings = [new(GestureKind.Tap, new("brightness"))] }])
            ]
        };

        var summary = ConfigurationSummary.From(configuration);

        Assert.Equal("Office", summary.DefaultProfile);
        Assert.Equal(2, summary.ApplicationProfiles);
        Assert.Equal(1, summary.DefaultZones);
        Assert.Equal(3, summary.ConfiguredZones);
        Assert.Equal(2, summary.EnabledZones);
        Assert.Equal(2, summary.GestureBindings);
    }

    private static ZoneConfiguration InteriorZone() =>
        new(new("interior", .2, .25, .4, .3), "Interior",
            [new(GestureKind.Slide, new("volume")) { Direction = GestureDirection.Right, Enabled = false }]);
}
