namespace PadX.Core;

/// <summary>Recognizes gestures from an ordered stream of frames for one touchpad.</summary>
/// <remarks>Use one instance per device. Serialize calls and reset it on device or input-session changes.</remarks>
public sealed class GestureRecognizer
{
    private readonly Zone[] zones;
    private readonly GestureThresholds thresholds;
    // The recognizer consumes frames serially. Keep the previous IDs intact until
    // validation and landing selection finish, then recycle their storage.
    private HashSet<int> previousDownIds = [];
    private HashSet<int> downIds = [];
    private readonly HashSet<int> confidentIds = [];
    private TrackedGesture? active;
    private PendingTap? pendingTap;
    private bool waitForRelease;
    private DateTimeOffset? lastTimestamp;
    private DateTimeOffset? lastFrameAt;
    private static readonly TimeSpan RetouchWindow = TimeSpan.FromMilliseconds(150);
    private (TrackedGesture Slide, Contact End, DateTimeOffset At)? recentSlide;

    // A hybrid frame may contain the final sample of one slide and a fresh landing.
    // Never infer a release from an ID swap or a second finger.
    internal Contact? PairedRelease(ContactFrame? frame)
    {
        if (!IsSlideActive || frame?.Contacts is not [var first, var second] ||
            first.IsTipDown == second.IsTipDown || first.Id == second.Id ||
            !first.IsConfident || !second.IsConfident)
            return null;
        var up = first.IsTipDown ? second : first;
        var down = first.IsTipDown ? first : second;
        return up.Id == active!.Landing.Id && down.Id >= 0 && !previousDownIds.Contains(down.Id) &&
            IsNormalized(down.X) && IsNormalized(down.Y) && IsNormalized(up.X) && IsNormalized(up.Y) &&
            frame.Timestamp >= lastTimestamp && frame.Timestamp - lastFrameAt <= thresholds.MaxFrameGap
            ? up : null;
    }

    internal string? DiagnosticReason { get; private set; }
    internal string? LandingZone => active?.Zone.Id;
    internal GestureEvent? PendingTapEvent => pendingTap?.Event;
    internal TimeSpan TapDelay => thresholds.DoubleTapInterval;
    internal GestureEvent? ConfirmPending(GestureEvent expected)
    {
        if (!ReferenceEquals(pendingTap?.Event, expected))
            return null;
        pendingTap = null;
        return expected;
    }

    internal bool IsSlideActive => active?.Phase == Phase.SlideLocked;
    internal bool SlideCompleted { get; private set; }
    internal double SlideLockDistance => thresholds.SlideMinMovement;
    internal string? CancellationReason { get; private set; }

