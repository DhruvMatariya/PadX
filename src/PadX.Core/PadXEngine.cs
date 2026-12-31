using PadX.Core.Configuration;

namespace PadX.Core;

/// <summary>Connects one touchpad's frames to gesture recognition and queued slide actions.</summary>
public sealed class PadXEngine : IPadXEngine
{
    private readonly object gate = new();
    private readonly SlideActionRunner actions;
    private readonly GestureBindingResolver resolver;
    private readonly IForegroundApplicationProvider? foreground;
    private AppConfig config;
    private Version2Context? requestedContext;
    private Version2Context? activeContext;
    private ProfileContext? landingProfile;
    private ResolvedBinding? slideBinding;
    private GestureRecognizer recognizer;
    private IReadOnlyList<Zone> recognizerZones;
    private bool fingersDown;
    private bool foregroundFullscreen;
    private bool fullscreenSuppressed;
    private bool paused;
    private bool practice;
    private bool? practiceOverride;
    private Timer? tapTimer;
    private GestureEvent? deferredTap;
    private int slideFinger;
    private double lastSlidePosition;
    private bool shuttingDown;
    private bool previewRequested;
    private bool previewContact;
    public void RequestPreview(bool enabled)
    {
        lock (gate)
            previewRequested = enabled;
    }

    public bool PreviewReady
    {
        get { lock (gate) return previewRequested && (!fingersDown || previewContact); }
    }

    public ProfileConfiguration? CurrentProfile()
    {
        PadXConfiguration? snapshot;
        lock (gate)
        {
            if (fingersDown && landingProfile != null)
                return landingProfile.Profile;
            snapshot = requestedContext?.Configuration;
        }
        return snapshot == null ? null : ResolveForeground(snapshot);
    }

    public (ProfileConfiguration? Profile, string? Landing, string? Cancellation, bool Practice) ContactState
    {
        get
        {
            lock (gate)
                return (landingProfile?.Profile, recognizer.LandingZone,
                    paused || fullscreenSuppressed ? "gestures paused" : recognizer.DiagnosticReason ?? recognizer.CancellationReason, practice);
        }
    }

    public PadXEngine(AppConfig config, SlideActionRunner actions)
    {
        this.actions = actions ?? throw new ArgumentNullException(nameof(actions));
        resolver = new(actions.Registry);
        this.config = Snapshot(config);
        recognizerZones = this.config.Zones;
        recognizer = new GestureRecognizer(recognizerZones);
    }

    public PadXEngine(PadXConfiguration configuration, SlideActionRunner actions,
        IForegroundApplicationProvider? foreground = null)
        : this(Version2Context.Create(configuration), actions, foreground) { }

    private PadXEngine(Version2Context context, SlideActionRunner actions, IForegroundApplicationProvider? foreground)
        : this(context.Default.Projection, actions)
    {
        this.foreground = foreground;
        requestedContext = activeContext = context;
        landingProfile = context.Default;
        practice = context.Configuration.Global.StartInPracticeMode;
    }

    public event Action<ContactFrame>? FrameReceived;
    public event Action<GestureEvent>? GestureFired;

    public bool IsPracticeMode
    {
        get { lock (gate) return practice; }
    }

    public AppConfig GetConfig()
    {
        lock (gate)
            return config;
    }

    public void SaveConfig(AppConfig config)
    {
        var snapshot = Snapshot(config);
        // Validate replacement zones now, even if they must wait for the current contact to lift.
        _ = new GestureRecognizer(snapshot.Zones);
        lock (gate)
        {
            if (requestedContext is not null)
                throw new InvalidOperationException("Use ApplyConfiguration for a version 2 engine.");
            this.config = snapshot;
            if (snapshot.CursorLock?.Enabled == false)
                actions.ReleaseCursorLock("disabled in settings");
        }
    }

    /// <summary>Applies validated version 2 settings beginning with the next contact.</summary>
    public void ApplyConfiguration(PadXConfiguration configuration)
    {
        var context = Version2Context.Create(configuration);
        lock (gate)
            SetRequestedContext(context);
    }

    internal PadXConfiguration GetVersion2Configuration()
    {
        lock (gate)
            return requestedContext?.Configuration ??
                throw new InvalidOperationException("Configuration management requires a version 2 engine.");
    }

    internal bool IsShuttingDown
    {
        get { lock (gate) return shuttingDown; }
    }

