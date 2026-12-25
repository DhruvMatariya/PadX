using System.Text.Json;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class ConfigurationDomainTests
{
    [Fact]
    public void DefaultsReuseTheCurrentLayoutAndActionIdentifiers()
    {
        var config = PadXConfiguration.CreateDefault();

        Assert.Empty(ConfigurationValidator.Validate(config));
        Assert.Equal(PadXConfiguration.CurrentSchemaVersion, config.SchemaVersion);
        Assert.True(config.DefaultProfile.Enabled);
        Assert.Empty(config.DefaultProfile.ApplicationRules);
        Assert.Empty(config.ApplicationProfiles);
        Assert.True(config.Global.CursorLock.Enabled);
        Assert.True(config.Global.PauseInFullscreen);
        Assert.False(config.Global.StartInPracticeMode);
        Assert.Equal(1200, config.Global.Feedback.DurationMilliseconds);
        Assert.Equal(FeedbackPosition.BottomCenter, config.Global.Feedback.Position);
        Assert.True(config.Global.Feedback.Enabled);

        var runtime = DefaultSlideConfiguration.Create();
        Assert.Equal(runtime.Zones, config.DefaultProfile.Zones.Select(zone => zone.Geometry));
        Assert.Equal(runtime.Profiles[0].Bindings.Select(binding => Assert.Single(binding.Actions)),
            config.DefaultProfile.Zones.Select(zone => Assert.Single(zone.Bindings).Action));
    }

    [Fact]
    public void DocumentedExampleDeserializesValidatesAndRoundTrips()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "padx-configuration-v2.example.json");
        var configuration = JsonSerializer.Deserialize<PadXConfiguration>(File.ReadAllText(path), ConfigurationJson.Options);
        Assert.NotNull(configuration);
        Assert.Empty(ConfigurationValidator.Validate(configuration));

        Assert.Collection(configuration.DefaultProfile.Zones,
            left =>
            {
                Assert.Equal("brightness", left.Bindings[0].Action.Type);
                Assert.Equal(400, ConfigurationPrecedence.ResolveSensitivity(configuration.Global, configuration.DefaultProfile, left, left.Bindings[0]));
            },
            right =>
            {
                Assert.Equal("volume", right.Bindings[0].Action.Type);
                Assert.Equal(550, ConfigurationPrecedence.ResolveSensitivity(configuration.Global, configuration.DefaultProfile, right, right.Bindings[0]));
            });

        var serialized = JsonSerializer.Serialize(configuration, ConfigurationJson.Options);
        Assert.Equal(serialized, JsonSerializer.Serialize(
            JsonSerializer.Deserialize<PadXConfiguration>(serialized, ConfigurationJson.Options), ConfigurationJson.Options));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(0)]
    public void UnsupportedSchemaVersionsAreReportedBeforeOtherFields(int version)
    {
        var config = PadXConfiguration.CreateDefault() with { SchemaVersion = version, Global = null! };
        Assert.Equal("$.schemaVersion", Assert.Single(ConfigurationValidator.Validate(config)).Path);
    }

    [Theory]
    [InlineData("\"unrecognized\": 1")]
    [InlineData("\"minimum\": \"5\"")]
    [InlineData("\"sensitivity\": {}")]
    public void StrictJsonRejectsUnknownOrIncorrectlyTypedActionParameters(string extraField)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActionConfig>(
            $"{{\"type\":\"volume\",{extraField}}}", ConfigurationJson.Options));
    }

    [Fact]
    public void GesturesAndDirectionsUseNamedJsonValues()
    {
        const string text = """{"gesture":"doubleTap","action":{"type":"volume"},"direction":"none"}""";
        var binding = JsonSerializer.Deserialize<GestureBinding>(text, ConfigurationJson.Options);
        Assert.NotNull(binding);
        Assert.Equal(GestureKind.DoubleTap, binding.Gesture);
        Assert.Equal(GestureDirection.None, binding.Direction);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GestureBinding>(
            """{"gesture":"slide","direction":3,"action":{"type":"volume"}}""", ConfigurationJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GestureBinding>(
            """{"gesture":3,"action":{"type":"volume"}}""", ConfigurationJson.Options));
    }

    [Theory]
    [InlineData(0, 0, "left")]
    [InlineData(0.15, 1, "left")]
    [InlineData(0.151, 0.5, null)]
    [InlineData(0.85, 0, "right")]
    [InlineData(1, 1, "right")]
    [InlineData(1.001, 1, null)]
    public void LandingZonesUseInclusiveNormalizedEdges(double x, double y, string? expected)
    {
        Assert.Equal(expected, PadXConfiguration.CreateDefault().DefaultProfile.FindLandingZone(x, y)?.Geometry.Id);
    }

    [Fact]
    public void OverlapUsesFirstEnabledContainingZoneAndDirectionUsesExactMatchFirst()
    {
        var config = PadXConfiguration.CreateDefault();
        var first = config.DefaultProfile.Zones[0];
        var second = first with { Geometry = first.Geometry with { Id = "second" } };
        var profile = config.DefaultProfile with { Zones = [first, second] };
        Assert.Empty(ConfigurationValidator.Validate(config with { DefaultProfile = profile }));
        Assert.Same(first, profile.FindLandingZone(0.1, 0.5));
        Assert.Same(second, (profile with { Zones = [first with { Enabled = false }, second] }).FindLandingZone(0.1, 0.5));

        var undirected = first.Bindings[0];
        var up = undirected with { Direction = GestureDirection.Up };
        var zone = first with { Bindings = [undirected, up] };
        Assert.Same(up, zone.FindBinding(GestureKind.Slide, GestureDirection.Up));
        Assert.Same(undirected, zone.FindBinding(GestureKind.Slide, GestureDirection.Down));
        Assert.Null(zone.FindBinding(GestureKind.Tap));
    }

    [Theory]
    [InlineData(-0.01, 0, 0.15, 1, "x")]
    [InlineData(0, double.NaN, 0.15, 1, "y")]
    [InlineData(0, 0, -0.01, 1, "w")]
    [InlineData(0, 0, 0.15, 0, "h")]
    [InlineData(0.9, 0, 0.2, 1, "w")]
    [InlineData(0, 0.2, 0.15, 0.9, "h")]
    [InlineData(0, 0, double.PositiveInfinity, 1, "w")]
    public void InvalidGeometryReportsTheSpecificCoordinateOrDimension(
        double x, double y, double width, double height, string field)
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0] with { Geometry = new("left", x, y, width, height) };

        Assert.Equal($"$.defaultProfile.zones[0].geometry.{field}",
            Assert.Single(ConfigurationValidator.Validate(WithZone(config, zone))).Path);
    }

    [Fact]
    public void ProfileAndZoneIdentifiersAreUniqueWithinTheirOwnScope()
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0];
        var app = new ProfileConfiguration("DEFAULT", "Editor", [zone])
        {
            ApplicationRules = [new("editor.exe")]
        };
        var changes = config with
        {
            ApplicationProfiles = [app],
            DefaultProfile = config.DefaultProfile with { Zones = [zone, zone with { Geometry = zone.Geometry with { Id = "LEFT" } }] }
        };

        Assert.Equal(new[] { "$.defaultProfile.zones[1].geometry.id", "$.applicationProfiles[0].id" },
            ConfigurationValidator.Validate(changes).Select(error => error.Path));
        Assert.Empty(ConfigurationValidator.Validate(config with { ApplicationProfiles = [app with { Id = "editor" }] }));
    }

    [Fact]
    public void FallbackMustBeEnabledAndUnconditional()
    {
        var config = PadXConfiguration.CreateDefault();
        var fallback = config.DefaultProfile with { Enabled = false, ApplicationRules = [new("editor.exe")] };

        Assert.Equal(new[] { "$.defaultProfile.enabled", "$.defaultProfile.applicationRules" },
            ConfigurationValidator.Validate(config with { DefaultProfile = fallback }).Select(error => error.Path));
    }

    [Theory]
    [InlineData("editor")]
    [InlineData(@"C:\Apps\editor.exe")]
    [InlineData("editor*.exe")]
    [InlineData("   .exe")]
    [InlineData("foo.exe ")]
    public void InvalidApplicationRulesIdentifyTheMatchingField(string processName)
    {
        var config = PadXConfiguration.CreateDefault();
        var app = new ProfileConfiguration("editor", "Editor", []) { ApplicationRules = [new(processName)] };

        Assert.Equal("$.applicationProfiles[0].applicationRules[0].processName",
            Assert.Single(ConfigurationValidator.Validate(config with { ApplicationProfiles = [app] })).Path);
    }

    [Fact]
    public void ApplicationRulesAreRequiredAndDuplicatesAreCaseInsensitive()
    {
        var config = PadXConfiguration.CreateDefault();
        var editor = new ProfileConfiguration("editor", "Editor", []) { ApplicationRules = [new("Editor App.EXE")] };
        var missing = editor with { Id = "missing", ApplicationRules = [] };
        var repeated = editor with { ApplicationRules = [.. editor.ApplicationRules, new("editor app.exe")] };
        Assert.Empty(ConfigurationValidator.Validate(config with { ApplicationProfiles = [editor] }));
        Assert.Equal(new[] { "$.applicationProfiles[0].applicationRules", "$.applicationProfiles[1].applicationRules[1].processName" },
            ConfigurationValidator.Validate(config with { ApplicationProfiles = [missing, repeated] }).Select(error => error.Path));
    }

    [Fact]
    public void SensitivityInheritsIndependentlyForEachAction()
    {
        var global = new GlobalSettings { Sensitivity = new(Brightness: 200, Volume: 250) };
        var profile = new ProfileConfiguration("default", "Default", []) { Sensitivity = new(Brightness: 300) };
        var zone = new ZoneConfiguration(new("edge", 0, 0, 0.15, 1), "Edge", []) { Sensitivity = new(Volume: 400) };
        var brightness = new GestureBinding(GestureKind.Slide, new("brightness"));
        var volume = new GestureBinding(GestureKind.Slide, new("volume"));

        Assert.Equal(450, ConfigurationPrecedence.ResolveSensitivity(global, profile, zone,
            brightness with { Action = brightness.Action with { Sensitivity = 450 } }));
        Assert.Equal(400, ConfigurationPrecedence.ResolveSensitivity(global, profile, zone, volume));
        Assert.Equal(300, ConfigurationPrecedence.ResolveSensitivity(global, profile, zone, brightness));
        Assert.Equal(250, ConfigurationPrecedence.ResolveSensitivity(global, profile, zone with { Sensitivity = null }, volume));
        Assert.Equal(500, ConfigurationPrecedence.ResolveSensitivity(new(), profile, zone with { Sensitivity = null }, volume));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidSensitivityIsReportedAtEachScope(double value)
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0];
        zone = zone with { Sensitivity = new(Brightness: value), Bindings = [zone.Bindings[0] with
        {
            Action = new ActionConfig("brightness") { Sensitivity = value }
        }] };
        var changed = WithZone(config, zone);
        changed = changed with
        {
            Global = new GlobalSettings { Sensitivity = new(Brightness: value) },
            DefaultProfile = changed.DefaultProfile with { Sensitivity = new(Brightness: value) }
        };

        Assert.Equal(new[] { "$.global.sensitivity.brightness", "$.defaultProfile.sensitivity.brightness",
            "$.defaultProfile.zones[0].sensitivity.brightness", "$.defaultProfile.zones[0].bindings[0].action.sensitivity" },
            ConfigurationValidator.Validate(changed).Select(error => error.Path));
    }

    [Theory]
    [InlineData("brightness", -1, 100, "minimum")]
    [InlineData("volume", 0, 101, "maximum")]
    [InlineData("brightness", 75, 25, "maximum")]
    [InlineData("", 0, 100, "type")]
    [InlineData("media", 0, 100, "type")]
    public void InvalidActionIdentifiersAndLevelsReportTheExactField(string type, int min, int max, string field)
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0] with
        {
            Bindings = [new(GestureKind.Slide, new ActionConfig(type) { Minimum = min, Maximum = max })]
        };

        Assert.Equal($"$.defaultProfile.zones[0].bindings[0].action.{field}",
            Assert.Single(ConfigurationValidator.Validate(WithZone(config, zone))).Path);
    }

    [Theory]
    [InlineData(GestureKind.Tap, GestureDirection.Up, "direction")]
    [InlineData(GestureKind.Slide, GestureDirection.Left, "direction")]
    [InlineData(GestureKind.Slide, (GestureDirection)99, "direction")]
    [InlineData((GestureKind)99, GestureDirection.None, "gesture")]
    public void InvalidGestureAndDirectionCombinationsAreRejected(GestureKind gesture, GestureDirection direction, string field)
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0] with
        {
            Bindings = [new GestureBinding(gesture, new("brightness")) { Direction = direction }]
        };

        Assert.Equal($"$.defaultProfile.zones[0].bindings[0].{field}",
            Assert.Single(ConfigurationValidator.Validate(WithZone(config, zone))).Path);
    }

    [Fact]
    public void DuplicateGestureAndDirectionInAZoneIsRejected()
    {
        var config = PadXConfiguration.CreateDefault();
        var zone = config.DefaultProfile.Zones[0];
        zone = zone with { Bindings = [zone.Bindings[0], zone.Bindings[0]] };

        Assert.Equal("$.defaultProfile.zones[0].bindings[1]",
            Assert.Single(ConfigurationValidator.Validate(WithZone(config, zone))).Path);
    }

    [Fact]
    public void BindingFeedbackReplacesGlobalFeedbackAndInvalidSettingsIdentifyTheirFields()
    {
        var global = new GlobalSettings { Feedback = new() { DurationMilliseconds = 1500, Theme = FeedbackTheme.Light } };
        var config = PadXConfiguration.CreateDefault() with { Global = global };
        var zone = config.DefaultProfile.Zones[0];
        var binding = zone.Bindings[0];
        Assert.Same(global.Feedback, ConfigurationPrecedence.ResolveFeedback(global, binding));

        var invalid = new FeedbackConfiguration
        {
            Enabled = false,
            DurationMilliseconds = 99,
            Width = 1025,
            Height = 47,
            Position = (FeedbackPosition)99,
            Theme = (FeedbackTheme)99
        };
        binding = binding with { Feedback = invalid };
        Assert.Same(invalid, ConfigurationPrecedence.ResolveFeedback(global, binding));

        var prefix = "$.defaultProfile.zones[0].bindings[0].feedback.";
        Assert.Equal(new[] { "durationMilliseconds", "width", "height", "position", "theme" }.Select(field => prefix + field),
            ConfigurationValidator.Validate(WithZone(config, zone with { Bindings = [binding] })).Select(error => error.Path));
    }

    private static PadXConfiguration WithZone(PadXConfiguration config, ZoneConfiguration zone) =>
        config with { DefaultProfile = config.DefaultProfile with { Zones = [zone] } };
}