    public GestureRecognizer(IEnumerable<Zone> zones, GestureThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(zones);
        this.zones = zones.ToArray();
        this.thresholds = thresholds ?? new GestureThresholds();
        this.thresholds.Validate();

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in this.zones)
        {
            if (zone is null || string.IsNullOrWhiteSpace(zone.Id) || !ids.Add(zone.Id) ||
                !IsNormalized(zone.X) || !IsNormalized(zone.Y) ||
                !(zone.Width > 0 && zone.Height > 0 && zone.Width <= 1 && zone.Height <= 1) ||
                zone.X + zone.Width > 1 || zone.Y + zone.Height > 1)
            {
                throw new ArgumentException("Zones must have unique IDs and positive rectangles within the pad.", nameof(zones));
            }
        }
    }

    /// <summary>Processes a frame and returns any gestures recognized in emission order.</summary>
    /// <param name="frame">A complete frame, or null to signal missing input.</param>
    /// <param name="profile">The effective binding context to snapshot if a finger lands on this frame.</param>
    public IReadOnlyList<GestureEvent> ProcessFrame(ContactFrame? frame, Profile? profile = null)
    {
        if (PairedRelease(frame) is { } up)
            ProcessFrame(new ContactFrame(frame!.Timestamp, [up]), profile, null);
        return ProcessFrame(frame, profile, null);
    }

    internal IReadOnlyList<GestureEvent> ProcessFrameWithLandingContext(ContactFrame? frame,
        Func<(IReadOnlyList<Zone> Zones, Profile Profile)> selectLandingContext) =>
        ProcessFrame(frame, null, selectLandingContext);

    private IReadOnlyList<GestureEvent> ProcessFrame(ContactFrame? frame, Profile? profile,
        Func<(IReadOnlyList<Zone> Zones, Profile Profile)>? selectLandingContext)
    {
        SlideCompleted = false;
        DiagnosticReason = null;
        CancellationReason = null;
        if (frame?.Contacts is null || frame.Timestamp < lastTimestamp)
        {
            LoseInput();
            return [];
        }

        downIds.Clear();
        confidentIds.Clear();
        var downCount = 0;
        Contact? down = null;
        Contact? release = null;
        foreach (var contact in frame.Contacts)
        {
            if (contact.IsTipDown)
                downIds.Add(contact.Id);
            if (!contact.IsConfident)
                continue;
            if (contact.Id < 0 || !IsNormalized(contact.X) || !IsNormalized(contact.Y) ||
                !confidentIds.Add(contact.Id))
            {
                LoseInput();
                return [];
            }

            if (contact.IsTipDown)
            {
                down = contact;
                downCount++;
            }
            else if (contact.Id == active?.Landing.Id)
                release = contact;
        }

        var events = new List<GestureEvent>();
        var now = frame.Timestamp;
        if (recentSlide is { } prior && (now - prior.At > RetouchWindow || downIds.Count > downCount))
            recentSlide = null;
        ExpireTap(now, events);
        if (active is not null && now - lastFrameAt > thresholds.MaxFrameGap)
        {
            CancellationReason = "stale input";
            Cancel(events, down is not null);
        }
        lastTimestamp = lastFrameAt = now;

        if (waitForRelease)
        {
            waitForRelease = down is not null;
        }
        else if (downCount > 1)
        {
            CancellationReason ??= "second finger";
            Cancel(events, fingersStillDown: true);
        }
        else if (active is { } tracking)
        {
            if (down is { } current && current.Id == tracking.Landing.Id)
                Track(tracking, current, now, events);
            else if (down is null && release is { } up)
                Finish(tracking, up, now, events);
            else
            {
                if (tracking.Phase == Phase.SlideLocked && frame.Contacts.Count == 0)
                    recentSlide = (tracking, tracking.LastContact, now);
                DiagnosticReason = "contact lost or replaced";
                Cancel(events, down is not null);
            }
        }
        else if (down is { } landing && !previousDownIds.Contains(landing.Id))
        {
            var context = selectLandingContext?.Invoke();
            Start(landing, now, context?.Profile ?? profile, context?.Zones ?? zones, events);
        }

        (previousDownIds, downIds) = (downIds, previousDownIds);
        return events;
    }

    /// <summary>Releases a deferred single tap when its double-tap window expires, even without another frame.</summary>
    /// <remarks>Use the same ordered time source as the frames. Holds require a confirming frame.</remarks>
    public IReadOnlyList<GestureEvent> AdvanceTime(DateTimeOffset timestamp)
    {
        if (timestamp < lastTimestamp)
            throw new ArgumentOutOfRangeException(nameof(timestamp), "Time must advance monotonically.");

        var events = new List<GestureEvent>();
        ExpireTap(timestamp, events);
        if (active is not null && timestamp - lastFrameAt > thresholds.MaxFrameGap)
            Cancel(events, fingersStillDown: true);
        lastTimestamp = timestamp;
        return events;
    }

    /// <summary>Clears all recognition state and establishes a new input session.</summary>
    public void Reset()
    {
        SlideCompleted = false;
        active = null;
        pendingTap = null;
        waitForRelease = false;
        recentSlide = null;
        previousDownIds.Clear();
        lastTimestamp = lastFrameAt = null;
    }

    private void Start(Contact landing, DateTimeOffset now, Profile? profile, IReadOnlyList<Zone> landingZones,
        List<GestureEvent> events)
    {
        var previous = recentSlide;
        recentSlide = null;
        var zone = landingZones.FirstOrDefault(zone => landing.X >= zone.X && landing.X <= zone.X + zone.Width &&
            landing.Y >= zone.Y && landing.Y <= zone.Y + zone.Height);
        if (zone is null)
        {
            DiagnosticReason = "outside the enabled zones";
            Cancel(events, fingersStillDown: true);
            return;
        }

        var snapshot = Snapshot(profile);
        if (pendingTap is { } first &&
            (first.Event.ZoneId != zone.Id || !SameContext(first.Event.Profile, snapshot, zone.Id) ||
             Distance(first.Landing, landing) > thresholds.DoubleTapMaxDistance))
        {
            EmitPendingTap(events);
        }

        // A nearby re-touch gets a fresh action and origin. Still require deliberate
        // movement outside tap jitter, and never carry a lock or offset across lifts.
        var quick = previous is { } prior && now - prior.At <= RetouchWindow &&
            prior.Slide.Zone == zone && Distance(prior.End, landing) <= 0.05 &&
            SameContext(prior.Slide.Profile, snapshot, zone.Id);
        active = new TrackedGesture(zone, landing, now, snapshot)
        {
            LockDistance = quick ? Math.Min(thresholds.SlideMinMovement, thresholds.TapMaxMovement)
                                 : thresholds.SlideMinMovement
        };
    }

    private void Track(TrackedGesture tracking, Contact contact, DateTimeOffset now, List<GestureEvent> events)
    {
        if (tracking.Phase == Phase.Held)
            return;

        var dx = contact.X - tracking.Landing.X;
        var dy = contact.Y - tracking.Landing.Y;
        var along = tracking.Horizontal ? dx : dy;
        var cross = tracking.Horizontal ? dy : dx;
        if (Math.Abs(cross) >= thresholds.SlideMaxCrossAxisMovement ||
            (Math.Abs(along) >= tracking.LockDistance && Math.Abs(cross) > Math.Abs(along)))
        {
            DiagnosticReason = "sideways movement";
            Cancel(events, fingersStillDown: true);
            return;
        }

        tracking.LastContact = contact;
        UpdateMovement(tracking, contact);
        if (!tracking.CanTap)
            EmitPendingTap(events);

        if (tracking.Phase == Phase.SlideLocked || Math.Abs(along) >= tracking.LockDistance)
        {
            var delta = along - tracking.LastSlidePosition;
            if (delta != 0)
            {
                EmitPendingTap(events);
                tracking.Phase = Phase.SlideLocked;
                tracking.LastSlidePosition = along;
                var direction = tracking.Horizontal
                    ? (delta < 0 ? GestureDirection.Left : GestureDirection.Right)
                    : (delta < 0 ? GestureDirection.Up : GestureDirection.Down);
                events.Add(BuildEvent(tracking, GestureKind.Slide, contact, now, delta, direction));
            }
        }
        else if (tracking.CanHold && now - tracking.StartedAt >= thresholds.HoldDuration)
        {
            EmitPendingTap(events);
            tracking.Phase = Phase.Held;
            events.Add(BuildEvent(tracking, GestureKind.Hold, contact, now));
        }
    }

    private void Finish(TrackedGesture tracking, Contact contact, DateTimeOffset now, List<GestureEvent> events)
    {
        SlideCompleted = tracking.Phase == Phase.SlideLocked;
        if (SlideCompleted)
            recentSlide = (tracking, contact, now);
        active = null;
        UpdateMovement(tracking, contact);
        if (tracking.Phase != Phase.Tracking || !tracking.CanTap ||
            now - tracking.StartedAt >= thresholds.TapMaxDuration)
        {
            EmitPendingTap(events);
            return;
        }

        if (pendingTap is { } first)
        {
            pendingTap = null;
            // Use the first landing's context for the combined gesture.
            events.Add(BuildEvent(tracking, GestureKind.DoubleTap, contact, now) with
            {
                StartedAt = first.Event.StartedAt,
                Profile = first.Event.Profile,
                Binding = FindBinding(first.Event.Profile, tracking.Zone.Id, GestureKind.DoubleTap)
            });
            return;
        }

        var tap = BuildEvent(tracking, GestureKind.Tap, contact, now);
        if (tracking.Profile is null || FindBinding(tracking.Profile, tracking.Zone.Id, GestureKind.DoubleTap) is not null)
            pendingTap = new PendingTap(tap, tracking.Landing);
        else
            events.Add(tap);
    }

    private void UpdateMovement(TrackedGesture tracking, Contact contact)
    {
        var distance = Distance(tracking.Landing, contact);
        tracking.CanTap &= distance < thresholds.TapMaxMovement;
        tracking.CanHold &= distance < thresholds.HoldMaxMovement;
    }

    private void ExpireTap(DateTimeOffset now, List<GestureEvent> events)
    {
        if (pendingTap is { } tap && now - tap.Event.EndedAt >= thresholds.DoubleTapInterval)
            EmitPendingTap(events);
    }

    private void EmitPendingTap(List<GestureEvent> events)
    {
        if (pendingTap is { } tap)
            events.Add(tap.Event);
        pendingTap = null;
    }

    private void Cancel(List<GestureEvent> events, bool fingersStillDown)
    {
        active = null;
        if (fingersStillDown) recentSlide = null;
        waitForRelease = fingersStillDown;
        EmitPendingTap(events);
    }

    private void LoseInput()
    {
        CancellationReason = "missing, malformed, or out-of-order input";
        active = null;
        pendingTap = null;
        recentSlide = null;
        waitForRelease = true;
    }

    private static double Distance(Contact first, Contact second) =>
        double.Hypot(second.X - first.X, second.Y - first.Y);

    private static bool IsNormalized(double value) => value is >= 0 and <= 1;

    private static GestureEvent BuildEvent(TrackedGesture tracking, GestureKind kind, Contact contact,
        DateTimeOffset now, double delta = 0, GestureDirection direction = GestureDirection.None) =>
        new(tracking.Zone.Id, kind, delta)
        {
            Direction = direction,
            StartedAt = tracking.StartedAt,
            EndedAt = now,
            ContactId = contact.Id,
            MovementX = contact.X - tracking.Landing.X,
            MovementY = contact.Y - tracking.Landing.Y,
            Profile = tracking.Profile,
            Binding = FindBinding(tracking.Profile, tracking.Zone.Id, kind)
        };

    private static Binding? FindBinding(Profile? profile, string zoneId, GestureKind kind) =>
        profile?.Bindings.FirstOrDefault(binding => binding.ZoneId == zoneId && binding.Gesture == kind);

    private static Profile? Snapshot(Profile? profile) => profile is null ? null : profile with
    {
        Bindings = Array.AsReadOnly(profile.Bindings.Select(binding => binding with
        {
            Actions = Array.AsReadOnly(binding.Actions.ToArray())
        }).ToArray())
    };

    private static bool SameContext(Profile? first, Profile? second, string zoneId)
    {
        if (first is null || second is null)
            return first is null && second is null;
        if (first.Name != second.Name || first.Process != second.Process)
            return false;

        return Enum.GetValues<GestureKind>().All(kind =>
        {
            var firstBinding = FindBinding(first, zoneId, kind);
            var secondBinding = FindBinding(second, zoneId, kind);
            return firstBinding is null || secondBinding is null
                ? firstBinding is null && secondBinding is null
                : firstBinding.Actions.SequenceEqual(secondBinding.Actions);
        });
    }

    private enum Phase { Tracking, SlideLocked, Held }

    private sealed record PendingTap(GestureEvent Event, Contact Landing);

    private sealed class TrackedGesture(Zone zone, Contact landing, DateTimeOffset startedAt, Profile? profile)
    {
        public Zone Zone { get; } = zone;
        public bool Horizontal => Zone.Width >= Zone.Height;
        public Contact Landing { get; } = landing;
        public Contact LastContact { get; set; } = landing;
        public required double LockDistance { get; init; }
        public DateTimeOffset StartedAt { get; } = startedAt;
        public Profile? Profile { get; } = profile;
        public Phase Phase { get; set; }
        public bool CanTap { get; set; } = true;
        public bool CanHold { get; set; } = true;
        public double LastSlidePosition { get; set; }
    }
}