    internal ConfigurationResult ApplyManagedConfiguration(PadXConfiguration configuration, PadXConfiguration? expected)
    {
        var context = Version2Context.CreateValidated(configuration);
        lock (gate)
        {
            if (shuttingDown)
                return new(ConfigurationStatus.Conflict, null, [new("", "$", "The gesture engine has shut down.")]);
            if (expected is not null && !ReferenceEquals(requestedContext?.Configuration, expected))
                return new(ConfigurationStatus.Conflict, null,
                    [new("", "$", "The active configuration changed. Review the current settings before retrying.")]);
            SetRequestedContext(context);
        }
        return new(ConfigurationStatus.Success, context.Configuration, []);
    }

    private void SetRequestedContext(Version2Context context)
    {
        requestedContext = context;
        config = context.Default.Projection;
    }

    public void ProcessFrame(ContactFrame? frame, string? process = null)
    {
        IReadOnlyList<GestureEvent> gestures = [];
        lock (gate)
        {
            // Finish the old action, including clipboard release travel, before
            // sampling the new foreground profile and pause/preview state.
            if (recognizer.PairedRelease(frame) is { } up)
                ProcessContact(new ContactFrame(frame!.Timestamp, [up]));
            ProcessContact(frame);
        }

        if (frame is not null)
            FrameReceived?.Invoke(frame);
        foreach (var gesture in gestures)
            GestureFired?.Invoke(gesture);

        void ProcessContact(ContactFrame? frame)
        {
            if (!fingersDown)
            {
                previewContact = previewRequested;
                var nextPractice = previewContact || (practiceOverride ?? requestedContext?.Configuration.Global.StartInPracticeMode ?? false);
                if (practice != nextPractice)
                    recognizer.Reset();
                practice = nextPractice;
                var suppress = Volatile.Read(ref foregroundFullscreen) &&
                    (requestedContext?.Configuration.Global.PauseInFullscreen ?? config.PauseInFullscreen);
                if (fullscreenSuppressed != suppress)
                    recognizer.Reset();
                fullscreenSuppressed = suppress;
            }

            var useVersion2 = requestedContext is not null && (activeContext is not null || !fingersDown);
            if (!fingersDown && !useVersion2)
            {
                if (!ReferenceEquals(recognizerZones, config.Zones))
                {
                    if (!recognizerZones.SequenceEqual(config.Zones))
                        recognizer = new GestureRecognizer(config.Zones);
                    recognizerZones = config.Zones;
                }
            }

            if (frame?.Contacts is { } contacts)
                fingersDown = contacts.Any(contact => contact.IsTipDown);

            if (!paused && !fullscreenSuppressed && !shuttingDown)
            {
                var wasSliding = recognizer.IsSlideActive;
                gestures = useVersion2
                    ? recognizer.ProcessFrameWithLandingContext(frame, SelectLandingContext)
                    : recognizer.ProcessFrame(frame, ResolveProfile(process));
                if (useVersion2 && activeContext is { } context && landingProfile is { } profile && gestures.Count > 0)
                    gestures = ResolveGestures(gestures, context.Configuration, profile, wasSliding);
                if (useVersion2)
                    ScheduleTap();
                if (!practice)
                {
                    foreach (var gesture in gestures)
                    {
                        if (useVersion2 && gesture.Gesture is GestureKind.Tap or GestureKind.DoubleTap &&
                            !previewRequested && !(foregroundFullscreen && config.PauseInFullscreen) &&
                            recognizer.CancellationReason == null && recognizer.DiagnosticReason == null)
                            actions.SubmitTap(gesture);
                        if (gesture.Gesture != GestureKind.Slide || (useVersion2 && gesture.ResolvedBinding is null))
                            continue;

                        if (wasSliding)
                        {
                            actions.Submit(gesture, startsSlide: false);
                        }
                        else
                        {
                            var zone = useVersion2
                                ? landingProfile!.Zones[gesture.ZoneId].Geometry
                                : recognizerZones.First(zone => zone.Id == gesture.ZoneId);
                            var axisLength = Math.Max(zone.Width, zone.Height);
                            var usableTravel = axisLength > recognizer.SlideLockDistance
                                ? axisLength - recognizer.SlideLockDistance : axisLength;
                            actions.Submit(gesture, startsSlide: true, usableTravel,
                                cursorLockEnabled: config.CursorLock?.Enabled ?? true, resolved: gesture.ResolvedBinding);
                        }
                    }

                    if (slideBinding?.Action.Type == ActionConfig.ClipboardType && frame != null)
                    {
                        foreach (var finger in frame.Contacts)
                        {
                            if (!finger.IsConfident)
                                continue;
                            if (!wasSliding && finger.IsTipDown)
                                slideFinger = finger.Id;
                            if (finger.Id != slideFinger)
                                continue;
                            var position = slideBinding.Direction is GestureDirection.Left or GestureDirection.Right
                                ? finger.X : finger.Y;
                            if (recognizer.SlideCompleted)
                                actions.FinalMovement(position - lastSlidePosition);
                            lastSlidePosition = position;
                        }
                    }
                    if (recognizer.IsSlideActive)
                        actions.RefreshCursorLock();
                    else
                        actions.EndSlide(recognizer.SlideCompleted, recognizer.CancellationReason);
                }
                if (!recognizer.IsSlideActive)
                    slideBinding = null;
            }
        }
    }

