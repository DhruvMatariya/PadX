using System.Threading.Channels;
using PadX.Core.Configuration;

namespace PadX.Core;

/// <summary>Queues one configured level action per slide and serializes all hardware access.</summary>
public sealed class SlideActionRunner : IAsyncDisposable
{
    private const int CursorIdleMilliseconds = 250;
    private readonly object gate = new();
    public const int MaximumOutstanding = 32;
    private readonly Channel<Slide> queue = Channel.CreateBounded<Slide>(
        new BoundedChannelOptions(MaximumOutstanding) { SingleReader = true });
    private long rejected;
    public long RejectedActions => Interlocked.Read(ref rejected);
    public int OutstandingActions { get { lock (gate) return outstanding.Count; } }

    // Admission and disposal share gate. The count includes the running action,
    // so a reserved slot always fits and a rejected slide never becomes active.
    private bool HasCapacity()
    {
        if (outstanding.Count < MaximumOutstanding)
            return true;
        if (Interlocked.Increment(ref rejected) == 1)
        {
            try { diagnostic?.Invoke("Action backlog full. New gestures are skipped until a slot opens."); }
            catch (Exception) { /* Diagnostics are optional. */ }
        }
        return false;
    }
    private readonly HashSet<Slide> outstanding = [];
    internal LevelActionRegistry Registry { get; }
    private readonly Action<Exception> reportError;
    private readonly Task worker;
    private readonly Action<string>? diagnostic;
    private readonly ICursorLock? cursorLock;
    private readonly Action<LevelFeedback>? feedback;
    public event Action<string, int>? LevelApplied;
    public IGestureActions? GestureActions { get; init; }

    internal void SubmitTap(GestureEvent gesture)
    {
        if (gesture.Binding?.Actions is not [{ Type: ActionConfig.ShortcutType, Shortcut: { } shortcut }] ||
            !shortcut.Valid() || GestureActions == null)
            return;
        lock (gate)
        {
            if (disposed || !HasCapacity())
                return;
            var tap = new Slide((gesture.StartedAt, gesture.ContactId, gesture.ZoneId), gesture.Binding.Actions[0],
                1, 1, 1, 0, 100, null, diagnostic, LevelFeedback.DefaultSettings);
            outstanding.Add(tap);
            queue.Writer.TryWrite(tap);
        }
    }

    private Slide? active;
    private bool disposed;

    public SlideActionRunner(Func<string, ILevelControl> openControl, Action<Exception> reportError,
        Action<string>? diagnostic = null, ICursorLock? cursorLock = null, Action<LevelFeedback>? feedback = null)
        : this(LevelActionRegistry.ForDefaultActions(openControl), reportError, diagnostic, cursorLock, feedback) { }

    public SlideActionRunner(LevelActionRegistry registry, Action<Exception> reportError,
        Action<string>? diagnostic = null, ICursorLock? cursorLock = null, Action<LevelFeedback>? feedback = null)
    {
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
        this.diagnostic = diagnostic;
        this.cursorLock = cursorLock;
        this.feedback = feedback;
        worker = Task.Run(WorkAsync);
    }

