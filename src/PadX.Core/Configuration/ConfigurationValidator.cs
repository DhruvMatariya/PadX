namespace PadX.Core.Configuration;

public sealed record ConfigurationError(string Path, string Message);

/// <summary>Validates the configuration without changing it or contacting the operating system.</summary>
public static class ConfigurationValidator
{
    public static IReadOnlyList<ConfigurationError> Validate(PadXConfiguration? configuration)
    {
        if (configuration is null)
            return [new("$", "A configuration is required.")];
        if (configuration.SchemaVersion != PadXConfiguration.CurrentSchemaVersion)
            return [new("$.schemaVersion", $"Supported schema version is {PadXConfiguration.CurrentSchemaVersion}.")];

        var errors = new List<ConfigurationError>();
        if (configuration.Global is not { } global)
            errors.Add(new("$.global", "Global settings are required."));
        else
        {
            if (global.CursorLock is null)
                errors.Add(new("$.global.cursorLock", "Cursor lock settings are required."));
            if (global.Sensitivity is null)
                errors.Add(new("$.global.sensitivity", "Global sensitivity settings are required."));
            else
                ValidateSensitivity(global.Sensitivity, "$.global.sensitivity", errors);
            ValidateFeedback(global.Feedback, "$.global.feedback", errors);
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ValidateProfile(configuration.DefaultProfile, "$.defaultProfile", isFallback: true, ids, errors);
        if (configuration.ApplicationProfiles is not { } profiles)
            errors.Add(new("$.applicationProfiles", "An application profile list is required."));
        else
        {
            for (var i = 0; i < profiles.Count; i++)
                ValidateProfile(profiles[i], $"$.applicationProfiles[{i}]", isFallback: false, ids, errors);
        }

        return errors.AsReadOnly();
    }

    private static void ValidateProfile(ProfileConfiguration? profile, string path, bool isFallback,
        HashSet<string> profileIds, List<ConfigurationError> errors)
    {
        if (profile is null)
        {
            errors.Add(new(path, "A profile is required."));
            return;
        }

        ValidateId(profile.Id, path + ".id", profileIds, errors);
        if (!ValidLabel(profile.DisplayName))
            errors.Add(new(path + ".displayName", "Use a display name of 1–1024 characters without control characters."));
        if (isFallback && !profile.Enabled)
            errors.Add(new(path + ".enabled", "The fallback profile must be enabled."));

        ValidateRules(profile.ApplicationRules, path + ".applicationRules", isFallback, errors);
        ValidateSensitivity(profile.Sensitivity, path + ".sensitivity", errors);
        if (profile.Zones is not { } zones)
        {
            errors.Add(new(path + ".zones", "A zone list is required."));
            return;
        }

        var zoneIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < zones.Count; i++)
            ValidateZone(zones[i], $"{path}.zones[{i}]", zoneIds, errors);
    }

    private static void ValidateRules(IReadOnlyList<ApplicationMatchRule>? rules, string path, bool isFallback,
        List<ConfigurationError> errors)
    {
        if (rules is null || (isFallback ? rules.Count != 0 : rules.Count == 0))
        {
            errors.Add(new(path, isFallback
                ? "The fallback profile requires an empty application rule list."
                : "At least one executable matching rule is required."));
            return;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rules.Count; i++)
        {
            if (rules[i]?.ApplicationId is { } id)
            {
                if (rules[i].ProcessName != null || !IsPackageApplicationId(id) || !names.Add(id))
                    errors.Add(new($"{path}[{i}].applicationId", "Invalid or duplicate packaged application."));
                continue;
            }
            var name = rules[i]?.ProcessName;
            var namePath = $"{path}[{i}].processName";
            if (!IsExecutableName(name))
                errors.Add(new(namePath, "Use an executable basename ending in .exe, without a path or wildcard."));
            else if (!names.Add(name!))
                errors.Add(new(namePath, "This executable is already listed in the profile."));
        }
    }