    private void ScheduleTap()
    {
        var pending = recognizer.PendingTapEvent;
        if (ReferenceEquals(pending, deferredTap))
            return;
        tapTimer?.Dispose();
        tapTimer = null;
        deferredTap = pending;
        if (practice || pending == null || pending.Binding?.Actions is not [{ Shortcut: not null }])
            return;
        if (recognizer.CancellationReason != null || recognizer.DiagnosticReason != null)
        {
            recognizer.ConfirmPending(pending);
            return;
        }
        tapTimer = new Timer(_ =>
        {
            lock (gate)
            {
                if (recognizer.ConfirmPending(pending) == null)
                    return;
                tapTimer?.Dispose();
                tapTimer = null;
                deferredTap = null;
                if (!shuttingDown && !paused && !practice && !previewRequested &&
                    !(foregroundFullscreen && config.PauseInFullscreen))
                    actions.SubmitTap(pending);
            }
        }, null, recognizer.TapDelay, Timeout.InfiniteTimeSpan);
    }

    private (IReadOnlyList<Zone> Zones, Profile Profile) SelectLandingContext()
    {
        var context = requestedContext!;
        var profile = ResolveForeground(context.Configuration);
        activeContext = context;
        landingProfile = context.Profiles[profile.Id];
        return (landingProfile.Projection.Zones, landingProfile.RecognitionProfile);
    }

    private ProfileConfiguration ResolveForeground(PadXConfiguration configuration)
    {
        (string? Executable, string? ApplicationId) identity = default;
        try { identity = foreground?.GetIdentity() ?? default; }
        catch (Exception) { /* Failure to identify an application uses the default profile. */ }

        return ApplicationProfileResolver.Resolve(configuration, identity.Executable, identity.ApplicationId);
    }

