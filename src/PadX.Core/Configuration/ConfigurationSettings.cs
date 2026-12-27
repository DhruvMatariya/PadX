namespace PadX.Core.Configuration;

/// <summary>Optional per-action defaults in percentage points per usable zone-axis length.</summary>
public sealed record SensitivityConfiguration(double? Brightness = null, double? Volume = null)
{
    public const double BuiltInDefault = 500;

    internal double? ForAction(string actionId) => actionId switch
    {
        DefaultSlideConfiguration.Brightness => Brightness,
        DefaultSlideConfiguration.Volume => Volume,
        _ => null
    };
}

public sealed record FeedbackConfiguration
{
    public bool Enabled { get; init; } = true;
    public int DurationMilliseconds { get; init; } = 1200;
    public FeedbackPosition Position { get; init; } = FeedbackPosition.BottomCenter;
    public FeedbackTheme Theme { get; init; } = FeedbackTheme.Dark;
    public int? Width { get; init; }
    public int? Height { get; init; }
    public WidgetDesign? VolumeWidget { get; init; }
    public WidgetDesign? BrightnessWidget { get; init; }

    public WidgetDesign? DesignFor(string actionId) =>
        actionId == DefaultSlideConfiguration.Brightness ? BrightnessWidget : VolumeWidget;
}

public enum FeedbackPosition
{
    BottomCenter,
    TopCenter,
    BottomLeft,
    BottomRight
}

public enum FeedbackTheme
{
    Dark,
    Light,
    System,
    Capsule,
    Spectrum
}

public enum WidgetLayout { Card, Capsule, Tile, Ribbon, Dial, Meter, Glass, Brick, Pocket, Halo, Frost, Twin }

public enum WidgetEffect { None, Glass, Translucent, Radium, Glow }

public enum WidgetPalette { Midnight, Porcelain, System, Aurora, Lagoon, Ember, Rose, Jade, Amber, Glacier, Graphite, Lilac }

public sealed record WidgetAnchor(double X, double Y);

public sealed record WidgetDesign
{
    public WidgetLayout? Layout { get; init; }
    public WidgetEffect? Effect { get; init; }
    public int? EffectStrength { get; init; }
    public WidgetPalette? Palette { get; init; }
    public string? Accent { get; init; }
    public WidgetAnchor? Anchor { get; init; }
    public bool ByTaskbar { get; init; }
    public bool Rotated { get; init; }
    public bool InTray { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }

    public static WidgetLayout LegacyLayout(FeedbackTheme theme) =>
        theme == FeedbackTheme.Capsule ? WidgetLayout.Capsule : WidgetLayout.Card;

    public static WidgetPalette LegacyPalette(FeedbackTheme theme) => theme switch
    {
        FeedbackTheme.Light => WidgetPalette.Porcelain,
        FeedbackTheme.System => WidgetPalette.System,
        FeedbackTheme.Spectrum => WidgetPalette.Aurora,
        _ => WidgetPalette.Midnight
    };

    public static bool IsAccent(string? text) => text is { Length: 7 } && text[0] == '#' &&
        text.Skip(1).All(Uri.IsHexDigit);
}

public enum SensitivitySource { Binding, Zone, Profile, Global, BuiltIn }

/// <summary>Resolves values from a validated configuration without evaluating input or detecting applications.</summary>
public static class ConfigurationPrecedence
{
    public static double ResolveSensitivity(GlobalSettings global, ProfileConfiguration profile,
        ZoneConfiguration zone, GestureBinding binding) =>
        ResolveSensitivitySetting(global, profile, zone, binding).Value;

    public static (double Value, SensitivitySource Source) ResolveSensitivitySetting(GlobalSettings global,
        ProfileConfiguration profile, ZoneConfiguration zone, GestureBinding binding)
    {
        var actionId = binding.Action.Type;
        if (binding.Action.Sensitivity is { } bindingValue)
            return (bindingValue, SensitivitySource.Binding);
        if (zone.Sensitivity?.ForAction(actionId) is { } zoneValue)
            return (zoneValue, SensitivitySource.Zone);
        if (profile.Sensitivity?.ForAction(actionId) is { } profileValue)
            return (profileValue, SensitivitySource.Profile);
        if (global.Sensitivity.ForAction(actionId) is { } globalValue)
            return (globalValue, SensitivitySource.Global);
        return (SensitivityConfiguration.BuiltInDefault, SensitivitySource.BuiltIn);
    }

    public static FeedbackConfiguration ResolveFeedback(GlobalSettings global, GestureBinding binding) =>
        binding.Feedback ?? global.Feedback;
}
