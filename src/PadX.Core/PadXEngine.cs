namespace PadX.Core;

/// <summary>Connects one touchpad's frames to gesture recognition and queued slide actions.</summary>
public sealed class PadXEngine : IPadXEngine
{
    private readonly object gate = new();
    private readonly SlideActionRunner actions;
    private AppConfig config;
    private GestureRecognizer recognizer;
    private IReadOnlyList<Zone> recognizerZones;
    private bool fingersDown;
    private bool paused;
    private bool practice;

    public PadXEngine(AppConfig config, SlideActionRunner actions)
    {
        this.actions = actions ?? throw new ArgumentNullException(nameof(actions));
        this.config = Snapshot(config);
        recognizerZones = this.config.Zones;
        recognizer = new GestureRecognizer(recognizerZones);
    }

    public event Action<ContactFrame>? FrameReceived;
    public event Action<GestureEvent>? GestureFired;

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
            this.config = snapshot;
    }

    public void ProcessFrame(ContactFrame? frame, string? process = null)
    {
        IReadOnlyList<GestureEvent> gestures = [];
        lock (gate)
        {
            if (!fingersDown && !ReferenceEquals(recognizerZones, config.Zones))
            {
                if (!recognizerZones.SequenceEqual(config.Zones))
                    recognizer = new GestureRecognizer(config.Zones);
                recognizerZones = config.Zones;
            }

            if (frame?.Contacts is { } contacts)
                fingersDown = contacts.Any(contact => contact.IsTipDown);

            if (!paused)
            {
                var wasSliding = recognizer.IsSlideActive;
                gestures = recognizer.ProcessFrame(frame, ResolveProfile(process));
                if (!practice)
                {
                    foreach (var gesture in gestures)
                    {
                        if (gesture.Gesture != GestureKind.Slide)
                            continue;

                        if (wasSliding)
                        {
                            actions.Submit(gesture, startsSlide: false);
                        }
                        else
                        {
                            var zone = recognizerZones.First(zone => zone.Id == gesture.ZoneId);
                            var axisLength = Math.Max(zone.Width, zone.Height);
                            var usableTravel = axisLength > recognizer.SlideLockDistance
                                ? axisLength - recognizer.SlideLockDistance : axisLength;
                            actions.Submit(gesture, startsSlide: true, usableTravel);
                        }
                    }

                    if (!recognizer.IsSlideActive)
                        actions.EndSlide(recognizer.SlideCompleted);
                }
            }
        }

        if (frame is not null)
            FrameReceived?.Invoke(frame);
        foreach (var gesture in gestures)
            GestureFired?.Invoke(gesture);
    }

    public void SetPaused(bool paused)
    {
        lock (gate)
        {
            if (this.paused == paused)
                return;
            this.paused = paused;
            ResetRecognition();
        }
    }

    public void SetPracticeMode(bool on)
    {
        lock (gate)
        {
            if (practice == on)
                return;
            practice = on;
            ResetRecognition();
        }
    }

    public void ResetInput()
    {
        lock (gate)
        {
            fingersDown = false;
            ResetRecognition();
        }
    }

    private void ResetRecognition()
    {
        actions.CancelAll();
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
}
