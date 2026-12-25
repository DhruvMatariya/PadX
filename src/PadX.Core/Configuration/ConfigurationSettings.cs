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
    System
}

/// <summary>Resolves values from a validated configuration without evaluating input or detecting applications.</summary>
public static class ConfigurationPrecedence
{
    public static double ResolveSensitivity(GlobalSettings global, ProfileConfiguration profile,
        ZoneConfiguration zone, GestureBinding binding)
    {
        var actionId = binding.Action.Type;
        return binding.Action.Sensitivity ??
            zone.Sensitivity?.ForAction(actionId) ??
            profile.Sensitivity?.ForAction(actionId) ??
            global.Sensitivity.ForAction(actionId) ??
            SensitivityConfiguration.BuiltInDefault;
    }

    public static FeedbackConfiguration ResolveFeedback(GlobalSettings global, GestureBinding binding) =>
        binding.Feedback ?? global.Feedback;
}