    public static bool IsPackageApplicationId(string? id) => id is { Length: <= 128 } &&
        System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9.-]+_[A-Za-z0-9]{13}![A-Za-z0-9.-]+\z");

    /// <summary>Checks whether a name can be used as an exact executable matching rule.</summary>
    public static bool IsExecutableName(string? name) =>
        name is { Length: > 4 and <= 255 } && name == name.Trim() &&
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        name[..^4].Any(character => character != '.' && !char.IsWhiteSpace(character)) &&
        name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0 &&
        !name.Any(char.IsControl);

    private static void ValidateZone(ZoneConfiguration? zone, string path, HashSet<string> zoneIds,
        List<ConfigurationError> errors)
    {
        if (zone is null)
        {
            errors.Add(new(path, "A zone is required."));
            return;
        }

        if (!ValidLabel(zone.DisplayName))
            errors.Add(new(path + ".displayName", "Use a display name of 1–1024 characters without control characters."));
        ValidateSensitivity(zone.Sensitivity, path + ".sensitivity", errors);

        if (zone.Geometry is { } geometry)
        {
            var geometryPath = path + ".geometry";
            ValidateId(geometry.Id, geometryPath + ".id", zoneIds, errors);
            ValidateAxis(geometry.X, geometry.Width, geometryPath + ".x", geometryPath + ".w", errors);
            ValidateAxis(geometry.Y, geometry.Height, geometryPath + ".y", geometryPath + ".h", errors);
        }
        else
            errors.Add(new(path + ".geometry", "Zone geometry is required."));

        if (zone.Bindings is not { } bindings)
        {
            errors.Add(new(path + ".bindings", "A binding list is required."));
            return;
        }

        var gestures = new HashSet<(GestureKind, GestureDirection)>();
        for (var i = 0; i < bindings.Count; i++)
            ValidateBinding(bindings[i], zone.Geometry, $"{path}.bindings[{i}]", gestures, errors);
    }

    private static void ValidateAxis(double start, double length, string coordinatePath, string dimensionPath,
        List<ConfigurationError> errors)
    {
        var validStart = start is >= 0 and <= 1;
        if (!validStart)
            errors.Add(new(coordinatePath, "The coordinate must be finite and between 0 and 1."));
        if (!(length is > 0 and <= 1))
            errors.Add(new(dimensionPath, "The dimension must be finite, greater than 0, and at most 1."));
        else if (validStart && start + length > 1)
            errors.Add(new(dimensionPath, "The zone extends beyond the normalized touchpad bounds."));
    }

    internal static bool ValidLabel(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 1024 && !value.Any(char.IsControl);

    private static void ValidateId(string? id, string path, HashSet<string> ids, List<ConfigurationError> errors)
    {
        if (!ValidLabel(id) || id != id!.Trim())
            errors.Add(new(path, "An identifier without leading or trailing whitespace is required."));
        else if (!ids.Add(id))
            errors.Add(new(path, $"Duplicate identifier '{id}'."));
    }

    private static void ValidateBinding(GestureBinding? binding, Zone? geometry, string path,
        HashSet<(GestureKind, GestureDirection)> gestures, List<ConfigurationError> errors)
    {
        if (binding is null)
        {
            errors.Add(new(path, "A gesture binding is required."));
            return;
        }

        if (!Enum.IsDefined(binding.Gesture))
            errors.Add(new(path + ".gesture", "Unknown gesture type."));
        else if (!SupportsDirection(binding.Gesture, binding.Direction, geometry))
            errors.Add(new(path + ".direction", "Direction must be none or match the slide zone's long axis."));
        else if (!gestures.Add((binding.Gesture, binding.Direction)))
            errors.Add(new(path, "This gesture and direction are already bound in the zone."));

        if (binding.Operation is { } operation && (!Enum.IsDefined(operation) ||
            binding.Gesture != GestureKind.Slide || binding.Direction == GestureDirection.None ||
            binding.Action?.Type is not (DefaultSlideConfiguration.Volume or DefaultSlideConfiguration.Brightness or ActionConfig.ClipboardType)))
            errors.Add(new(path + ".operation", "Choose a directional volume, brightness or clipboard slide for this operation."));

        if (binding.Action?.Type == ActionConfig.ShortcutType)
        {
            if (binding.Gesture is not (GestureKind.Tap or GestureKind.DoubleTap) ||
                binding.Action.Shortcut?.Valid() != true || binding.Feedback != null ||
                binding.Action != new ActionConfig(ActionConfig.ShortcutType) { Shortcut = binding.Action.Shortcut })
                errors.Add(new(path + ".action", "Choose a valid shortcut for a tap or double tap."));
            return;
        }
        if (binding.Action?.Shortcut != null)
            errors.Add(new(path + ".action.shortcut", "Only keyboard actions accept a shortcut."));
        if (binding.Action?.Type == ActionConfig.ClipboardType)
        {
            if (binding.Gesture != GestureKind.Slide || binding.Direction == GestureDirection.None ||
                binding.Feedback != null || binding.Action.Minimum != null || binding.Action.Maximum != null ||
                binding.Action.Sensitivity is { } speed && (!double.IsFinite(speed) || speed < 1 || speed > 50))
                errors.Add(new(path + ".action", "Clipboard History requires a directional swipe and sensitivity from 1 to 50."));
            return;
        }
        if (binding.IsSuppressed)
        {
            if (binding.Enabled || binding.Action != new ActionConfig(GestureBinding.NoAction) || binding.Feedback is not null)
                errors.Add(new(path, "An explicitly unassigned gesture must be disabled and cannot have action settings."));
        }
        else
            ValidateAction(binding.Action, path + ".action", errors);
        if (binding.Feedback is { } feedback)
            ValidateFeedback(feedback, path + ".feedback", errors);
    }

    public static bool SupportsDirection(GestureKind gesture, GestureDirection direction, Zone? geometry)
    {
        if (direction == GestureDirection.None)
            return true;
        if (gesture != GestureKind.Slide || !Enum.IsDefined(direction))
            return false;

        return geometry is null || (geometry.Width >= geometry.Height
            ? direction is GestureDirection.Left or GestureDirection.Right
            : direction is GestureDirection.Up or GestureDirection.Down);
    }

    private static void ValidateAction(ActionConfig? action, string path, List<ConfigurationError> errors)
    {
        if (action is null || string.IsNullOrWhiteSpace(action.Type))
        {
            errors.Add(new(path + ".type", "An action identifier is required."));
            return;
        }
        if (action.Type is not (DefaultSlideConfiguration.Brightness or DefaultSlideConfiguration.Volume))
        {
            errors.Add(new(path + ".type", $"Unsupported action identifier '{action.Type}'."));
            return;
        }

        ValidateLevelParameters(action, path, errors);
    }

    internal static void ValidateLevelParameters(ActionConfig action, string path, List<ConfigurationError> errors)
    {
        ValidateSensitivityValue(action.Sensitivity, path + ".sensitivity", errors);
        if (action.Minimum is < 0 or > 100)
            errors.Add(new(path + ".minimum", "Minimum must be between 0 and 100."));
        if (action.Maximum is < 0 or > 100)
            errors.Add(new(path + ".maximum", "Maximum must be between 0 and 100."));
        if (action.Minimum > action.Maximum)
            errors.Add(new(path + ".maximum", "Maximum must be at least the minimum."));
    }

    private static void ValidateSensitivity(SensitivityConfiguration? sensitivity, string path,
        List<ConfigurationError> errors)
    {
        if (sensitivity is null)
            return;
        ValidateSensitivityValue(sensitivity.Brightness, path + ".brightness", errors);
        ValidateSensitivityValue(sensitivity.Volume, path + ".volume", errors);
    }

    private static void ValidateSensitivityValue(double? value, string path, List<ConfigurationError> errors)
    {
        if (value is { } points && (!double.IsFinite(points) || points <= 0))
            errors.Add(new(path, "Sensitivity must be a finite positive number."));
    }

    private static void ValidateFeedback(FeedbackConfiguration? feedback, string path,
        List<ConfigurationError> errors)
    {
        if (feedback is null)
        {
            errors.Add(new(path, "Feedback settings are required."));
            return;
        }

        if (feedback.DurationMilliseconds is < 100 or > 10000)
            errors.Add(new(path + ".durationMilliseconds", "Feedback duration must be between 100 and 10000 ms."));
        if (feedback.Width is < 120 or > 1024)
            errors.Add(new(path + ".width", "Feedback width must be between 120 and 1024 device-independent units."));
        if (feedback.Height is < 48 or > 512)
            errors.Add(new(path + ".height", "Feedback height must be between 48 and 512 device-independent units."));
        if (!Enum.IsDefined(feedback.Position))
            errors.Add(new(path + ".position", "Unknown feedback position."));
        if (!Enum.IsDefined(feedback.Theme))
            errors.Add(new(path + ".theme", "Unknown feedback theme."));
        ValidateWidgetDesign(feedback.VolumeWidget, path + ".volumeWidget", errors);
        ValidateWidgetDesign(feedback.BrightnessWidget, path + ".brightnessWidget", errors);
    }

    private static void ValidateWidgetDesign(WidgetDesign? design, string path, List<ConfigurationError> errors)
    {
        if (design is null)
            return;
        if (design.Width is < 120 or > 1024)
            errors.Add(new(path + ".width", "Widget width must be between 120 and 1024."));
        if (design.Height is < 48 or > 512)
            errors.Add(new(path + ".height", "Widget height must be between 48 and 512."));
        if (design.Effect is { } effect && !Enum.IsDefined(effect))
            errors.Add(new(path + ".effect", "Unknown widget effect."));
        if (design.EffectStrength is < 0 or > 100)
            errors.Add(new(path + ".effectStrength", "Effect strength must be between 0 and 100."));
        if (design.Layout is { } layout && !Enum.IsDefined(layout))
            errors.Add(new(path + ".layout", "Unknown widget layout."));
        if (design.Palette is { } palette && !Enum.IsDefined(palette))
            errors.Add(new(path + ".palette", "Unknown widget palette."));
        if (design.Accent is { } accent && !WidgetDesign.IsAccent(accent))
            errors.Add(new(path + ".accent", "Use a widget color in #RRGGBB format."));
        if (design.Anchor is { } anchor &&
            (!(anchor.X >= 0 && anchor.X <= 1) || !(anchor.Y >= 0 && anchor.Y <= 1)))
            errors.Add(new(path + ".anchor", "Widget position must be inside the screen area."));
    }
}
