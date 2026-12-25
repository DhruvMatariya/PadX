using System.Threading.Channels;

namespace PadX.Core;

/// <summary>Queues one configured level action per slide and serializes all hardware access.</summary>
public sealed class SlideActionRunner : IAsyncDisposable
{
    private const double DefaultSensitivity = 500;
    private const int CursorIdleMilliseconds = 250;
    private readonly object gate = new();
    private readonly Channel<Slide> queue = Channel.CreateUnbounded<Slide>(new() { SingleReader = true });
    private readonly HashSet<Slide> outstanding = [];
    private readonly Func<string, ILevelControl> openControl;
    private readonly Action<Exception> reportError;
    private readonly Task worker;
    private readonly Action<string>? diagnostic;
    private readonly ICursorLock? cursorLock;
    private readonly Action<LevelFeedback>? feedback;
    private Slide? active;
    private bool disposed;

    public SlideActionRunner(Func<string, ILevelControl> openControl, Action<Exception> reportError,
        Action<string>? diagnostic = null, ICursorLock? cursorLock = null, Action<LevelFeedback>? feedback = null)
    {
        this.openControl = openControl ?? throw new ArgumentNullException(nameof(openControl));
        this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
        this.diagnostic = diagnostic;
        this.cursorLock = cursorLock;
        this.feedback = feedback;
        worker = Task.Run(WorkAsync);
    }

    public void Submit(GestureEvent gesture, bool startsSlide, double usableTravel = 1,
        bool cursorLockEnabled = true)
    {
        if (gesture.Gesture != GestureKind.Slide || !double.IsFinite(gesture.Delta) || gesture.Delta == 0)
            return;

        lock (gate)
        {
            if (disposed)
                return;

            var key = (gesture.StartedAt, gesture.ContactId, gesture.ZoneId);
            if (active is { } current)
            {
                if (current.Key == key)
                    current.Execute(-gesture.Delta);
                return;
            }

            if (!startsSlide)
                return;

            var binding = gesture.Binding;
            if (binding is null || binding.Gesture != GestureKind.Slide ||
                binding.ZoneId != gesture.ZoneId || binding.Actions.Count != 1)
                return;

            var config = binding.Actions[0];
            var sensitivity = config.Sensitivity ?? DefaultSensitivity;
            var minimum = config.Minimum ?? 0;
            var maximum = config.Maximum ?? 100;
            if (!double.IsFinite(sensitivity) || sensitivity <= 0 ||
                !(usableTravel is > 0 and <= 1) ||
                minimum < 0 || maximum > 100 || minimum > maximum)
                return;

            var requiresLock = config.LockCursor ??
                (config.Type is DefaultSlideConfiguration.Volume or DefaultSlideConfiguration.Brightness);
            var slide = new Slide(key, config.Type, sensitivity, usableTravel, minimum, maximum,
                cursorLockEnabled && requiresLock ? cursorLock : null, diagnostic);
            active = slide;
            outstanding.Add(slide);
            // The first event contains the displacement used to lock. Start level changes on the next sample.
            queue.Writer.TryWrite(slide);
        }
    }

    /// <summary>Completes the active slide, optionally discarding its pending adjustments.</summary>
    public void EndSlide(bool completed, string? cancellationReason = null)
    {
        lock (gate)
        {
            active?.End(cancel: !completed, completed ? "finger lifted" : cancellationReason ?? "gesture cancelled");
            active = null;
        }
    }

    internal void RefreshCursorLock()
    {
        lock (gate)
            active?.RefreshCursorLock();
    }

    internal void ReleaseCursorLock(string reason)
    {
        lock (gate)
            active?.ReleaseCursorLock(reason);
    }

