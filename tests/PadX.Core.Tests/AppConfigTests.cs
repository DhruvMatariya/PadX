using System.Text.Json;
using PadX.Core;
using Xunit;

namespace PadX.Core.Tests;

public sealed class AppConfigTests
{
    [Fact]
    public void CursorLockSettingsCanOptOutGloballyOrPerBinding()
    {
        const string settings = """
            {
              "version": 1,
              "pauseInFullscreen": true,
              "cursorLock": { "enabled": false },
              "zones": [],
              "profiles": [{ "name": "Global", "process": null, "bindings": [
                { "zone": "right", "gesture": "slide", "actions": [{ "type": "volume", "lockCursor": false }] }
              ] }]
            }
            """;

        var config = JsonSerializer.Deserialize<AppConfig>(settings, JsonSerializerOptions.Web);
        Assert.NotNull(config);
        Assert.False(config.CursorLock?.Enabled);
        Assert.False(Assert.Single(Assert.Single(Assert.Single(config.Profiles).Bindings).Actions).LockCursor);
        using var expected = JsonDocument.Parse(settings);
        Assert.True(JsonElement.DeepEquals(expected.RootElement,
            JsonSerializer.SerializeToElement(config, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void ConfigModelsRoundTripThePlanSettingsFormat()
    {
        const string settings = """
            {
              "version": 1,
              "pauseInFullscreen": true,
              "zones": [{ "id": "left", "x": 0, "y": 0, "w": 0.1, "h": 1 }],
              "profiles": [{
                "name": "Global",
                "process": null,
                "bindings": [{
                  "zone": "left",
                  "gesture": "slide",
                  "actions": [{ "type": "brightness" }]
                }]
              }]
            }
            """;

        var config = JsonSerializer.Deserialize<AppConfig>(settings, JsonSerializerOptions.Web);
        Assert.NotNull(config);

        var zone = Assert.Single(config.Zones);
        var profile = Assert.Single(config.Profiles);
        var binding = Assert.Single(profile.Bindings);

        Assert.Null(profile.Process);
        Assert.Equal(zone.Id, binding.ZoneId);
        Assert.Equal(GestureKind.Slide, binding.Gesture);
        Assert.Equal("brightness", Assert.Single(binding.Actions).Type);

        using var expected = JsonDocument.Parse(settings);
        var actual = JsonSerializer.SerializeToElement(config, JsonSerializerOptions.Web);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual), actual.GetRawText());
    }
}