    public void Submit(GestureEvent gesture, bool startsSlide, double usableTravel = 1,
        bool cursorLockEnabled = true, ResolvedBinding? resolved = null)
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
                    current.Execute(gesture.Delta);
                return;
            }

            if (!startsSlide || !HasCapacity())
                return;

            var binding = gesture.Binding;
            var config = resolved?.Action ?? (binding is { Gesture: GestureKind.Slide } &&
                binding.ZoneId == gesture.ZoneId && binding.Actions.Count == 1 ? binding.Actions[0] : null);
            if (config is null)
                return;

            var sensitivity = resolved?.Sensitivity ?? config.Sensitivity ?? SensitivityConfiguration.BuiltInDefault;
            var minimum = config.Minimum ?? 0;
            var maximum = config.Maximum ?? 100;
            if (!double.IsFinite(sensitivity) || sensitivity <= 0 ||
                !(usableTravel is > 0 and <= 1) ||
                minimum < 0 || maximum > 100 || minimum > maximum)
                return;

            var requiresLock = resolved?.LockCursor ??
                (cursorLockEnabled && (config.LockCursor ?? Registry.LocksByDefault(config.Type)));
            var slide = new Slide(key, config, resolved?.DeltaMultiplier ?? -1, sensitivity, usableTravel, minimum, maximum,
                requiresLock ? cursorLock : null, diagnostic, resolved?.Feedback ?? LevelFeedback.DefaultSettings);
            active = slide;
            outstanding.Add(slide);
            // The first event contains the displacement used to lock. Start level changes on the next sample.
            queue.Writer.TryWrite(slide);
        }
    }

    internal void FinalMovement(double delta)
    {
        lock (gate)
            if (active?.Type == ActionConfig.ClipboardType && double.IsFinite(delta))
                active.Execute(delta);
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

    internal void ReportBindingError(string zoneId, Exception error)
    {
        try { reportError(new InvalidOperationException($"PadX binding for '{zoneId}': {error.Message}", error)); }
        catch (Exception) { /* A diagnostic subscriber cannot stop input. */ }
    }

    internal void ReportUnboundSlide(string profileId, string zoneId, GestureDirection direction, bool disabled)
    {
        try { diagnostic?.Invoke($"PadX [{profileId}] {zoneId} {direction}: {(disabled ? "binding is disabled" : "no binding")}."); }
        catch (Exception) { /* A diagnostic subscriber cannot stop input. */ }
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
                if (slide.Cancelled)
                    continue;
                if (slide.Action.Shortcut is { } shortcut)
                    GestureActions!.Send(shortcut);
                else if (slide.Type == ActionConfig.ClipboardType)
                    await NavigateAsync(slide).ConfigureAwait(false);
                else
                    await RunSlideAsync(slide).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (slide.Cancelled)
            {
            }
            catch (Exception ex)
            {
                slide.End(cancel: true, "action failed");
                var failure = slide.Type == ActionConfig.ClipboardType
                    ? new InvalidOperationException("Clipboard History action failed. Check PadX and Windows Clipboard History settings.")
                    : new InvalidOperationException($"PadX {slide.Type} action failed: {ex.Message}", ex);
                try { reportError(failure); }
                catch (Exception) { /* A diagnostic subscriber cannot stop the worker. */ }
            }
            finally
            {
                lock (gate)
                    outstanding.Remove(slide);
                slide.Cancellation?.Dispose();
            }
        }
    }

    private async Task NavigateAsync(Slide slide)
    {
        var token = slide.Cancellation!.Token;
        slide.TryAcquireCursorLock();
        var actions = GestureActions ?? throw new InvalidOperationException("Clipboard History is unavailable.");
        await using var session = await actions.OpenClipboardAsync(token).ConfigureAwait(false);
        await foreach (var signal in slide.Signals.ReadAllAsync(token).ConfigureAwait(false))
            await session.MoveAsync(slide.Offset, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await session.CommitAsync(slide.Offset, token).ConfigureAwait(false);
    }

    private async Task RunSlideAsync(Slide slide)
    {
        if (slide.Cancelled)
        {
            diagnostic?.Invoke($"PadX {slide.Type}: slide cancelled before device access.");
            return;
        }

        using var control = Registry.Open(slide.Action);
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
            if (!slide.Cancelled)
            {
                try { LevelApplied?.Invoke(slide.Type, changeResult.After); }
                catch (Exception) { /* Optional diagnostics cannot interrupt hardware control. */ }
            }
            if (changeResult.After != changeResult.Before && !slide.Cancelled && slide.Feedback.Enabled)
            {
                try { feedback?.Invoke(new LevelFeedback(slide.Type, changeResult.After) { Settings = slide.Feedback }); }
                catch (Exception ex)
                {
                    try { diagnostic?.Invoke($"Level feedback failed: {ex.Message}"); }
                    catch (Exception) { /* Feedback cannot stop the action worker. */ }
                }
            }
        }
    }

    private sealed class Slide((DateTimeOffset, int, string) key, ActionConfig action, int deltaMultiplier, double sensitivity, double usableTravel,
        int minimum, int maximum, ICursorLock? cursorLock, Action<string>? diagnostic, FeedbackConfiguration feedback) : IAction
    {
        private readonly object gate = new();
        private readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true
        });
        public CancellationTokenSource? Cancellation { get; } =
            action.Type == ActionConfig.ClipboardType ? new() : null;
        private double offset;
        public double Offset { get { lock (gate) return offset; } }
        private Adjustment? pending;
        private bool ended;
        private bool cancelled;
        private long cursorDeadline = Environment.TickCount64 + CursorIdleMilliseconds;
        private ICursorLockLease? cursorLease;

        public (DateTimeOffset, int, string) Key { get; } = key;
        public ActionConfig Action { get; } = action;
        public string Type => Action.Type;
        public FeedbackConfiguration Feedback { get; } = feedback;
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

                if (Cancellation != null)
                {
                    offset += deltaMultiplier * delta / usableTravel * sensitivity;
                    signals.Writer.TryWrite(true);
                    return;
                }
                var points = Math.Clamp(deltaMultiplier * delta / usableTravel * sensitivity, -100, 100);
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
                if (cancel && !cancelled)
                {
                    pending = null;
                    cancelled = true;
                    if (Cancellation != null)
                        _ = Cancellation.CancelAsync();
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