    public void CancelAll(string reason = "engine reset")
    {
        lock (gate)
        {
            foreach (var slide in outstanding)
                slide.End(cancel: true, reason);
            active = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                CancelAll("shutdown");
                queue.Writer.TryComplete();
            }
        }
        await worker.ConfigureAwait(false);
    }

    private async Task WorkAsync()
    {
        await foreach (var slide in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await RunSlideAsync(slide).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                slide.End(cancel: true, "action failed");
                try { reportError(new InvalidOperationException($"PadX {slide.Type} action failed: {ex.Message}", ex)); }
                catch (Exception) { /* A diagnostic subscriber cannot stop the worker. */ }
            }
            finally
            {
                lock (gate)
                    outstanding.Remove(slide);
            }
        }
    }

    private async Task RunSlideAsync(Slide slide)
    {
        if (slide.Cancelled)
        {
            diagnostic?.Invoke($"PadX {slide.Type}: slide cancelled before device access.");
            return;
        }

        using var control = openControl(slide.Type);
        if (slide.Cancelled)
            return;
        var written = control.ReadLevel();
        double target = written;
        var permitted = control.SupportedLevels?.Where(level => level >= slide.Minimum && level <= slide.Maximum)
            .Distinct().Order().ToArray();
        if (permitted is { Length: 0 })
            throw new InvalidOperationException("The device has no supported level within the configured bounds.");

        slide.TryAcquireCursorLock();

        var loggedUnchanged = false;
        await foreach (var _ in slide.Signals.ReadAllAsync().ConfigureAwait(false))
        {
            if (slide.TakePending() is not { } change)
                continue;
            target = change.Apply(target);
            var next = permitted is null
                ? (int)Math.Round(target, MidpointRounding.AwayFromZero)
                : permitted.MinBy(level => Math.Abs(level - target));

            if (slide.Cancelled)
                continue;
            if (next == written)
            {
                if (!loggedUnchanged)
                {
                    loggedUnchanged = true;
                    diagnostic?.Invoke($"PadX {slide.Type}: requested level rounds or clamps to the current {written}%.");
                }
                continue;
            }

            var changeResult = control.SetLevel(next);
            written = next;
            if (changeResult.After != changeResult.Before && !slide.Cancelled)
            {
                try { feedback?.Invoke(new LevelFeedback(slide.Type, changeResult.After)); }
                catch (Exception ex)
                {
                    try { diagnostic?.Invoke($"Level feedback failed: {ex.Message}"); }
                    catch (Exception) { /* Feedback cannot stop the action worker. */ }
                }
            }
        }
    }

    private sealed class Slide((DateTimeOffset, int, string) key, string type, double sensitivity, double usableTravel,
        int minimum, int maximum, ICursorLock? cursorLock, Action<string>? diagnostic) : IAction
    {
        private readonly object gate = new();
        private readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true
        });
        private Adjustment? pending;
        private bool ended;
        private bool cancelled;
        private long cursorDeadline = Environment.TickCount64 + CursorIdleMilliseconds;
        private ICursorLockLease? cursorLease;

        public (DateTimeOffset, int, string) Key { get; } = key;
        public string Type { get; } = type;
        public int Minimum { get; } = minimum;
        public int Maximum { get; } = maximum;
        public ChannelReader<bool> Signals => signals.Reader;

        public bool Cancelled
        {
            get { lock (gate) return cancelled; }
        }

        public void Execute(double delta)
        {
            lock (gate)
            {
                if (ended)
                    return;

                var points = Math.Clamp(delta / usableTravel * sensitivity, -100, 100);
                pending = pending is { } batch
                    ? batch.Append(points, Minimum, Maximum)
                    : new Adjustment(points, Minimum, Maximum);
                signals.Writer.TryWrite(true);
            }
        }

        public Adjustment? TakePending()
        {
            lock (gate)
            {
                var batch = pending;
                pending = null;
                return batch;
            }
        }

        public void TryAcquireCursorLock()
        {
            lock (gate)
            {
                if (ended || cursorLock is null || cursorDeadline <= Environment.TickCount64)
                    return;
                try { cursorLease = cursorLock.Acquire(cursorDeadline); }
                catch (Exception ex) { ReportCursorError("installation", ex); }
            }
        }

        public void RefreshCursorLock()
        {
            lock (gate)
            {
                var now = Environment.TickCount64;
                if (cursorLock is null || cursorDeadline <= now)
                    return;
                cursorDeadline = now + CursorIdleMilliseconds;
                try { cursorLease?.Renew(cursorDeadline); }
                catch (Exception ex)
                {
                    ReleaseCursorLock("heartbeat failed");
                    ReportCursorError("heartbeat", ex);
                }
            }
        }

        public void ReleaseCursorLock(string reason)
        {
            lock (gate)
            {
                cursorDeadline = 0;
                var lease = cursorLease;
                cursorLease = null;
                try { lease?.Release(reason); }
                catch (Exception ex) { ReportCursorError("release", ex); }
            }
        }

        private void ReportCursorError(string operation, Exception ex)
        {
            try { diagnostic?.Invoke($"Cursor lock {operation} failed: {ex.Message}"); }
            catch (Exception) { /* A diagnostic subscriber cannot stop the action worker. */ }
        }

        public void End(bool cancel, string reason)
        {
            lock (gate)
            {
                ended = true;
                ReleaseCursorLock(reason);
                if (cancel)
                {
                    pending = null;
                    cancelled = true;
                }
                signals.Writer.TryComplete();
            }
        }
    }

    // Combining clipped increments preserves reversals at the bounds while a write is in flight.
    private readonly record struct Adjustment(double Offset, double Lower, double Upper)
    {
        public double Apply(double value) => Math.Clamp(value + Offset, Lower, Upper);

        public Adjustment Append(double points, double minimum, double maximum) =>
            new(Offset + points, Math.Clamp(Lower + points, minimum, maximum),
                Math.Clamp(Upper + points, minimum, maximum));
    }
}
