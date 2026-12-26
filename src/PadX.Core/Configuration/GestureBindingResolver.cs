namespace PadX.Core.Configuration;

/// <summary>The action and settings selected for a gesture using its landing context.</summary>
public sealed record ResolvedBinding(
    string ZoneId, GestureKind Gesture, GestureDirection Direction, ActionConfig Action,
    double Sensitivity, FeedbackConfiguration Feedback, bool LockCursor)
{
    // Resolve polarity once at lock so reversing travel reverses the same adjustment.
    public int DeltaMultiplier { get; init; } = -1;
    public string? ProfileId { get; init; }
}

public sealed class GestureBindingResolver(LevelActionRegistry registry)
{
    public ResolvedBinding? Resolve(PadXConfiguration configuration, ProfileConfiguration profile,
        ZoneConfiguration landingZone, GestureEvent gesture)
    {
        if (!profile.Enabled || !landingZone.Enabled || gesture.ZoneId != landingZone.Geometry.Id ||
            !profile.Zones.Contains(landingZone) ||
            gesture.Gesture != GestureKind.Slide ||
            landingZone.FindBinding(gesture.Gesture, gesture.Direction) is not { Enabled: true, IsSuppressed: false } binding)
            return null;

        if (binding.Action.Type == ActionConfig.ClipboardType)
        {
            if (!configuration.Global.ClipboardHistoryEnabled)
                return null;
            return new(landingZone.Geometry.Id, gesture.Gesture, gesture.Direction, binding.Action,
                binding.Action.Sensitivity ?? 12, configuration.Global.Feedback,
                configuration.Global.CursorLock.Enabled && (binding.Action.LockCursor ?? true))
            {
                ProfileId = profile.Id,
                DeltaMultiplier = binding.Operation is { } historyOperation &&
                    historyOperation != GestureBinding.ClipboardDefault(gesture.Direction) ? -1 : 1
            };
        }

        var sensitivity = ConfigurationPrecedence.ResolveSensitivity(configuration.Global, profile, landingZone, binding);
        var action = binding.Action with
        {
            Sensitivity = sensitivity,
            Minimum = binding.Action.Minimum ?? 0,
            Maximum = binding.Action.Maximum ?? 100
        };
        var registration = registry.Resolve(action);
        return new(landingZone.Geometry.Id, gesture.Gesture, gesture.Direction, action, sensitivity,
            ConfigurationPrecedence.ResolveFeedback(configuration.Global, binding),
            configuration.Global.CursorLock.Enabled && (action.LockCursor ?? registration.LockCursorByDefault))
        {
            DeltaMultiplier = binding.Operation is { } operation &&
                operation != GestureBinding.DefaultOperation(gesture.Direction) ? 1 : -1,
            ProfileId = profile.Id
        };
    }
}
