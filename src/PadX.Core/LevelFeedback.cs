using PadX.Core.Configuration;

namespace PadX.Core;

/// <summary>A confirmed level change ready for presentation.</summary>
public readonly record struct LevelFeedback(string ActionType, int Percent)
{
    internal static FeedbackConfiguration DefaultSettings { get; } = new();
    public FeedbackConfiguration Settings { get; init; } = DefaultSettings;
}

/// <summary>Keeps the newest feedback update and its expiry independently of the UI thread.</summary>
public sealed class LevelFeedbackBuffer(TimeSpan visibleFor, TimeProvider? timeProvider = null) : IDisposable
{
    private readonly object gate = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private LevelFeedback? latest;
    private long updatedAt;
    private TimeSpan duration;
    private bool refreshPending;
    private bool disposed;

    /// <summary>Stores an update and returns true when the presenter should schedule a refresh.</summary>
    public bool Publish(LevelFeedback value, TimeSpan? durationOverride = null)
    {
        lock (gate)
        {
            if (disposed)
                return false;

            latest = value;
            duration = durationOverride ?? visibleFor;
            updatedAt = clock.GetTimestamp();
            if (refreshPending)
                return false;

            refreshPending = true;
            return true;
        }
    }

    public (LevelFeedback? Feedback, TimeSpan Remaining) Read()
    {
        lock (gate)
        {
            refreshPending = false;
            if (latest is null)
                return (null, TimeSpan.Zero);

            var remaining = duration - clock.GetElapsedTime(updatedAt);
            if (remaining <= TimeSpan.Zero)
            {
                latest = null;
                return (null, TimeSpan.Zero);
            }
            return (latest, remaining);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            latest = null;
            refreshPending = false;
        }
    }
}
