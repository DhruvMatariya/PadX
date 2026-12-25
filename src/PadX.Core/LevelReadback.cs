namespace PadX.Core;

public enum VolumeReadback { Confirmed, Adjusted, Unchanged, Unexpected }

/// <summary>Converts a hardware percentage to a scalar and checks observed volume changes.</summary>
public static class LevelReadback
{
    public const double ScalarResolution = 0.0005;

    public static double ToScalar(int percent) => Math.Clamp(percent, 0, 100) / 100d;

    public static bool ConfirmsVolume(double before, double requested, double after) =>
        before is >= 0 and <= 1 && requested is >= 0 and <= 1 && after is >= 0 and <= 1 &&
        (Math.Abs(after - requested) <= ScalarResolution ||
         (Math.Abs(after - requested) <= 0.01 && Math.Sign(after - before) == Math.Sign(requested - before) &&
          Math.Abs(after - before) > ScalarResolution));

    /// <summary>Distinguishes an observed hardware adjustment from a failed or still-pending target.</summary>
    public static VolumeReadback ObserveVolume(double before, double requested, double after)
    {
        if (ConfirmsVolume(before, requested, after))
            return VolumeReadback.Confirmed;
        if (!(before is >= 0 and <= 1 && requested is >= 0 and <= 1 && after is >= 0 and <= 1))
            return VolumeReadback.Unexpected;
        if (Math.Abs(after - before) <= ScalarResolution)
            return VolumeReadback.Unchanged;
        return Math.Sign(after - before) == Math.Sign(requested - before)
            ? VolumeReadback.Adjusted : VolumeReadback.Unexpected;
    }
}
