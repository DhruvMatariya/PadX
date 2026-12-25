namespace PadX.Core;

/// <summary>Timing and distance limits for a single touchpad recognizer. Distances use normalized touchpad units.</summary>
public sealed record GestureThresholds
{
    public TimeSpan TapMaxDuration { get; init; } = TimeSpan.FromMilliseconds(200);
    public double TapMaxMovement { get; init; } = 0.02;
    public TimeSpan DoubleTapInterval { get; init; } = TimeSpan.FromMilliseconds(300);
    public double DoubleTapMaxDistance { get; init; } = 0.05;
    public TimeSpan HoldDuration { get; init; } = TimeSpan.FromMilliseconds(500);
    public double HoldMaxMovement { get; init; } = 0.02;
    public double SlideMinMovement { get; init; } = 0.04;
    public double SlideMaxCrossAxisMovement { get; init; } = 0.025;
    public TimeSpan MaxFrameGap { get; init; } = TimeSpan.FromMilliseconds(250);

    internal void Validate()
    {
        if (TapMaxDuration <= TimeSpan.Zero || DoubleTapInterval <= TimeSpan.Zero ||
            HoldDuration < TapMaxDuration || MaxFrameGap <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(GestureThresholds),
                "Timing limits must be positive and hold duration must be at least the tap duration limit.");
        }

        if (!(TapMaxMovement is > 0 and <= 1 && DoubleTapMaxDistance is > 0 and <= 1 &&
            HoldMaxMovement is > 0 and <= 1 && SlideMinMovement is > 0 and <= 1 &&
            SlideMaxCrossAxisMovement is > 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(GestureThresholds),
                "Movement limits must be finite and in (0, 1].");
        }
    }
}
