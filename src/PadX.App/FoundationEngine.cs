using PadX.Core;

namespace PadX.App;

// Startup adapter for the WPF shell until the input and gesture engine exists.
internal sealed class FoundationEngine : IPadXEngine
{
    private AppConfig config = new(
        Version: 1,
        PauseInFullscreen: true,
        Zones: [],
        Profiles: [new Profile("Global", Process: null, Bindings: [])]);

    // The shell has no source of contact frames or gestures.
    public event Action<ContactFrame> FrameReceived
    {
        add { }
        remove { }
    }

    public event Action<GestureEvent> GestureFired
    {
        add { }
        remove { }
    }

    public AppConfig GetConfig() => config;

    public void SaveConfig(AppConfig config)
    {
        this.config = config;
    }

    // Gesture processing is introduced in a later milestone.
    public void SetPaused(bool paused) { }

    public void SetPracticeMode(bool on) { }
}