    private IReadOnlyList<GestureEvent> ResolveGestures(IReadOnlyList<GestureEvent> gestures,
        PadXConfiguration configuration, ProfileContext profile, bool wasSliding)
    {
        var resolved = new GestureEvent[gestures.Count];
        for (var i = 0; i < gestures.Count; i++)
        {
            var gesture = gestures[i];
            if (gesture.Gesture == GestureKind.Slide && !wasSliding)
            {
                slideBinding = null;
                if (profile.Zones.TryGetValue(gesture.ZoneId, out var zone))
                {
                    try
                    {
                        slideBinding = resolver.Resolve(configuration, profile.Profile, zone, gesture);
                        if (slideBinding is null)
                            actions.ReportUnboundSlide(profile.Profile.Id, gesture.ZoneId, gesture.Direction,
                                zone.FindBinding(GestureKind.Slide, gesture.Direction) is { Enabled: false });
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                    {
                        actions.ReportBindingError(gesture.ZoneId, ex);
                    }
                }
            }
            resolved[i] = gesture with
            {
                Binding = gesture.Gesture == GestureKind.Slide ? null : gesture.Binding,
                ResolvedBinding = gesture.Gesture == GestureKind.Slide ? slideBinding : null
            };
        }
        return resolved;
    }

    public void SetPaused(bool paused)
    {
        lock (gate)
        {
            if (this.paused == paused)
                return;
            this.paused = paused;
            ResetRecognition(paused ? "paused" : "resumed");
        }
    }

    /// <summary>Queues the foreground fullscreen state for the next contact, without interrupting the current gesture.</summary>
    public void SetForegroundFullscreen(bool active) => Volatile.Write(ref foregroundFullscreen, active);

    public void SetPracticeMode(bool on)
    {
        lock (gate)
        {
            practiceOverride = on;
            if (practice == on)
                return;
            practice = on;
            ResetRecognition(on ? "practice mode" : "practice mode ended");
        }
    }

    public void ResetInput()
    {
        lock (gate)
        {
            fingersDown = false;
            ResetRecognition("engine reset");
        }
    }

    /// <summary>Releases the active cursor lock when input was discarded before a frame could be delivered.</summary>
    public void ReportInputFault()
    {
        lock (gate)
        {
            if (slideBinding?.Action.Type == ActionConfig.ClipboardType || deferredTap != null ||
                (!recognizer.IsSlideActive && recognizer.LandingZone is { } zone &&
                 landingProfile?.Zones.TryGetValue(zone, out var landing) == true &&
                 landing.Bindings.Any(b => b.Enabled && b.Action.Type == ActionConfig.ShortcutType)))
                ResetRecognition("malformed input");
            actions.ReleaseCursorLock("malformed or incomplete input report");
        }
    }

    public void Shutdown()
    {
        lock (gate)
        {
            shuttingDown = true;
            ResetRecognition("shutdown");
        }
    }

    private void ResetRecognition(string reason)
    {
        tapTimer?.Dispose();
        tapTimer = null;
        deferredTap = null;
        actions.CancelAll(reason);
        slideBinding = null;
        recognizer.Reset();
        if (fingersDown)
            recognizer.ProcessFrame(null);
    }

    private Profile? ResolveProfile(string? process)
    {
        var global = config.Profiles.FirstOrDefault(profile => profile.Process is null);
        if (string.IsNullOrWhiteSpace(process))
            return global;

        var local = config.Profiles.FirstOrDefault(profile =>
            string.Equals(profile.Process, process, StringComparison.OrdinalIgnoreCase));
        if (local is null || global is null)
            return local ?? global;

        return local with
        {
            Bindings = local.Bindings.Concat(global.Bindings.Where(binding =>
                !local.Bindings.Any(overrideBinding => overrideBinding.ZoneId == binding.ZoneId &&
                    overrideBinding.Gesture == binding.Gesture))).ToArray()
        };
    }

    private static AppConfig Snapshot(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config with
        {
            Zones = Array.AsReadOnly(config.Zones.ToArray()),
            Profiles = Array.AsReadOnly(config.Profiles.Select(profile => profile with
            {
                Bindings = Array.AsReadOnly(profile.Bindings.Select(binding => binding with
                {
                    Actions = Array.AsReadOnly(binding.Actions.ToArray())
                }).ToArray())
            }).ToArray())
        };
    }

    private sealed record Version2Context(PadXConfiguration Configuration, ProfileContext Default,
        IReadOnlyDictionary<string, ProfileContext> Profiles)
    {
        public static Version2Context Create(PadXConfiguration configuration)
        {
            var errors = ConfigurationValidator.Validate(configuration);
            if (errors.Count > 0)
                throw new ArgumentException(string.Join(" ", errors.Select(error => $"{error.Path}: {error.Message}")),
                    nameof(configuration));

            return CreateValidated(configuration);
        }

        public static Version2Context CreateValidated(PadXConfiguration configuration)
        {
            var global = configuration.Global;
            var fallback = ProfileContext.Create(configuration.DefaultProfile, global);
            var applications = configuration.ApplicationProfiles.Select(profile => ProfileContext.Create(profile, global)).ToArray();
            var snapshot = configuration with
            {
                DefaultProfile = fallback.Profile,
                ApplicationProfiles = Array.AsReadOnly(applications.Select(context => context.Profile).ToArray())
            };
            var profiles = applications.Append(fallback).ToDictionary(context => context.Profile.Id, StringComparer.Ordinal);
            return new(snapshot, fallback, profiles);
        }
    }

    private sealed record ProfileContext(ProfileConfiguration Profile, AppConfig Projection, Profile RecognitionProfile,
        IReadOnlyDictionary<string, ZoneConfiguration> Zones)
    {
        public static ProfileContext Create(ProfileConfiguration profile, GlobalSettings global)
        {
            profile = profile with
            {
                ApplicationRules = Array.AsReadOnly(profile.ApplicationRules.ToArray()),
                Zones = Array.AsReadOnly(profile.Zones.Select(zone => zone with
                {
                    Bindings = Array.AsReadOnly(zone.Bindings.ToArray())
                }).ToArray())
            };
            var enabled = profile.Zones.Where(zone => zone.Enabled).ToArray();
            // The recognizer uses the projected profile to keep tap pairing local to a profile.
            var recognitionBindings = enabled.SelectMany(zone => zone.Bindings.Where(binding => binding.Enabled)
                .GroupBy(binding => binding.Gesture)
                .Select(group => new Binding(zone.Geometry.Id, group.Key,
                    Array.AsReadOnly(group.Select(binding => binding.Action).ToArray())))).ToArray();
            var projectedProfile = new Profile(profile.DisplayName, null, Array.AsReadOnly(recognitionBindings));
            var projection = new AppConfig(1, global.PauseInFullscreen,
                Array.AsReadOnly(enabled.Select(zone => zone.Geometry).ToArray()),
                Array.AsReadOnly(new[] { projectedProfile }))
            {
                CursorLock = global.CursorLock
            };
            return new(profile, projection, projectedProfile with { Process = profile.Id },
                enabled.ToDictionary(zone => zone.Geometry.Id, StringComparer.Ordinal));
        }
    }
}
